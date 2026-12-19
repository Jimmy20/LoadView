using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LoadView
{
    internal enum MeterPlace { InTaskbar, Strip }

    // One reading on the meter: a short label and its value. Widest is the longest text the value
    // can take ("100%"), so a column keeps its width while the number changes and the meter does not
    // shuffle sideways every second.
    internal struct MeterCell
    {
        public string Label;
        public string Value;
        public string Widest;
        public Color LabelInk;   // Color.Empty = the ordinary dim label colour
        public bool Alert;
    }

    // A compact, XMeters-style readout on the taskbar: a few readings in two rows, filled column by
    // column, beside the notification icons.
    //
    // Windows 11 removed desk bands, the one documented way into the taskbar, so there are three ways
    // of putting it there, tried in this order:
    //
    //   Inside - a child window of the taskbar itself. It moves, hides and sits under fullscreen apps
    //            with the taskbar, because it is part of it. Undocumented: the Windows 11 taskbar draws
    //            with XAML, and an ordinary child window ends up underneath that and invisible. A
    //            layered child (WS_EX_LAYERED, drawn with UpdateLayeredWindow) is composed on top of it
    //            and shows - measured on Windows 11 26200 when this was written.
    //   Over   - if Windows refuses the child, a topmost popup laid over the same spot. It has to
    //            climb back above the taskbar whenever the taskbar is clicked (the taskbar is topmost
    //            too), and get out of the way of fullscreen apps and an auto-hidden taskbar itself.
    //   Strip  - the documented route, chosen in Settings: a thin appbar above the taskbar that
    //            reserves its own band of the screen (the same protocol "Reserve screen space" uses).
    //
    // Inside and Over draw per-pixel-alpha text on a transparent background, so the meter looks like
    // part of the taskbar whatever its colour. Only the primary taskbar gets a meter.
    //
    // Everything runs on the UI thread. That matters for Inside in particular: a child window in
    // another process's window shares its input queue, so a hung LoadView would also stall input to
    // the taskbar. Nothing slow runs on this thread (drives, sensors and network all have their own).
    internal sealed class TaskbarMeter : IDisposable
    {
        // ---- what can be shown ----

        public const string Cpu = "cpu", Mem = "mem", Gpu = "gpu", Disk = "disk",
            CpuTemp = "cputemp", GpuTemp = "gputemp", Down = "netdown", Up = "netup";

        // The order Settings lists them in.
        public static readonly string[] AllItems = { Cpu, Mem, Gpu, CpuTemp, Down, Up, Disk, GpuTemp };

        // Two rows, filled column by column: CPU over RAM, GPU over the CPU temperature, download over
        // upload.
        public static readonly string[] DefaultItems = { Cpu, Mem, Gpu, CpuTemp, Down, Up };

        public static string DisplayName(string item) { return Lang.T(EnglishName(item)); }

        private static string EnglishName(string item)
        {
            switch (item)
            {
                case Cpu: return "CPU usage";
                case Mem: return "Memory usage";
                case Gpu: return "GPU usage";
                case Disk: return "Disk activity";
                case CpuTemp: return "CPU temperature";
                case GpuTemp: return "GPU temperature";
                case Down: return "Download speed";
                case Up: return "Upload speed";
            }
            return item;
        }

        // ---- state ----

        internal enum Where { Off, Inside, Over, Strip, Waiting, Empty }

        public Where State { get { return _where; } }

        // English; Settings translates it.
        public string StatusEnglish
        {
            get
            {
                switch (_where)
                {
                    case Where.Inside: return "inside the taskbar";
                    case Where.Over: return "over the taskbar (Windows did not let it inside)";
                    case Where.Strip: return "strip above the taskbar";
                    case Where.Waiting: return "waiting for the taskbar";
                    case Where.Empty: return "nothing selected to show";
                }
                return "off";
            }
        }

        public event EventHandler LeftClick;
        public event Action<Point> RightClick;

        private bool _on;
        private bool _disposed;          // final: nothing brings the meter back after Dispose
        private MeterPlace _place = MeterPlace.InTaskbar;
        private float _pt = 9f;
        private bool _hasItems = true;
        private Color _stripBack, _stripInk, _stripDim, _stripAlert;
        private bool _stripDark = true;
        private bool _taskbarDark = true;   // read when the theme may have changed, not on every redraw

        private Where _where = Where.Off;
        private MeterWindow _win;
        private AppBar _bar;
        private IntPtr _tray;
        private bool _insideRefused;     // Windows said no this session; tried again after Explorer restarts
        private bool _shown;
        private bool _stripFullscreen;   // the shell says a fullscreen app is up on the strip's monitor
        private List<MeterCell> _cells = new List<MeterCell>();
        private string _drawn = "";      // what is on screen now, to skip identical redraws

        // ---- public API (called by OverlayForm on its UI thread) ----

        // on/place/size come from Settings; hasItems is false when nothing is ticked. The strip uses
        // the app's own theme (it has its own background), so its colours come in here too.
        public void Apply(bool on, MeterPlace place, float pt, bool hasItems)
        {
            if (_disposed) return;
            if (on != _on || place != _place) Teardown();
            _on = on;
            _place = place;
            _pt = pt;
            _hasItems = hasItems;
            _stripDark = Theme.IsDark;
            _stripBack = Theme.WindowBack;
            _stripInk = Theme.Value;
            _stripDim = Theme.Dim;
            _stripAlert = Theme.Alert;
            _taskbarDark = TaskbarIsDark();
            Ensure();
            Render(false);
        }

        public void Show(List<MeterCell> cells)
        {
            _cells = new List<MeterCell>(cells);
            Render(false);
        }

        // Once per overlay tick: re-attach if Explorer took the window away, follow the taskbar if it
        // moved, keep the popup above the taskbar.
        public void Tick()
        {
            Ensure();
            Render(false);
            KeepOnTop();
        }

        // Explorer restarted: the old taskbar, and with it an Inside child or a registered strip, is
        // gone. Start from scratch, and give Inside another chance.
        public void TaskbarCreated()
        {
            _insideRefused = false;
            Teardown();
            Ensure();
            Render(true);
        }

        // Light/dark switched (the taskbar has its own setting, separate from the app theme).
        public void Repaint()
        {
            _taskbarDark = TaskbarIsDark();
            _drawn = "";
            Render(true);
        }

        // Final. The overlay re-applies its settings on any system setting change - including the work
        // area change that giving the strip back causes - and that must not build the meter again on
        // the way out.
        public void Dispose()
        {
            _disposed = true;
            _on = false;
            Teardown();
            _where = Where.Off;
            DisposeFonts();
        }

        // ---- getting a window in place ----

        private void Ensure()
        {
            if (_disposed || !_on) { Teardown(); _where = Where.Off; return; }
            if (!_hasItems) { Teardown(); _where = Where.Empty; return; }

            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) { Teardown(); _where = Where.Waiting; return; }
            if (tray != _tray) { Teardown(); _tray = tray; }

            if (_place == MeterPlace.Strip) { EnsureStrip(); return; }
            if (!_insideRefused && EnsureInside()) return;
            EnsureOver();
        }

        private bool Alive()
        {
            return _win != null && _win.Handle != IntPtr.Zero && IsWindow(_win.Handle);
        }

        private bool EnsureInside()
        {
            if (_where == Where.Inside && Alive() && GetParent(_win.Handle) == _tray)
            {
                // Explorer can reorder its own children; ours has to stay above the XAML content.
                if (GetWindow(_tray, GW_CHILD) != _win.Handle)
                    SetWindowPos(_win.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                return true;
            }
            Teardown();

            MeterWindow w = new MeterWindow(this, false);
            IntPtr h = w.Handle;
            int style = GetWindowLong(h, GWL_STYLE);
            SetWindowLong(h, GWL_STYLE, (int)(((uint)style & ~WS_POPUP) | WS_CHILD | WS_CLIPSIBLINGS));
            SetParent(h, _tray);
            if (GetParent(h) != _tray)
            {
                Log.Write("taskbar meter: Windows did not let the meter into the taskbar (error "
                    + Marshal.GetLastWin32Error() + "); laying it over the taskbar instead");
                w.DestroyHandle();
                _insideRefused = true;
                return false;
            }
            _win = w;
            _where = Where.Inside;
            Hook();
            return true;
        }

        private void EnsureOver()
        {
            if (_where == Where.Over && Alive()) return;
            Teardown();
            _win = new MeterWindow(this, true);
            _where = Where.Over;
            Hook();
        }

        private void EnsureStrip()
        {
            if (_where == Where.Strip && Alive() && _bar != null && _bar.Active) return;
            Teardown();
            _win = new MeterWindow(this, true);
            _bar = new AppBar();
            Rectangle r = _bar.Dock(_win.Handle, StripEdge(), StripThickness(TrayDpi()), TrayScreen());
            if (r.IsEmpty)
            {
                Log.Write("taskbar meter: the shell refused the strip");
                Teardown();
                _where = Where.Waiting;
                return;
            }
            _where = Where.Strip;
        }

        // Same edge as the taskbar when that is the top or the bottom; a strip down the side of the
        // screen would be one reading wide, so a side taskbar (Windows 10) gets it at the bottom.
        private static AppBarEdge StripEdge()
        {
            AppBarEdge e = AppBar.TaskbarEdge();
            return e == AppBarEdge.Top ? AppBarEdge.Top : AppBarEdge.Bottom;
        }

        private Screen TrayScreen()
        {
            return _tray != IntPtr.Zero ? Screen.FromHandle(_tray) : Screen.PrimaryScreen;
        }

        private void Teardown()
        {
            Unhook();
            if (_bar != null) { _bar.Dispose(); _bar = null; }
            if (_win != null)
            {
                if (_win.Handle != IntPtr.Zero) _win.DestroyHandle();
                _win = null;
            }
            _shown = false;
            _stripFullscreen = false;
            _drawn = "";
        }

        // ---- following the taskbar ----

        private WinEventDelegate _hookProc;
        private IntPtr _hookForeground, _hookMove;

        // Inside and Over follow the taskbar and its notification area as they move (auto-hide,
        // icons added); Over also climbs back on top whenever something else takes the foreground,
        // which is what clicking the taskbar does.
        private void Hook()
        {
            Unhook();
            if (_hookProc == null) _hookProc = OnWinEvent;
            uint pid;
            uint tid = GetWindowThreadProcessId(_tray, out pid);
            if (tid != 0)
                _hookMove = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                    IntPtr.Zero, _hookProc, pid, tid, WINEVENT_OUTOFCONTEXT);
            if (_where == Where.Over)
                _hookForeground = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }

        private void Unhook()
        {
            if (_hookMove != IntPtr.Zero) { UnhookWinEvent(_hookMove); _hookMove = IntPtr.Zero; }
            if (_hookForeground != IntPtr.Zero) { UnhookWinEvent(_hookForeground); _hookForeground = IntPtr.Zero; }
        }

        private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (evt == EVENT_SYSTEM_FOREGROUND)
                {
                    Render(false);
                    KeepOnTop();
                }
                else if (idObject == OBJID_WINDOW && hwnd != IntPtr.Zero
                         && (hwnd == _tray || GetParent(hwnd) == _tray))
                {
                    Render(false);
                }
            }
            catch (Exception ex) { Log.Write("taskbar meter event", ex); }
        }

        private void KeepOnTop()
        {
            if (!_shown || !Alive()) return;
            if (_where == Where.Over || (_where == Where.Strip && !_stripFullscreen))
                SetWindowPos(_win.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        // ---- messages from the meter window ----

        private bool OnMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)MA_NOACTIVATE;   // never take focus from what the user is doing
                    return true;
                case WM_LBUTTONUP:
                    if (LeftClick != null) LeftClick(this, EventArgs.Empty);
                    return true;
                case WM_RBUTTONUP:
                    if (RightClick != null) RightClick(Cursor.Position);
                    return true;
                case WM_DPICHANGED:
                    m.Result = IntPtr.Zero;              // sized and placed by Render, not by Windows
                    return true;
                case WM_DISPLAYCHANGE:
                    // Resolution or layout changed: a strip re-claims its band on the new geometry.
                    if (_bar != null && _bar.Active) _bar.Position(TrayScreen());
                    Render(true);
                    return false;
            }
            if (m.Msg == AppBar.CallbackMessage && AppBar.CallbackMessage != 0 && _bar != null && _bar.Active)
            {
                int code = m.WParam.ToInt32();
                if (code == AppBar.ABN_POSCHANGED)
                {
                    _bar.Position(TrayScreen());
                    Render(true);
                }
                else if (code == AppBar.ABN_FULLSCREENAPP)
                {
                    _stripFullscreen = m.LParam != IntPtr.Zero;
                    if (_stripFullscreen)
                        SetWindowPos(_win.Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    else KeepOnTop();
                }
                return true;
            }
            return false;
        }

        private void AfterMessage(ref Message m)
        {
            if (_bar == null || !_bar.Active) return;
            if (m.Msg == WM_ACTIVATE) _bar.Activated();
            else if (m.Msg == WM_WINDOWPOSCHANGED) _bar.WindowPosChanged();
        }

        private sealed class MeterWindow : NativeWindow
        {
            private readonly TaskbarMeter _owner;

            public MeterWindow(TaskbarMeter owner, bool topmost)
            {
                _owner = owner;
                CreateParams cp = new CreateParams();
                cp.Caption = "LoadView meter";
                cp.Style = unchecked((int)WS_POPUP);
                // NOPARENTNOTIFY: inside the taskbar, destroying the child would otherwise send
                // Explorer a message and wait for the answer.
                cp.ExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOPARENTNOTIFY
                             | (topmost ? WS_EX_TOPMOST : 0);
                cp.Width = 1;
                cp.Height = 1;
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (_owner.OnMessage(ref m)) return;
                base.WndProc(ref m);
                _owner.AfterMessage(ref m);
            }
        }

        // ---- layout and drawing ----

        private Font _labelFont, _valueFont;
        private float _fontPx;

        private void Fonts(int dpi)
        {
            float px = _pt * dpi / 72f;
            if (_labelFont != null && Math.Abs(px - _fontPx) < 0.01f) return;
            DisposeFonts();
            _fontPx = px;
            _labelFont = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
            _valueFont = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        private void DisposeFonts()
        {
            if (_labelFont != null) { _labelFont.Dispose(); _labelFont = null; }
            if (_valueFont != null) { _valueFont.Dispose(); _valueFont = null; }
        }

        // Row pitch: the font's own line spacing (the font is sized in pixels, so the dpi passed here
        // does not rescale it).
        private int Pitch() { return (int)Math.Ceiling(_valueFont.GetHeight(96f)); }

        private int StripThickness(int dpi)
        {
            Fonts(dpi);
            return Pitch() + 2 * Scale(3, dpi);
        }

        private static int Scale(int px, int dpi) { return (int)Math.Round(px * dpi / 96.0); }

        // The measured block of cells: Rows rows, filled column by column.
        internal sealed class Block
        {
            public int Rows, Cols, Width, Height, Pitch;
            public int[] ColX, LabelW, ValueW;
            public int Gap;     // between a label and its value
        }

        private static readonly StringFormat Typo = MakeFormat();

        private static StringFormat MakeFormat()
        {
            StringFormat f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            return f;
        }

        internal Block Measure(List<MeterCell> cells, int rows, int dpi)
        {
            Block b = new Block();
            int n = cells.Count;
            b.Pitch = Pitch();
            b.Rows = Math.Max(1, Math.Min(rows, Math.Max(1, n)));
            b.Cols = n == 0 ? 0 : (n + b.Rows - 1) / b.Rows;
            b.ColX = new int[b.Cols];
            b.LabelW = new int[b.Cols];
            b.ValueW = new int[b.Cols];
            b.Gap = Scale(4, dpi);
            int colGap = Scale(12, dpi);

            using (Bitmap probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < n; i++)
                {
                    int c = i / b.Rows;
                    MeterCell cell = cells[i];
                    b.LabelW[c] = Math.Max(b.LabelW[c], Width(g, cell.Label, _labelFont));
                    int vw = Math.Max(Width(g, cell.Widest, _valueFont), Width(g, cell.Value, _valueFont));
                    b.ValueW[c] = Math.Max(b.ValueW[c], vw);
                }
            }
            int x = 0;
            for (int c = 0; c < b.Cols; c++)
            {
                if (c > 0) x += colGap;
                b.ColX[c] = x;
                x += b.LabelW[c] + b.Gap + b.ValueW[c];
            }
            b.Width = x;
            b.Height = b.Rows * b.Pitch;
            return b;
        }

        private static int Width(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return (int)Math.Ceiling(g.MeasureString(s, f, PointF.Empty, Typo).Width);
        }

        // Where the meter goes and how big it is, for the current mode, in the coordinates that mode
        // positions in (taskbar client coordinates for Inside, screen coordinates otherwise).
        private bool Geometry(int dpi, out Rectangle win, out Rectangle content, out int rows, out bool hide)
        {
            win = Rectangle.Empty; content = Rectangle.Empty; rows = 1; hide = false;
            RECT tr;
            if (!GetWindowRect(_tray, out tr)) return false;
            Rectangle tray = Rectangle.FromLTRB(tr.L, tr.T, tr.R, tr.B);
            bool vertical = tray.Height > tray.Width;

            if (_where == Where.Strip)
            {
                if (_bar == null || !_bar.Active) return false;
                int pad = Scale(3, dpi);
                rows = 1;
                win = _bar.Bounds;
                content = new Rectangle(0, pad, win.Width - Scale(12, dpi), win.Height - 2 * pad);
                return true;
            }

            // The notification area: the meter sits just before it.
            IntPtr notify = FindWindowEx(_tray, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT nr;
            Rectangle note = (notify != IntPtr.Zero && GetWindowRect(notify, out nr))
                ? Rectangle.FromLTRB(nr.L, nr.T, nr.R, nr.B)
                : new Rectangle(vertical ? tray.Left : tray.Right, vertical ? tray.Bottom : tray.Top, 0, 0);

            int padV = Scale(2, dpi), gap = Scale(10, dpi);
            int pitch = Pitch();
            if (vertical) rows = Math.Max(1, _cells.Count);
            else rows = Math.Max(1, Math.Min(2, (tray.Height - 2 * padV) / Math.Max(1, pitch)));

            Block b = Measure(_cells, rows, dpi);
            if (vertical)
            {
                int h = b.Height + 2 * padV;
                win = new Rectangle(tray.Left, note.Top - h - gap, tray.Width, h);
                content = new Rectangle(Math.Max(0, (tray.Width - b.Width) / 2), padV, b.Width, b.Height);
            }
            else
            {
                int w = b.Width + 2 * Scale(4, dpi);
                win = new Rectangle(note.Left - w - gap, tray.Top, w, tray.Height);
                content = new Rectangle(Scale(4, dpi), (tray.Height - b.Height) / 2, b.Width, b.Height);
            }

            if (_where == Where.Over)
            {
                // Out of the way while the taskbar is tucked away (auto-hide) or a fullscreen app owns
                // the monitor; Inside gets both for free by being part of the taskbar.
                Rectangle mon = Screen.FromHandle(_tray).Bounds;
                bool trayShown = IsWindowVisible(_tray) && mon.Contains(tray);
                hide = !trayShown || FullscreenOn(mon);
            }
            else
            {
                // Taskbar client coordinates.
                POINT p = new POINT(win.Left, win.Top);
                MapWindowPoints(IntPtr.Zero, _tray, ref p, 1);
                win = new Rectangle(p.X, p.Y, win.Width, win.Height);
            }
            return true;
        }

        private void Render(bool force)
        {
            if (_disposed || !Alive()) return;
            if (_where != Where.Inside && _where != Where.Over && _where != Where.Strip) return;

            int dpi = TrayDpi();
            Fonts(dpi);

            if (_where == Where.Strip)
            {
                int thick = StripThickness(dpi);
                if (_bar != null && _bar.Active && _bar.Bounds.Height != thick)
                    _bar.Dock(_win.Handle, _bar.Edge, thick, TrayScreen());
            }

            Rectangle win, content; int rows; bool hide;
            if (!Geometry(dpi, out win, out content, out rows, out hide)) return;
            if (_cells.Count == 0 && _where != Where.Strip) hide = true;
            if (win.Width <= 0 || win.Height <= 0) hide = true;

            bool dark = _where == Where.Strip ? _stripDark : _taskbarDark;
            string sig = Signature(win, rows, dpi, dark, hide);
            if (!force && sig == _drawn) return;
            _drawn = sig;

            IntPtr h = _win.Handle;
            if (hide)
            {
                if (_shown) { ShowWindow(h, SW_HIDE); _shown = false; }
                return;
            }

            using (Bitmap bmp = Draw(win.Size, content, rows, dpi, dark))
            {
                bool ok;
                if (_where == Where.Inside)
                {
                    SetWindowPos(h, HWND_TOP, win.X, win.Y, win.Width, win.Height, SWP_NOACTIVATE);
                    ok = Push(h, bmp, null);
                    if (!ok)
                    {
                        // A layered child that cannot be drawn is invisible: Over it is.
                        Log.Write("taskbar meter: drawing inside the taskbar failed (error "
                            + Marshal.GetLastWin32Error() + "); laying it over the taskbar instead");
                        _insideRefused = true;
                        Teardown();
                        Ensure();
                        Render(true);
                        return;
                    }
                    SetWindowPos(h, HWND_TOP, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (_shown ? 0 : SWP_SHOWWINDOW));
                }
                else
                {
                    ok = Push(h, bmp, new POINT(win.X, win.Y));
                    if (!ok) Log.Write("taskbar meter: UpdateLayeredWindow failed (" + Marshal.GetLastWin32Error() + ")");
                    IntPtr z = (_where == Where.Strip && _stripFullscreen) ? HWND_NOTOPMOST : HWND_TOPMOST;
                    SetWindowPos(h, z, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (_shown ? 0 : SWP_SHOWWINDOW));
                }
                _shown = true;
            }
        }

        private string Signature(Rectangle win, int rows, int dpi, bool dark, bool hide)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(_where).Append('|').Append(win).Append('|').Append(rows).Append('|').Append(dpi)
              .Append('|').Append(dark).Append('|').Append(hide).Append('|').Append(_pt);
            for (int i = 0; i < _cells.Count; i++)
            {
                MeterCell c = _cells[i];
                sb.Append('|').Append(c.Label).Append('=').Append(c.Value).Append('/').Append(c.Widest)
                  .Append(c.Alert ? "!" : "").Append(c.LabelInk.ToArgb());
            }
            if (_where == Where.Strip) sb.Append('|').Append(_stripBack.ToArgb()).Append(_stripInk.ToArgb());
            return sb.ToString();
        }

        internal Bitmap Draw(Size size, Rectangle content, int rows, int dpi, bool dark)
        {
            Color ink, dim, alert;
            if (_where == Where.Strip) { ink = _stripInk; dim = _stripDim; alert = _stripAlert; }
            else
            {
                ink = dark ? Color.FromArgb(242, 242, 245) : Color.FromArgb(24, 24, 28);
                dim = dark ? Color.FromArgb(168, 168, 176) : Color.FromArgb(92, 92, 100);
                alert = dark ? Color.FromArgb(255, 102, 102) : Color.FromArgb(196, 32, 32);
            }

            Bitmap bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                // Transparent, but not fully: a pixel with zero alpha lets the click through to the
                // taskbar underneath, and the whole meter should answer to the mouse.
                g.Clear(_where == Where.Strip ? _stripBack : Color.FromArgb(1, 0, 0, 0));
                // Grayscale antialiasing: ClearType needs an opaque background to blend against.
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                Block b = Measure(_cells, rows, dpi);
                int x0 = content.Left, y0 = content.Top;
                if (_where == Where.Strip)
                {
                    x0 = content.Right - b.Width;                       // right-aligned, near the clock
                    y0 = content.Top + (content.Height - b.Height) / 2;
                }
                for (int i = 0; i < _cells.Count; i++)
                {
                    MeterCell c = _cells[i];
                    int col = i / b.Rows, row = i % b.Rows;
                    int x = x0 + b.ColX[col], y = y0 + row * b.Pitch;

                    // A custom label colour (the net arrows) only where it can be seen: the default
                    // green and red are made for a dark background.
                    Color lc = (c.LabelInk != Color.Empty && dark) ? c.LabelInk : dim;
                    using (SolidBrush lb = new SolidBrush(lc))
                        g.DrawString(c.Label ?? "", _labelFont, lb, x, y, Typo);

                    // Values right-aligned in their column, so the digits line up.
                    int vw = Width(g, c.Value, _valueFont);
                    int vx = x + b.LabelW[col] + b.Gap + (b.ValueW[col] - vw);
                    using (SolidBrush vb = new SolidBrush(c.Alert ? alert : ink))
                        g.DrawString(c.Value ?? "", _valueFont, vb, vx, y, Typo);
                }
            }
            return bmp;
        }

        // Pushes the picture to the layered window. dst null keeps the position (a child is positioned
        // with SetWindowPos, in its parent's coordinates).
        private static bool Push(IntPtr hwnd, Bitmap bmp, POINT? dst)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(mem, hb);
            try
            {
                SIZE size = new SIZE(bmp.Width, bmp.Height);
                POINT src = new POINT(0, 0);
                BLENDFUNCTION bf = new BLENDFUNCTION();
                bf.BlendOp = 0;              // AC_SRC_OVER
                bf.SourceConstantAlpha = 255;
                bf.AlphaFormat = 1;          // AC_SRC_ALPHA: per-pixel alpha
                if (dst.HasValue)
                {
                    POINT d = dst.Value;
                    return UpdateLayeredWindow(hwnd, screen, ref d, ref size, mem, ref src, 0, ref bf, ULW_ALPHA);
                }
                return UpdateLayeredWindow(hwnd, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref bf, ULW_ALPHA);
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hb);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ---- environment ----

        private int TrayDpi()
        {
            if (_tray == IntPtr.Zero) return 96;
            try
            {
                uint d = GetDpiForWindow(_tray);
                return d >= 48 ? (int)d : 96;
            }
            catch (EntryPointNotFoundException) { return 96; }   // before Windows 10 1607
        }

        // The taskbar follows "Choose your default Windows mode", not the app mode the overlay uses.
        // Missing means dark: that is what the taskbar was before the setting existed.
        private static bool TaskbarIsDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k != null ? k.GetValue("SystemUsesLightTheme") : null;
                    return v == null || Convert.ToInt32(v) == 0;
                }
            }
            catch { return true; }
        }

        // A window in front that covers the whole monitor - a game, a video, a browser in F11.
        private bool FullscreenOn(Rectangle mon)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || (_win != null && fg == _win.Handle)) return false;
            StringBuilder cls = new StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            string c = cls.ToString();
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false;
            RECT r;
            if (!GetWindowRect(fg, out r)) return false;
            return r.L <= mon.Left && r.T <= mon.Top && r.R >= mon.Right && r.B >= mon.Bottom;
        }

        // ---- interop ----

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int W, H; public SIZE(int w, int h) { W = w; H = h; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        private delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref POINT pt, int count);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dstDc, IntPtr dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

        private static readonly IntPtr HWND_TOP = IntPtr.Zero;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const int GWL_STYLE = -16;
        private const uint WS_POPUP = 0x80000000;
        private const uint WS_CHILD = 0x40000000;
        private const uint WS_CLIPSIBLINGS = 0x04000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOPARENTNOTIFY = 0x00000004;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        private const int SW_HIDE = 0;
        private const uint GW_CHILD = 5;
        private const int ULW_ALPHA = 2;
        private const int WM_ACTIVATE = 0x0006, WM_WINDOWPOSCHANGED = 0x0047, WM_DISPLAYCHANGE = 0x007E;
        private const int WM_MOUSEACTIVATE = 0x0021, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
        private const int WM_DPICHANGED = 0x02E0;
        private const int MA_NOACTIVATE = 3;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const int OBJID_WINDOW = 0;
    }
}
