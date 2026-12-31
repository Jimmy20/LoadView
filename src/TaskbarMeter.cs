using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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

    // Text: labels and values in two rows (one in the strip). Graphic: one row of pies in the graphs'
    // colours, temperature tiles and speeds in pairs.
    internal enum MeterStyle { Text, Graphic }

    // What a reading is drawn as in the graphic style; the text style draws every one as text.
    internal enum MeterShape { Text, Pie, Tile, Rate }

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
        public MeterShape Shape;
        public double Fraction;  // Pie: how full, 0..1
        public Color Fill;       // Pie: its colour, the graph's
        public string Short;     // Tile: the value as it fits in a tile ("64°")
        public string Tip;       // said when the mouse rests on the reading (the microphone's apps); null: nothing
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
    // part of the taskbar whatever its colour.
    //
    // Which taskbar: the main one, the one on a chosen display, or every one (Settings > Taskbar >
    // Which display). Other displays have a taskbar of their own only with "Show my taskbar on all
    // displays"; those have no notification area, just a clock at their end. Each taskbar the meter is
    // on is a Spot below, with its own window, strip and state; the readings, fonts and colours are
    // shared.
    //
    // Inside and Over keep off the taskbar's buttons. A centred Windows 11 taskbar grows from the middle
    // as windows open, and used to grow underneath the meter; now a look at where the buttons are (see
    // TaskbarScan) decides where it goes and how much of it fits (see MeterLayout).
    //
    // Everything here runs on the UI thread. That matters for Inside in particular: a child window in
    // another process's window shares its input queue, so a hung LoadView would also stall input to
    // the taskbar. Nothing slow runs on this thread (drives, sensors, network and the look at the
    // taskbar's buttons all have their own).
    internal sealed class TaskbarMeter : IDisposable
    {
        // ---- what can be shown ----

        public const string Cpu = "cpu", Mem = "mem", Gpu = "gpu", Disk = "disk",
            CpuTemp = "cputemp", GpuTemp = "gputemp", Down = "netdown", Up = "netup",
            DiskRead = "diskread", DiskWrite = "diskwrite", Drives = "drives", Battery = "battery",
            CpuClock = "cpuclock", Power = "power", Ping = "ping", Mic = "mic", Data = "data";

        // The order Settings lists them in.
        public static readonly string[] AllItems = { Cpu, Mem, Gpu, CpuTemp, Down, Up, Disk, GpuTemp, DiskRead, DiskWrite, Drives, Battery, CpuClock, Power, Ping, Mic, Data };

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
                case DiskRead: return "Disk read speed";
                case DiskWrite: return "Disk write speed";
                case Drives: return "Drives (space used)";
                case Battery: return "Batteries";
                case CpuClock: return "CPU clock speed";
                case Power: return "Power draw";
                case Ping: return "Ping to the internet";
                case Mic: return "Microphone & camera";
                case Data: return "Data used this period";
            }
            return item;
        }

        // ---- state ----

        internal enum Where { Off, Inside, Over, Strip, Waiting, Empty }

        // With the meter on more than one taskbar, State and StatusEnglish describe the first: the main
        // taskbar, or the chosen display's. Notes says where the others differ.
        public Where State { get { return _where; } }

        // English; Settings translates it.
        public string StatusEnglish { get { return Phrase(_where); } }

        internal static string Phrase(Where w)
        {
            switch (w)
            {
                case Where.Inside: return "inside the taskbar";
                case Where.Over: return "over the taskbar (Windows did not let it inside)";
                case Where.Strip: return "strip above the taskbar";
                case Where.Waiting: return "waiting for the taskbar";
                case Where.Empty: return "nothing selected to show";
            }
            return "off";
        }

        public event EventHandler LeftClick;
        public event Action<Point> RightClick;

        // What State or Notes would say has changed. Some of it is only known a moment after the change
        // that caused it - the look at the taskbar's buttons runs in the background - so the Settings
        // page listens instead of asking once.
        public event EventHandler StatusChanged;

        private bool _on;
        private bool _disposed;          // final: nothing brings the meter back after Dispose
        private MeterPlace _place = MeterPlace.InTaskbar;
        private MeterStyle _style = MeterStyle.Text;
        private MeterDisplay _display = MeterDisplay.Main;
        private MeterPosition _position = MeterPosition.Auto;
        private bool _avoid = true;      // keep clear of the buttons; off, 4.1's place and no looks at all
        private bool _graphicNow;        // the graphic style where it applies, on the taskbar laid out last
        private float _pt = 9f;
        private bool _hasItems = true;
        private Color _stripBack, _stripInk, _stripDim, _stripAlert;
        private bool _stripDark = true;
        private bool _taskbarDark = true;   // read when the theme may have changed, not on every redraw

        private Where _where = Where.Off;
        private readonly List<Spot> _spots = new List<Spot>();
        private List<TaskbarInfo> _bars = new List<TaskbarInfo>();
        private long _barsKey;
        private bool _displayMissing;    // the chosen display is not there: the meter went on the main one
        // Taskbars Windows would not let the meter into this session; tried again after Explorer restarts.
        private readonly HashSet<IntPtr> _refused = new HashSet<IntPtr>();
        private List<MeterCell> _cells = new List<MeterCell>();
        private long _statusKey;

        // Ensure is not re-entered. Registering or removing a strip talks to the shell, which can send
        // the overlay a display or setting change while that is going on - and the overlay answers with
        // Tick. Such a call is noted and done once the one in progress has finished.
        private bool _busy, _again, _rebuild;

        // One hook for every meter laid over a taskbar (Over), to climb back on top of it.
        private WinEventDelegate _foregroundProc;
        private IntPtr _foregroundHook;

        // ---- public API (called by OverlayForm on its UI thread) ----

        // on/place/size come from Settings; hasItems is false when nothing is ticked. The strip uses
        // the app's own theme (it has its own background), so its colours come in here too.
        public void Apply(bool on, MeterPlace place, float pt, bool hasItems)
        {
            Apply(on, place, pt, hasItems, _style);
        }

        public void Apply(bool on, MeterPlace place, float pt, bool hasItems, MeterStyle style)
        {
            Apply(on, place, pt, hasItems, style, _display, _position, _avoid);
        }

        public void Apply(bool on, MeterPlace place, float pt, bool hasItems, MeterStyle style,
            MeterDisplay display, MeterPosition position)
        {
            Apply(on, place, pt, hasItems, style, display, position, _avoid);
        }

        // avoid: keep clear of the taskbar's buttons (Position applies only then).
        public void Apply(bool on, MeterPlace place, float pt, bool hasItems, MeterStyle style,
            MeterDisplay display, MeterPosition position, bool avoid)
        {
            if (_disposed) return;
            if (display == null) display = MeterDisplay.Main;
            // Switching the avoiding on or off changes what each meter listens to: built afresh.
            if (on != _on || place != _place || avoid != _avoid) TeardownAll();
            // A new position, look or size is a fresh start: the stickiness of the old one (see
            // MeterLayout) does not carry over.
            if (position != _position || style != _style || pt != _pt)
                foreach (Spot s in _spots.ToArray()) s.Unstick();
            _on = on;
            _place = place;
            _pt = pt;
            _style = style;
            _display = display;
            _position = position;
            _avoid = avoid;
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
            // Other readings ticked (not just new values): the old fit says nothing about the new meter.
            if (cells.Count != _cells.Count) foreach (Spot s in _spots.ToArray()) s.Unstick();
            _cells = new List<MeterCell>(cells);
            Render(false);
            _shownSinceTick = true;
        }

        // Re-attach if Explorer took the window away, follow the taskbar if it moved, keep the popup above
        // the taskbar, notice displays and taskbars coming and going - and draw. The overlay's tick calls
        // TickAfterShow; this is for a display or taskbar-settings change between ticks.
        public void Tick() { Tick(false); }

        // The same, right after Show has drawn this tick's readings (the overlay's tick does both): they
        // are drawn again only where Ensure has just changed something - a meter made, remade or let go, a
        // taskbar come, gone or moved. Drawing them again regardless measured the whole layout a second
        // time each second to find nothing new.
        public void TickAfterShow() { Tick(true); }

        private bool _shownSinceTick;   // Show has drawn since the last Tick

        private void Tick(bool afterShow)
        {
            bool drawn = afterShow && _shownSinceTick;
            _shownSinceTick = false;
            Spot[] before = _spots.ToArray();
            long bars = _barsKey;
            Ensure();
            if (!drawn || Remade(before, bars)) Render(false);
            foreach (Spot s in _spots.ToArray()) s.Tick();
        }

        // Ensure changed what there is to draw on: other taskbars, other meters, or one of them made
        // afresh (a window made again is not drawn on yet, see Spot.Undrawn).
        private bool Remade(Spot[] before, long bars)
        {
            if (_barsKey != bars || _spots.Count != before.Length) return true;
            for (int i = 0; i < before.Length; i++)
                if (_spots[i] != before[i] || _spots[i].Undrawn) return true;
            return false;
        }

        // Explorer restarted: the old taskbars, and with them an Inside child or a registered strip, are
        // gone. Start from scratch, and give Inside another chance.
        public void TaskbarCreated()
        {
            _refused.Clear();
            TeardownAll();
            _barsKey = 0;
            TaskbarScan.Forget();
            Ensure();
            Render(true);
        }

        // Light/dark switched (the taskbar has its own setting, separate from the app theme).
        public void Repaint()
        {
            _taskbarDark = TaskbarIsDark();
            foreach (Spot s in _spots.ToArray()) s.Redraw();
            Render(true);
        }

        // Final. The overlay re-applies its settings on any system setting change - including the work
        // area change that giving the strip back causes - and that must not build the meter again on
        // the way out.
        public void Dispose()
        {
            _disposed = true;
            _on = false;
            TeardownAll();
            _where = Where.Off;
            DisposeFonts();
            if (_probe != null) { _probe.Dispose(); _probe = null; }
            if (_probeBitmap != null) { _probeBitmap.Dispose(); _probeBitmap = null; }
            if (_tip != null) { _tip.DestroyHandle(); _tip = null; }
            TaskbarScan.Release(IntPtr.Zero);
        }

        // What the Settings page adds under "Now:", in the current language: only where the meter is not
        // simply where it was asked to be, and why. Empty when it is.
        public string Notes()
        {
            if (!_on || _spots.Count == 0) return "";
            List<string> lines = new List<string>();
            if (_displayMissing)
                lines.Add(Lang.T("The chosen display is not connected or has no taskbar, so the meter is on the main display."));
            Spot[] spots = _spots.ToArray();
            bool many = spots.Length > 1;
            TaskbarInfo main = _bars.Count > 0 ? _bars[0] : null;
            for (int i = 0; i < spots.Length; i++)
            {
                Spot s = spots[i];
                string label = !many ? null : (s.Bar.Main ? Lang.T("Main display") : Taskbars.Label(s.Bar, main));
                if (i > 0 && s.Where != spots[0].Where) lines.Add(Lang.F("{0}: {1}", label, Lang.T(Phrase(s.Where))));
                string fit = s.FitNote(_position);
                if (fit != null) lines.Add(label != null ? Lang.F("{0}: {1}", label, fit) : fit);
            }
            return string.Join(" ", lines.ToArray());
        }

        // ---- the taskbars it goes on ----

        private void Ensure()
        {
            if (_busy) { _again = true; return; }
            _busy = true;
            try
            {
                // Again if a call came in meanwhile (a few times at most; the next tick does the rest).
                for (int pass = 0; pass < 5; pass++)
                {
                    _again = false;
                    EnsureOnce();
                    if (!_again) break;
                }
            }
            finally { _busy = false; }
        }

        private void EnsureOnce()
        {
            if (_rebuild) { _rebuild = false; TeardownSpots(); }
            if (_disposed || !_on) { TeardownSpots(); _where = Where.Off; NoteStatus(); return; }
            if (!_hasItems) { TeardownSpots(); _where = Where.Empty; NoteStatus(); return; }

            // Which taskbars there are is only worked out again when one of them came, went or moved.
            long key = Taskbars.Key();
            if (key != _barsKey) { _bars = Taskbars.Find(); _barsKey = key; }
            if (_bars.Count == 0) { TeardownSpots(); _where = Where.Waiting; NoteStatus(); return; }

            List<TaskbarInfo> want = new List<TaskbarInfo>();
            _displayMissing = false;
            if (_display.IsAll) want.AddRange(_bars);
            else
            {
                TaskbarInfo t = _display.Pick(_bars);
                if (t == null) { t = _bars[0]; _displayMissing = true; }
                want.Add(t);
            }

            // Spots on taskbars still wanted stay as they are; the rest go, new ones come.
            List<Spot> next = new List<Spot>();
            foreach (TaskbarInfo t in want)
            {
                Spot s = null;
                foreach (Spot o in _spots) if (o.Tray == t.Handle) { s = o; break; }
                if (s == null) s = new Spot(this, t);
                s.Bar = t;
                next.Add(s);
            }
            Spot[] old = _spots.ToArray();
            _spots.Clear();
            _spots.AddRange(next);
            foreach (Spot o in old)
                if (!next.Contains(o)) { o.Teardown(); TaskbarScan.Release(o.Tray); }

            foreach (Spot s in next) s.Ensure();
            _where = next[0].Where;
            Foreground();
            NoteStatus();
        }

        private void TeardownAll()
        {
            if (_busy) { _rebuild = true; _again = true; return; }   // done by the Ensure in progress
            TeardownSpots();
        }

        private void TeardownSpots()
        {
            Spot[] old = _spots.ToArray();
            _spots.Clear();
            foreach (Spot s in old) s.Teardown();
            Foreground();
            // Nothing in a taskbar any more: what was kept for looking at the buttons goes too.
            if (old.Length > 0) TaskbarScan.Release(IntPtr.Zero);
        }

        private void Render(bool force)
        {
            if (_disposed) return;
            foreach (Spot s in _spots.ToArray()) s.Render(force);
            NoteStatus();
        }

        // The foreground hook, while any meter is laid over a taskbar: clicking a taskbar puts it
        // above every topmost window, the meter included, and the meter climbs back.
        private void Foreground()
        {
            bool want = false;
            foreach (Spot s in _spots) if (s.Where == Where.Over) want = true;
            if (want && _foregroundHook == IntPtr.Zero)
            {
                if (_foregroundProc == null) _foregroundProc = OnForeground;
                _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            else if (!want && _foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
        }

        private void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                foreach (Spot s in _spots.ToArray())
                    if (s.Where == Where.Over) { s.Render(false); s.KeepOnTop(); }
            }
            catch (Exception ex) { Log.Write("taskbar meter event", ex); }
        }

        // Raises StatusChanged when anything the Settings page shows would read differently.
        private void NoteStatus()
        {
            long k = (long)_where * 31 + (_displayMissing ? 7 : 3);
            foreach (Spot s in _spots.ToArray()) k = k * 1000003 + s.StatusKey();
            if (k == _statusKey) return;
            _statusKey = k;
            if (StatusChanged != null) StatusChanged(this, EventArgs.Empty);
        }

        // ---- one taskbar's meter ----

        private sealed class Spot
        {
            private readonly TaskbarMeter _m;
            public TaskbarInfo Bar;
            public Where Where = Where.Waiting;
            private bool _graphic;           // the graphic style, where it applies (not on a vertical taskbar)
            private MeterWindow _win;
            private AppBar _bar;
            private bool _insideRefused;     // Windows said no (see TaskbarMeter._refused)
            private bool _shown;
            private bool _stripFullscreen;   // the shell says a fullscreen app is up on the strip's monitor
            private string _drawn = "";      // what is on screen now, to skip identical redraws
            private Surface _surface;        // the picture, kept while the meter keeps its size
            private bool _paintFailed;       // Windows would not make the picture last time (logged once)
            private const string PaintFailed = "\u0000no picture";   // never a signature: those start with Where

            // Keeping off the buttons. _content is written by the worker that looked, read here.
            private volatile TaskbarContent _content;
            private TaskbarContent _settled;     // the look before, to tell when the buttons stopped moving
            private bool _steady;                // the last two looks agreed: the buttons are where they will stay
            private volatile IntPtr _post;       // where a finished look is announced: the window, while there is one
            private MeterFit _fit;               // the last decision; MeterLayout keeps to it where it can
            private DateTime _firstAsk = DateTime.MinValue, _lastLook = DateTime.MinValue, _quietUntil = DateTime.MinValue;
            private long _layoutKey;
            private int _followUps;
            private DateTime _burst = DateTime.MinValue;   // when the first of a run of changes came in
            private bool _lookWhenShown;   // a look was put off (or made) while the taskbar was tucked away
            private bool _tight;           // little room left beside the meter: look now and then anyway
            // On a centred Windows 11 taskbar the hidden Start window jumps to where the Start button is
            // going the moment a button comes or goes, and the buttons are centred: the stretch they will
            // take, relative to the taskbar, known before any look. Empty until such a jump; cleared by
            // the next look.
            private Span _estimate;

            // For the Settings page.
            private bool _noRoom, _unmeasured, _away, _vertical;
            private int _shownCells, _totalCells;

            // The readings that say more when the mouse rests on them (MeterCell.Tip): where each was
            // drawn last, in the window's own coordinates, and the one under the mouse (-1: none).
            private readonly List<KeyValuePair<int, Rectangle>> _tipRects = new List<KeyValuePair<int, Rectangle>>();
            private int _tipCell = -1;
            private bool _tipShown;

            public Spot(TaskbarMeter m, TaskbarInfo bar)
            {
                _m = m;
                Bar = bar;
                _insideRefused = m._refused.Contains(bar.Handle);
            }

            public IntPtr Tray { get { return Bar.Handle; } }

            // ---- getting a window in place ----

            public void Ensure()
            {
                if (!IsWindow(Tray)) { Teardown(); Where = Where.Waiting; return; }
                if (_m._place == MeterPlace.Strip) { EnsureStrip(); return; }
                if (!_insideRefused && EnsureInside()) return;
                EnsureOver();
            }

            private bool Alive()
            {
                return _win != null && _win.Handle != IntPtr.Zero && IsWindow(_win.Handle);
            }

            private bool EnsureInside()
            {
                if (Where == Where.Inside && Alive() && GetParent(_win.Handle) == Tray)
                {
                    // Explorer can reorder its own children; ours has to stay above the XAML content.
                    if (GetWindow(Tray, GW_CHILD) != _win.Handle)
                        SetWindowPos(_win.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    return true;
                }
                Teardown();

                MeterWindow w = new MeterWindow(this, false);
                IntPtr h = w.Handle;
                int style = GetWindowLong(h, GWL_STYLE);
                SetWindowLong(h, GWL_STYLE, (int)(((uint)style & ~WS_POPUP) | WS_CHILD | WS_CLIPSIBLINGS));
                SetParent(h, Tray);
                if (GetParent(h) != Tray)
                {
                    Log.Write("taskbar meter: Windows did not let the meter into the taskbar (error "
                        + Marshal.GetLastWin32Error() + "); laying it over the taskbar instead");
                    w.DestroyHandle();
                    _insideRefused = true;
                    _m._refused.Add(Tray);
                    return false;
                }
                _win = w;
                Where = Where.Inside;
                Placed();
                return true;
            }

            private void EnsureOver()
            {
                if (Where == Where.Over && Alive()) return;
                Teardown();
                _win = new MeterWindow(this, true);
                Where = Where.Over;
                Placed();
            }

            private void EnsureStrip()
            {
                if (Where == Where.Strip && Alive() && _bar != null && _bar.Active) return;
                Teardown();
                _win = new MeterWindow(this, true);
                _bar = new AppBar();
                Rectangle r = _bar.Dock(_win.Handle, StripEdge(), _m.StripThickness(TrayDpi()), TrayScreen());
                if (r.IsEmpty)
                {
                    Log.Write("taskbar meter: the shell refused the strip");
                    Teardown();
                    Where = Where.Waiting;
                    return;
                }
                Where = Where.Strip;
            }

            // A window inside or over the taskbar: follow the taskbar, and find out where its buttons are.
            private void Placed()
            {
                _post = _win.Handle;
                Hook();
                if (_m._avoid && (_content == null || _layoutKey != LayoutKey())) LookNow();
            }

            // Same edge as the taskbar when that is the top or the bottom; a strip down the side of the
            // screen would be one reading wide, so a side taskbar (Windows 10) gets it at the bottom.
            private AppBarEdge StripEdge()
            {
                if (Bar.Main)
                {
                    AppBarEdge e = AppBar.TaskbarEdge();
                    return e == AppBarEdge.Top ? AppBarEdge.Top : AppBarEdge.Bottom;
                }
                // The shell reports only the main taskbar's edge; another one's shows in where it is.
                RECT r;
                if (GetWindowRect(Tray, out r))
                {
                    Rectangle mon = TrayScreen().Bounds;
                    if (r.T <= mon.Top && r.B < mon.Bottom) return AppBarEdge.Top;
                }
                return AppBarEdge.Bottom;
            }

            private Screen TrayScreen() { return Screen.FromHandle(Tray); }

            public void Teardown()
            {
                Unhook();
                Where = Where.Waiting;   // until placed again (callers that place it set it)
                _post = IntPtr.Zero;
                _burst = DateTime.MinValue;   // its timer goes with the window
                if (_bar != null) { _bar.Dispose(); _bar = null; }
                if (_win != null)
                {
                    if (_win.Handle != IntPtr.Zero) _win.DestroyHandle();
                    _win = null;
                }
                _shown = false;
                _stripFullscreen = false;
                _drawn = "";
                if (_surface != null) { _surface.Dispose(); _surface = null; }
                HideTip();
                _tipRects.Clear();
            }

            public void Redraw() { _drawn = ""; }

            // Nothing drawn on its window since it was made, or since the last Redraw (a try that found no
            // picture counts as drawn until the next redraw: see Render).
            public bool Undrawn { get { return _drawn.Length == 0; } }

            public void Unstick() { _fit = null; }

            // ---- following the taskbar ----

            private WinEventDelegate _hookProc;
            private IntPtr _hookMove, _hookItems;

            // Inside and Over follow the taskbar and its notification area as they move (auto-hide,
            // icons added). With the buttons kept clear of, a move of one of the taskbar's own windows
            // is also the cue to look at the buttons again: on Windows 11 the hidden Start window moves
            // whenever a centred taskbar gains or loses a button. Windows 10's task list moves no window
            // for that, but announces its items coming and going, so there the second hook listens for
            // those too. Both listen to Explorer's taskbar thread only, so they carry nothing of other
            // programs. (Over's foreground hook is one for every meter: see TaskbarMeter.Foreground.)
            private void Hook()
            {
                Unhook();
                if (_hookProc == null) _hookProc = OnWinEvent;
                uint pid;
                uint tid = GetWindowThreadProcessId(Tray, out pid);
                if (tid == 0) return;
                _hookMove = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                    IntPtr.Zero, _hookProc, pid, tid, WINEVENT_OUTOFCONTEXT);
                bool classic = FindWindowEx(Tray, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) == IntPtr.Zero;
                if (_m._avoid && classic)
                    _hookItems = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_REORDER,
                        IntPtr.Zero, _hookProc, pid, tid, WINEVENT_OUTOFCONTEXT);
            }

            private void Unhook()
            {
                if (_hookMove != IntPtr.Zero) { UnhookWinEvent(_hookMove); _hookMove = IntPtr.Zero; }
                if (_hookItems != IntPtr.Zero) { UnhookWinEvent(_hookItems); _hookItems = IntPtr.Zero; }
            }

            private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
            {
                try
                {
                    if (evt == EVENT_OBJECT_LOCATIONCHANGE)
                    {
                        if (idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;
                        if (hwnd == Tray)
                        {
                            Render(false);
                            // Back on screen after being tucked away (auto-hide): a look put off meanwhile,
                            // or made while its buttons were out of sight, is due now.
                            if (_lookWhenShown && OnItsMonitor()) { _lookWhenShown = false; Changed(); }
                        }
                        else if (GetParent(hwnd) == Tray)
                        {
                            Estimate(hwnd);
                            Render(false);
                            Changed();
                        }
                    }
                    else if (hwnd != IntPtr.Zero && hwnd != Tray && IsChild(Tray, hwnd))
                        Changed();   // created, destroyed, shown, hidden, reordered: something in the taskbar
                }
                catch (Exception ex) { Log.Write("taskbar meter event", ex); }
            }

            // The taskbar is on its display, not tucked away by auto-hide (which leaves a sliver of it on
            // screen). Nine tenths of it is enough: a taskbar can stick out of its display by a pixel or two.
            private bool OnItsMonitor()
            {
                RECT t;
                if (!GetWindowRect(Tray, out t)) return false;
                Rectangle r = Rectangle.FromLTRB(t.L, t.T, t.R, t.B), on = Rectangle.Intersect(Bar.Monitor, r);
                return (long)on.Width * on.Height * 10 >= (long)r.Width * r.Height * 9;
            }

            // The hidden Start window moved. If the last look found a centred row of buttons, the row is
            // about to be as wide again as Start is far from the middle: kept clear of at once, a few
            // hundred milliseconds before a look can confirm it.
            private void Estimate(IntPtr moved)
            {
                TaskbarContent c = _content;
                RECT t, r;
                if (c == null || !c.Known || c.Group.IsEmpty || !GetWindowRect(Tray, out t) || !GetWindowRect(moved, out r)) return;
                int w = t.R - t.L;
                if (c.Taskbar.Width != w || c.Taskbar.Height != t.B - t.T || w < t.B - t.T) return;   // stale, or vertical
                if (FindWindowEx(Tray, IntPtr.Zero, "Start", null) != moved) return;
                if (Math.Abs(c.Group.Left + c.Group.Right - w) > 6) return;   // not centred
                int start = r.L - t.L;
                if (start <= 0 || start >= w / 2) return;
                _estimate = new Span(start, w - start);
            }

            public void KeepOnTop()
            {
                if (!_shown || !Alive()) return;
                if (Where == Where.Over || (Where == Where.Strip && !_stripFullscreen))
                    SetWindowPos(_win.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            // ---- where the buttons are ----

            // Something in the taskbar moved or changed: look again once it has been quiet for a moment.
            // Buttons slide into place over a few hundred milliseconds, and one look at the end of that
            // is worth more than ten during it. (A timer with the same id just starts over.)
            private void Changed()
            {
                if (!_m._avoid || (Where != Where.Inside && Where != Where.Over) || !Alive()) return;
                DateTime now = DateTime.UtcNow;
                if (_burst == DateTime.MinValue)
                {
                    // The first sign of a change: a look straight away (a new button is often in place
                    // already), and another once it has all been quiet for a moment.
                    _burst = now;
                    LookNow();
                    SetTimer(_win.Handle, (IntPtr)TimerLook, 250, IntPtr.Zero);
                    return;
                }
                // More of the same: wait for the quiet - but never more than a second after the first.
                double left = 1000 - (now - _burst).TotalMilliseconds;
                if (left > 0) SetTimer(_win.Handle, (IntPtr)TimerLook, (uint)Math.Min(250, Math.Max(10, left)), IntPtr.Zero);
            }

            private void LookNow()
            {
                if (!_m._avoid || (Where != Where.Inside && Where != Where.Over)) return;
                DateTime now = DateTime.UtcNow;
                if (now < _quietUntil) return;   // the last look failed; not again straight away
                // Tucked away (auto-hide): its buttons are out of sight and would read as none. Looked at
                // when it is back.
                if (!OnItsMonitor()) { _lookWhenShown = true; return; }
                if (_firstAsk == DateTime.MinValue) _firstAsk = now;
                _lastLook = now;
                _layoutKey = LayoutKey();
                Spot self = this;
                TaskbarScan.Request(Tray, delegate(TaskbarContent c) { self.Arrived(c); });
            }

            // On the worker thread that looked.
            private void Arrived(TaskbarContent c)
            {
                _content = c;
                IntPtr h = _post;
                if (h != IntPtr.Zero) PostMessage(h, WM_LOOKED, IntPtr.Zero, IntPtr.Zero);
            }

            private void Looked()
            {
                TaskbarContent c = _content;
                if (c == null) return;
                if (!c.Known) _quietUntil = DateTime.UtcNow.AddSeconds(10);
                // The look once things are quiet supersedes the guess; one in the middle of the change
                // may have come before the new button, so the guess stays until then.
                if (_burst == DateTime.MinValue) _estimate = new Span();
                // Tucked away while it looked: the buttons may have been out of sight. Again when back.
                if (!OnItsMonitor()) _lookWhenShown = true;
                // Still moving (or the first look): once more, a little later, until two looks agree.
                // (While a run of changes is still coming in, its last look is on its way anyway.)
                _steady = c.Known && c.SameAs(_settled);
                if (c.Known && !_steady && _followUps < 3 && Alive() && _burst == DateTime.MinValue)
                {
                    _followUps++;
                    SetTimer(_win.Handle, (IntPtr)TimerLook, 400, IntPtr.Zero);
                }
                else if (_steady) _followUps = 0;
                _settled = c;
                Render(false);
                _m.NoteStatus();
            }

            public void Tick()
            {
                KeepOnTop();
                if (!_m._avoid || (Where != Where.Inside && Where != Where.Over)) return;
                // A safety net for what no event announced: the taskbar's own windows have moved since the
                // last look. And for what moves no window at all - a button added to a left-aligned
                // Windows 11 taskbar, a button growing with its title: a look every 5 s while the room
                // beside the meter is down to a couple of buttons' worth, and once a minute otherwise.
                double since = (DateTime.UtcNow - _lastLook).TotalSeconds;
                if (LayoutKey() != _layoutKey) Changed();
                else if (since >= 60 || (_tight && since >= 5)) LookNow();
                else if (_lookWhenShown && OnItsMonitor()) { _lookWhenShown = false; Changed(); }
            }

            // Where the taskbar's own windows are, relative to it, plus its size: on Windows 11 the
            // hidden Start window follows the Start button, and the others follow the notification area
            // and the task list. A handful of calls, cheap enough for every tick.
            private long LayoutKey()
            {
                RECT t;
                if (!GetWindowRect(Tray, out t)) return 0;
                long k = (t.R - t.L) * 65599L + (t.B - t.T);
                k = Mix(k, FindWindowEx(Tray, IntPtr.Zero, "Start", null), t);
                k = Mix(k, FindWindowEx(Tray, IntPtr.Zero, "ReBarWindow32", null), t);
                k = Mix(k, FindWindowEx(Tray, IntPtr.Zero, "TrayNotifyWnd", null), t);
                k = Mix(k, FindWindowEx(Tray, IntPtr.Zero, "WorkerW", null), t);
                return k;
            }

            private static long Mix(long k, IntPtr h, RECT t)
            {
                RECT r;
                if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return k * 31;
                return ((((k * 31 + (r.L - t.L)) * 31 + (r.T - t.T)) * 31 + (r.R - t.L)) * 31 + (r.B - t.T)) * 31 + (IsWindowVisible(h) ? 1 : 0);
            }

            // ---- messages from the meter window ----

            public bool OnMessage(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_MOUSEACTIVATE:
                        m.Result = (IntPtr)MA_NOACTIVATE;   // never take focus from what the user is doing
                        return true;
                    case WM_LBUTTONUP:
                        if (_m.LeftClick != null) _m.LeftClick(_m, EventArgs.Empty);
                        return true;
                    case WM_RBUTTONUP:
                        if (_m.RightClick != null) _m.RightClick(Cursor.Position);
                        return true;
                    case WM_DPICHANGED:
                        m.Result = IntPtr.Zero;              // sized and placed by Render, not by Windows
                        return true;
                    case WM_DISPLAYCHANGE:
                        // Resolution or layout changed: a strip re-claims its band on the new geometry.
                        if (_bar != null && _bar.Active) _bar.Position(TrayScreen());
                        Render(true);
                        return false;
                    case WM_TIMER:
                        if (m.WParam.ToInt64() != TimerLook) return false;
                        if (Alive()) KillTimer(_win.Handle, (IntPtr)TimerLook);
                        _burst = DateTime.MinValue;
                        LookNow();
                        return true;
                    case WM_LOOKED:
                        Looked();
                        return true;
                    case WM_MOUSEMOVE:
                        MouseAt(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                        return false;
                    case WM_MOUSEHOVER:
                        ShowTip();
                        return true;
                    case WM_MOUSELEAVE:
                        HideTip();
                        _tipCell = -1;
                        return true;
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

            public void AfterMessage(ref Message m)
            {
                if (_bar == null || !_bar.Active) return;
                if (m.Msg == WM_ACTIVATE) _bar.Activated();
                else if (m.Msg == WM_WINDOWPOSCHANGED) _bar.WindowPosChanged();
            }

            // ---- what a reading says on hover ----

            // The mouse moved over the meter: over another reading with something to say, the hover is
            // timed afresh (Windows says when the mouse has rested, after the usual tooltip delay).
            private void MouseAt(Point p)
            {
                int cell = -1;
                foreach (KeyValuePair<int, Rectangle> r in _tipRects)
                    if (r.Value.Contains(p)) { cell = r.Key; break; }
                if (cell == _tipCell) return;
                HideTip();
                _tipCell = cell;
                if (cell < 0 || !Alive()) return;
                TRACKMOUSEEVENT t = new TRACKMOUSEEVENT();
                t.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT));
                t.dwFlags = TME_HOVER | TME_LEAVE;
                t.hwndTrack = _win.Handle;
                t.dwHoverTime = HOVER_DEFAULT;
                TrackMouseEvent(ref t);
            }

            private void ShowTip()
            {
                List<MeterCell> cells = _m._cells;
                if (_tipCell < 0 || _tipCell >= cells.Count || string.IsNullOrEmpty(cells[_tipCell].Tip)) return;
                _m.Tip().Show(cells[_tipCell].Tip, Cursor.Position, TrayDpi());
                _tipShown = true;
            }

            private void HideTip()
            {
                if (!_tipShown) return;
                _tipShown = false;
                if (_m._tip != null) _m._tip.Hide();
            }

            // After a redraw: where the readings with something to say are now, and a tip showing says
            // what is true now (moved only when what it says changed).
            private void TipsAfterDraw(List<MeterCell> part, Rectangle content, int rows, int dpi)
            {
                _tipRects.Clear();
                bool any = false;
                foreach (MeterCell c in part) if (c.Tip != null) { any = true; break; }
                if (any) _m.TipRects(part, content, rows, dpi, Where == Where.Strip, _graphic, _tipRects);
                if (!_tipShown) return;
                bool still = false;
                foreach (KeyValuePair<int, Rectangle> r in _tipRects) if (r.Key == _tipCell) still = true;
                if (!still) { HideTip(); _tipCell = -1; return; }
                _m.Tip().Show(part[_tipCell].Tip, Cursor.Position, dpi);
            }

            // ---- layout ----

            // Where the meter goes and how big it is, for the current mode, in the coordinates that mode
            // positions in (taskbar client coordinates for Inside, screen coordinates otherwise); and how
            // many of the readings it shows.
            private bool Geometry(int dpi, out Rectangle win, out Rectangle content, out int rows, out int shown, out bool hide)
            {
                win = Rectangle.Empty; content = Rectangle.Empty; rows = 1; hide = false;
                List<MeterCell> cells = _m._cells;
                shown = cells.Count;
                RECT tr;
                if (!GetWindowRect(Tray, out tr)) return false;
                Rectangle tray = Rectangle.FromLTRB(tr.L, tr.T, tr.R, tr.B);
                bool vertical = tray.Height > tray.Width;
                _vertical = vertical;

                // The graphic style needs a row it can lay out sideways; a vertical taskbar gets text.
                _graphic = _m._style == MeterStyle.Graphic && (Where == Where.Strip || !vertical);
                _m._graphicNow = _graphic;

                if (Where == Where.Strip)
                {
                    if (_bar == null || !_bar.Active) return false;
                    int sp = Scale(3, dpi);
                    rows = 1;
                    win = _bar.Bounds;
                    content = new Rectangle(0, sp, win.Width - Scale(12, dpi), win.Height - 2 * sp);
                    _noRoom = _unmeasured = _away = false;
                    _shownCells = _totalCells = cells.Count;
                    return true;
                }

                // Nothing to show yet (before the first readings, or none of the ticked ones can be read).
                if (cells.Count == 0)
                {
                    hide = true;
                    _noRoom = _unmeasured = _away = false;
                    _shownCells = _totalCells = 0;
                    win = new Rectangle(tray.Location, new Size(1, 1));
                    return true;
                }

                // What it sits beside: the notification area, or the clock on another display's taskbar.
                Rectangle note = EndOf(tray, vertical, dpi);

                int padV = Scale(2, dpi), pad = Scale(4, dpi);
                int pitch = _m.Pitch();
                if (vertical) rows = Math.Max(1, cells.Count);
                else rows = Math.Max(1, Math.Min(2, (tray.Height - 2 * padV) / Math.Max(1, pitch)));

                // The meter can be cut short from the end, a piece at a time - a text column, a pie, a pair
                // of speeds; one reading a line on a vertical taskbar. lengths[k - 1] is its length with the
                // first k pieces, upTo[k - 1] how many readings those are.
                int h = tray.Height - 2 * padV;
                Row gr = null;
                Block b = null;
                int[] lengths, upTo;
                if (_graphic)
                {
                    rows = 1;
                    gr = _m.MeasureRow(cells, h, dpi);
                    lengths = new int[gr.Pieces.Count];
                    upTo = new int[gr.Pieces.Count];
                    for (int k = 0; k < lengths.Length; k++)
                    {
                        Piece p = gr.Pieces[k];
                        lengths[k] = p.X + p.Width + 2 * pad;
                        upTo[k] = p.First + p.Count;
                    }
                }
                else
                {
                    b = _m.Measure(cells, rows, dpi);
                    int n = vertical ? cells.Count : b.Cols;
                    lengths = new int[n];
                    upTo = new int[n];
                    for (int k = 0; k < n; k++)
                    {
                        lengths[k] = vertical ? (k + 1) * b.Pitch + 2 * padV
                                              : b.ColX[k] + b.LabelW[k] + b.Gap + b.ValueW[k] + 2 * pad;
                        upTo[k] = vertical ? k + 1 : Math.Min(cells.Count, (k + 1) * b.Rows);
                    }
                }

                MeterFit fit = Fit(tray, note, vertical, lengths, dpi);
                _totalCells = cells.Count;
                if (!fit.Shown)
                {
                    hide = true;
                    shown = 0;
                    _shownCells = 0;
                    win = new Rectangle(tray.Location, new Size(1, 1));
                    return true;
                }
                shown = upTo[fit.Pieces - 1];
                _shownCells = shown;
                List<MeterCell> part = shown < cells.Count ? cells.GetRange(0, shown) : cells;

                if (_graphic)
                {
                    Row pr = part == cells ? gr : _m.MeasureRow(part, h, dpi);
                    win = new Rectangle(fit.Lo, tray.Top, fit.Length, tray.Height);
                    content = new Rectangle(pad, padV, pr.Width, h);
                }
                else
                {
                    Block pb = part == cells ? b : _m.Measure(part, rows, dpi);
                    if (vertical)
                    {
                        win = new Rectangle(tray.Left, fit.Lo, tray.Width, fit.Length);
                        content = new Rectangle(Math.Max(0, (tray.Width - pb.Width) / 2), padV, pb.Width, pb.Height);
                    }
                    else
                    {
                        win = new Rectangle(fit.Lo, tray.Top, fit.Length, tray.Height);
                        content = new Rectangle(pad, (tray.Height - pb.Height) / 2, pb.Width, pb.Height);
                    }
                }

                if (Where == Where.Over)
                {
                    // Out of the way while the taskbar is tucked away (auto-hide) or a fullscreen app owns
                    // the monitor; Inside gets both for free by being part of the taskbar.
                    Rectangle mon = Screen.FromHandle(Tray).Bounds;
                    bool trayShown = IsWindowVisible(Tray) && mon.Contains(tray);
                    hide = !trayShown || FullscreenOn(mon);
                }
                else
                {
                    // Taskbar client coordinates.
                    POINT p = new POINT(win.Left, win.Top);
                    MapWindowPoints(IntPtr.Zero, Tray, ref p, 1);
                    win = new Rectangle(p.X, p.Y, win.Width, win.Height);
                }
                return true;
            }

            // The notification area on the main taskbar. Another display's taskbar has none; it ends in a
            // clock, found by the last look - or, before there has been one, about the room a clock takes.
            private Rectangle EndOf(Rectangle tray, bool vertical, int dpi)
            {
                IntPtr notify = FindWindowEx(Tray, IntPtr.Zero, "TrayNotifyWnd", null);
                RECT nr;
                if (notify != IntPtr.Zero && GetWindowRect(notify, out nr)) return Rectangle.FromLTRB(nr.L, nr.T, nr.R, nr.B);
                Rectangle none = new Rectangle(vertical ? tray.Left : tray.Right, vertical ? tray.Bottom : tray.Top, 0, 0);
                TaskbarContent c = _content;
                if (c != null && c.EndKnown && c.Taskbar == tray.Size)
                {
                    if (c.End.IsEmpty) return none;
                    Rectangle e = c.End;
                    e.Offset(tray.Location);
                    return e;
                }
                if (Bar.Main) return none;
                int w = Scale(88, dpi);
                return vertical ? new Rectangle(tray.Left, tray.Bottom - w, tray.Width, w)
                                : new Rectangle(tray.Right - w, tray.Top, w, tray.Height);
            }

            // Where along the taskbar, and how much of the meter: see MeterLayout.
            private MeterFit Fit(Rectangle tray, Rectangle note, bool vertical, int[] lengths, int dpi)
            {
                int gap = Scale(10, dpi);
                if (!_m._avoid)
                {
                    // Not keeping clear of the buttons: exactly where 4.1 put it - all of it, the usual gap
                    // before the notification area, whatever is underneath.
                    MeterFit old = new MeterFit();
                    old.Shown = true;
                    old.ByTray = true;
                    old.Pieces = lengths.Length;
                    old.Length = lengths[lengths.Length - 1];
                    old.Lo = (vertical ? note.Top : note.Left) - gap - old.Length;
                    _noRoom = _unmeasured = _away = _tight = false;
                    return old;
                }

                TaskbarContent c = _content;
                // The very first look takes a few dozen milliseconds: better to appear a moment later than
                // to appear on top of the buttons and jump.
                if (c == null && _firstAsk != DateTime.MinValue && (DateTime.UtcNow - _firstAsk).TotalMilliseconds < 1500)
                {
                    _noRoom = _unmeasured = _away = _tight = false;
                    return new MeterFit();
                }
                // Unknown (Windows would not say), or measured at another size (the scaling changed, a look
                // is on its way): placed by the notification area alone, as before there were looks.
                bool fresh = c != null && c.Known && c.Taskbar == tray.Size;
                _unmeasured = c != null && !c.Known;

                MeterRoom room = new MeterRoom();
                room.Lo = vertical ? tray.Top : tray.Left;
                room.Hi = vertical ? tray.Bottom : tray.Right;
                room.Tray = vertical ? new Span(note.Top, note.Bottom) : new Span(note.Left, note.Right);
                room.Gap = gap;
                room.Edge = Scale(6, dpi);
                if (fresh)
                    foreach (Rectangle r in c.Buttons)
                        room.Taken.Add(vertical ? new Span(tray.Top + r.Top, tray.Top + r.Bottom)
                                                : new Span(tray.Left + r.Left, tray.Left + r.Right));
                if (_estimate.Length > 0 && !vertical)
                    room.Taken.Add(new Span(tray.Left + _estimate.Lo, tray.Left + _estimate.Hi));
                // Moving for something better waits until the buttons have settled: a look in the middle of
                // their slide can show room that is gone a moment later. Moving because the room is gone
                // does not wait.
                MeterFit fit = MeterLayout.Place(room, lengths, _m._position, _fit, _steady ? Scale(16, dpi) : 1 << 28);
                _fit = fit;
                _noRoom = !fit.Shown;
                _away = fit.Shown && !fit.ByTray;
                // Down to about two buttons' worth of room beside it (or none): the next button may take
                // it, and not every taskbar says when one comes. Tick then looks every few seconds.
                int button = vertical ? tray.Width : tray.Height;
                _tight = fresh && (!fit.Shown || fit.Spare < 2 * button);
                return fit;
            }

            // The Settings page's note on how this one fits, in the current language; null if as asked.
            public string FitNote(MeterPosition position)
            {
                if (Where != Where.Inside && Where != Where.Over) return null;
                if (!_m._avoid) return null;
                if (_noRoom) return Lang.T("No room on the taskbar: its buttons fill it. The strip above the taskbar always has room.");
                if (_unmeasured) return Lang.T("Windows did not say where the taskbar buttons are, so the meter may cover some of them.");
                if (_shownCells < _totalCells)
                    return Lang.F("Readings that fit beside the taskbar buttons: {0} of {1}.", _shownCells, _totalCells);
                if (_away && position == MeterPosition.Auto)
                    return Lang.T("At the start of the taskbar: its buttons fill the room by the notification area.");
                return null;
            }

            public long StatusKey()
            {
                return ((((long)Where * 7 + (_noRoom ? 1 : 0)) * 7 + (_unmeasured ? 1 : 0)) * 7 + (_away ? 1 : 0)) * 1009
                    + _shownCells * 31 + _totalCells + (_vertical ? 500000 : 0);
            }

            // ---- drawing ----

            public void Render(bool force)
            {
                if (!Alive()) return;
                if (Where != Where.Inside && Where != Where.Over && Where != Where.Strip) return;

                int dpi = TrayDpi();
                _m.Fonts(dpi);

                if (Where == Where.Strip)
                {
                    int thick = _m.StripThickness(dpi);
                    if (_bar != null && _bar.Active && _bar.Bounds.Height != thick)
                        _bar.Dock(_win.Handle, _bar.Edge, thick, TrayScreen());
                }

                Rectangle win, content; int rows, shown; bool hide;
                if (!Geometry(dpi, out win, out content, out rows, out shown, out hide)) return;
                List<MeterCell> cells = _m._cells;
                if (cells.Count == 0 && Where != Where.Strip) hide = true;
                if (win.Width <= 0 || win.Height <= 0) hide = true;

                bool dark = Where == Where.Strip ? _m._stripDark : _m._taskbarDark;
                string sig = Signature(win, rows, shown, dpi, dark, hide);
                if (!force && sig == _drawn) return;
                _drawn = sig;

                IntPtr h = _win.Handle;
                if (hide)
                {
                    if (_shown) { ShowWindow(h, SW_HIDE); _shown = false; }
                    HideTip();
                    _tipRects.Clear();
                    return;
                }

                List<MeterCell> part = shown < cells.Count ? cells.GetRange(0, shown) : cells;
                if (_surface == null) _surface = new Surface();
                if (!_m.Paint(_surface, part, win.Size, content, rows, dpi, dark, Where == Where.Strip, _graphic))
                {
                    // Tried again at the next redraw (no signature matches this one), not straight away in
                    // the same tick: a failed spot does not count as Undrawn. Logged once until it works.
                    if (!_paintFailed) Log.Write("taskbar meter: no bitmap for " + win.Size + " (error " + Marshal.GetLastWin32Error() + ")");
                    _paintFailed = true;
                    _drawn = PaintFailed;
                    return;
                }
                _paintFailed = false;
                bool ok;
                if (Where == Where.Inside)
                {
                    SetWindowPos(h, HWND_TOP, win.X, win.Y, win.Width, win.Height, SWP_NOACTIVATE);
                    ok = Push(h, _surface, null);
                    if (!ok)
                    {
                        // A layered child that cannot be drawn is invisible: Over it is.
                        Log.Write("taskbar meter: drawing inside the taskbar failed (error "
                            + Marshal.GetLastWin32Error() + "); laying it over the taskbar instead");
                        _insideRefused = true;
                        _m._refused.Add(Tray);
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
                    ok = Push(h, _surface, new POINT(win.X, win.Y));
                    if (!ok) Log.Write("taskbar meter: UpdateLayeredWindow failed (" + Marshal.GetLastWin32Error() + ")");
                    IntPtr z = (Where == Where.Strip && _stripFullscreen) ? HWND_NOTOPMOST : HWND_TOPMOST;
                    SetWindowPos(h, z, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (_shown ? 0 : SWP_SHOWWINDOW));
                }
                _shown = true;
                TipsAfterDraw(part, content, rows, dpi);
            }

            private string Signature(Rectangle win, int rows, int shown, int dpi, bool dark, bool hide)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(Where).Append('|').Append(win).Append('|').Append(rows).Append('|').Append(shown).Append('|').Append(dpi)
                  .Append('|').Append(dark).Append('|').Append(hide).Append('|').Append(_m._pt)
                  .Append('|').Append(_graphic);
                List<MeterCell> cells = _m._cells;
                for (int i = 0; i < cells.Count && i < shown; i++)
                {
                    MeterCell c = cells[i];
                    sb.Append('|').Append(c.Label).Append('=').Append(c.Value).Append('/').Append(c.Widest)
                      .Append(c.Alert ? "!" : "").Append(c.LabelInk.ToArgb()).Append(c.Tip);   // a new tip is shown at once
                    if (_graphic)
                        sb.Append(c.Shape).Append(c.Fill.ToArgb()).Append(c.Short)
                          .Append(c.Fraction.ToString("0.000", CultureInfo.InvariantCulture));
                }
                if (Where == Where.Strip) sb.Append('|').Append(_m._stripBack.ToArgb()).Append(_m._stripInk.ToArgb());
                return sb.ToString();
            }

            // ---- environment ----

            private int TrayDpi()
            {
                try
                {
                    uint d = GetDpiForWindow(Tray);
                    return d >= 48 ? (int)d : 96;
                }
                catch (EntryPointNotFoundException) { return 96; }   // before Windows 10 1607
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
        }

        private sealed class MeterWindow : NativeWindow
        {
            private readonly Spot _owner;

            public MeterWindow(Spot owner, bool topmost)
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

        // ---- the tooltip ----

        // One for every meter, made the first time a reading has something to say.
        private MeterTip _tip;

        private MeterTip Tip()
        {
            if (_tip == null) _tip = new MeterTip();
            return _tip;
        }

        // Where each reading with a tip is drawn, worked out the way Draw lays them out: a text cell, or
        // the graphic style's piece it is part of. Window coordinates; key: its index in cells.
        internal void TipRects(List<MeterCell> cells, Rectangle content, int rows, int dpi, bool strip, bool graphic,
            List<KeyValuePair<int, Rectangle>> into)
        {
            if (graphic)
            {
                Row gr = MeasureRow(cells, content.Height, dpi);
                int gx = strip ? content.Right - gr.Width : content.Left;
                foreach (Piece p in gr.Pieces)
                    for (int k = p.First; k < p.First + p.Count; k++)
                        if (cells[k].Tip != null)
                            into.Add(new KeyValuePair<int, Rectangle>(k, new Rectangle(gx + p.X, content.Top, p.Width, content.Height)));
                return;
            }
            Block b = Measure(cells, rows, dpi);
            int x0 = content.Left, y0 = content.Top;
            if (strip)
            {
                x0 = content.Right - b.Width;
                y0 = content.Top + (content.Height - b.Height) / 2;
            }
            for (int i = 0; i < cells.Count; i++)
            {
                if (cells[i].Tip == null) continue;
                int col = i / b.Rows, row = i % b.Rows;
                into.Add(new KeyValuePair<int, Rectangle>(i, new Rectangle(x0 + b.ColX[col], y0 + row * b.Pitch,
                    b.LabelW[col] + b.Gap + b.ValueW[col], b.Pitch)));
            }
        }

        // A tracking tooltip (the system's own), put up by hand where the mouse rests: the meter is not a
        // Control, and inside the taskbar it is a child of Explorer's window, which must own nothing of
        // LoadView's - so the tip has no owner, and is topmost to show above the taskbar.
        private sealed class MeterTip : NativeWindow
        {
            private TOOLINFO _ti;
            private string _shown;   // what it says while it is up; null while hidden

            public MeterTip()
            {
                CreateParams cp = new CreateParams();
                cp.ClassName = "tooltips_class32";
                cp.Style = unchecked((int)(WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX));
                cp.ExStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
                CreateHandle(cp);
                _ti = new TOOLINFO();
                _ti.cbSize = Marshal.SizeOf(typeof(TOOLINFO));
                _ti.uFlags = TTF_TRACK | TTF_ABSOLUTE;
                _ti.hwnd = Handle;
                _ti.uId = (IntPtr)1;
                _ti.lpszText = "";
                SendMessage(Handle, TTM_ADDTOOLW, IntPtr.Zero, ref _ti);
            }

            // Up beside the mouse (see Place) - unless it is up already saying the same, when it stays
            // where it is. Lines break at \n, and at a width scaled for the taskbar's dpi.
            public void Show(string text, Point mouse, int dpi)
            {
                if (Handle == IntPtr.Zero) return;
                text = text ?? "";
                if (text == _shown) return;
                _ti.lpszText = text;
                SendMessage(Handle, TTM_SETMAXTIPWIDTH, IntPtr.Zero, (IntPtr)Scale(480, dpi));
                SendMessage(Handle, TTM_UPDATETIPTEXTW, IntPtr.Zero, ref _ti);
                int size = SendMessage(Handle, TTM_GETBUBBLESIZE, IntPtr.Zero, ref _ti).ToInt32();
                Screen screen = Screen.FromPoint(mouse);
                Point at = Place(mouse, new Size(size & 0xFFFF, (size >> 16) & 0xFFFF), screen.Bounds, screen.WorkingArea);
                SendMessage(Handle, TTM_TRACKPOSITION, IntPtr.Zero, (IntPtr)(((at.Y & 0xFFFF) << 16) | (at.X & 0xFFFF)));
                SendMessage(Handle, TTM_TRACKACTIVATE, (IntPtr)1, ref _ti);
                _shown = text;
            }

            public void Hide()
            {
                _shown = null;
                if (Handle != IntPtr.Zero) SendMessage(Handle, TTM_TRACKACTIVATE, IntPtr.Zero, ref _ti);
            }
        }

        // Where a tip of this size goes for the mouse here, whole on the mouse's monitor. The mouse on a
        // taskbar the work area leaves out: above one at the bottom, below one at the top, beside one at
        // either side, so the tip never covers the meter it is about. Anywhere else - an auto-hidden
        // taskbar leaves the work area the whole monitor - below the mouse, or above it when that would
        // run off the bottom.
        internal static Point Place(Point mouse, Size tip, Rectangle monitor, Rectangle work)
        {
            int x = mouse.X, y;
            if (mouse.Y >= work.Bottom) y = work.Bottom - tip.Height - 4;
            else if (mouse.Y < work.Top) y = work.Top + 4;
            else if (mouse.X < work.Left) { x = work.Left + 4; y = mouse.Y - tip.Height / 2; }
            else if (mouse.X >= work.Right) { x = work.Right - tip.Width - 4; y = mouse.Y - tip.Height / 2; }
            else
            {
                y = mouse.Y + 20;
                if (y + tip.Height > monitor.Bottom) y = mouse.Y - tip.Height - 6;
            }
            x = Math.Max(monitor.Left, Math.Min(x, monitor.Right - tip.Width));
            y = Math.Max(monitor.Top, Math.Min(y, monitor.Bottom - tip.Height));
            return new Point(x, y);
        }

        // ---- layout and drawing ----

        private Font _labelFont, _valueFont, _tileLabelFont, _tileValueFont;
        // One set per dpi: with the meter on taskbars at different scalings, drawing one and then the
        // other would otherwise make and throw away four fonts every second.
        private readonly Dictionary<int, Font[]> _fontSets = new Dictionary<int, Font[]>();
        private float _fontPt;

        private void Fonts(int dpi)
        {
            // On the size the fonts are made at: a NaN would otherwise differ from itself, and every call would
            // throw away every dpi's fonts.
            float pt = SafeFont.Size(_pt);
            if (_fontPt != pt) { DisposeFonts(); _fontPt = pt; }
            Font[] set;
            if (!_fontSets.TryGetValue(dpi, out set))
            {
                float px = pt * dpi / 72f;
                set = new Font[]
                {
                    new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel),
                    new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel),
                    // A tile holds a small label over its value, as the overlay's tiles do.
                    new Font("Segoe UI", px * 0.78f, FontStyle.Regular, GraphicsUnit.Pixel),
                    new Font("Segoe UI", px * 1.02f, FontStyle.Bold, GraphicsUnit.Pixel)
                };
                _fontSets[dpi] = set;
            }
            _labelFont = set[0];
            _valueFont = set[1];
            _tileLabelFont = set[2];
            _tileValueFont = set[3];
        }

        private void DisposeFonts()
        {
            _widths.Clear();
            foreach (Font[] set in _fontSets.Values) foreach (Font f in set) f.Dispose();
            _fontSets.Clear();
            _labelFont = _valueFont = _tileLabelFont = _tileValueFont = null;
        }

        // Row pitch: the font's own line spacing (the font is sized in pixels, so the dpi passed here
        // does not rescale it).
        private int Pitch() { return (int)Math.Ceiling(_valueFont.GetHeight(96f)); }

        // One line of text; in the graphic style two, the label over the value beside a pie.
        private int StripThickness(int dpi)
        {
            Fonts(dpi);
            return (_style == MeterStyle.Graphic ? 2 : 1) * Pitch() + 2 * Scale(3, dpi);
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

            for (int i = 0; i < n; i++)
            {
                int c = i / b.Rows;
                MeterCell cell = cells[i];
                b.LabelW[c] = Math.Max(b.LabelW[c], W(cell.Label, _labelFont));
                int vw = Math.Max(W(cell.Widest, _valueFont), W(cell.Value, _valueFont));
                b.ValueW[c] = Math.Max(b.ValueW[c], vw);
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

        // Text widths, kept. The meter is laid out every second, but its labels and width templates
        // never change and its values keep coming back ("23%"), so after the first seconds measuring is a
        // lookup. Fonts are kept per dpi, so a font stands for its size too; new fonts start afresh.
        private readonly Dictionary<Font, Dictionary<string, int>> _widths = new Dictionary<Font, Dictionary<string, int>>();
        private Bitmap _probeBitmap;
        private Graphics _probe;

        private int W(string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            Dictionary<string, int> known;
            if (!_widths.TryGetValue(f, out known)) { known = new Dictionary<string, int>(); _widths[f] = known; }
            int w;
            if (known.TryGetValue(s, out w)) return w;
            if (_probe == null)
            {
                _probeBitmap = new Bitmap(1, 1);
                _probe = Graphics.FromImage(_probeBitmap);
                _probe.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            }
            w = Width(_probe, s, f);
            if (known.Count >= 512) known.Clear();   // speeds rarely repeat exactly: kept bounded
            known[s] = w;
            return w;
        }

        // ---- the graphic style: one row of pieces ----

        // A piece of the row: one pie, one tile, a pair of speeds (down over up, read over write), or a
        // reading drawn as text.
        internal sealed class Piece
        {
            public MeterShape Shape;
            public int First, Count, X, Width;
            public int LabelW;   // a pair: its labels' column
        }

        internal sealed class Row
        {
            public List<Piece> Pieces = new List<Piece>();
            public int Width, Height, Pitch, Pie, Tile;
            public bool TwoLines;   // tall enough for a label over a value
        }

        internal Row MeasureRow(List<MeterCell> cells, int height, int dpi)
        {
            Row r = new Row();
            r.Pitch = Pitch();
            r.Height = height;
            r.TwoLines = height >= 2 * r.Pitch;
            r.Pie = Math.Max(Scale(8, dpi), Math.Min(height - Scale(4, dpi), Scale(26, dpi)));
            if (!r.TwoLines) r.Pie = Math.Max(Scale(6, dpi), Math.Min(r.Pie, r.Pitch));
            r.Tile = Math.Max(r.Pitch, Math.Min(height, Scale(32, dpi)));
            int gap = Scale(5, dpi), pieceGap = Scale(12, dpi);

            {
                int x = 0;
                for (int i = 0; i < cells.Count; i++)
                {
                    MeterCell c = cells[i];
                    Piece p = new Piece();
                    p.Shape = c.Shape;
                    p.First = i;
                    p.Count = 1;
                    int vw = Math.Max(W(c.Widest, _valueFont), W(c.Value, _valueFont));
                    switch (c.Shape)
                    {
                        case MeterShape.Pie:
                            p.Width = r.Pie + gap + (r.TwoLines
                                ? Math.Max(W(c.Label, _labelFont), vw)
                                : W(c.Label, _labelFont) + gap + vw);
                            break;
                        case MeterShape.Tile:
                            p.Width = Math.Max(r.Tile, W(c.Short ?? c.Value, _tileValueFont) + Scale(8, dpi));
                            break;
                        case MeterShape.Rate:
                            // Two speeds in a row share a piece, one over the other.
                            if (r.TwoLines && i + 1 < cells.Count && cells[i + 1].Shape == MeterShape.Rate) p.Count = 2;
                            for (int k = i; k < i + p.Count; k++)
                            {
                                MeterCell ck = cells[k];
                                p.LabelW = Math.Max(p.LabelW, W(ck.Label, _labelFont));
                                vw = Math.Max(vw, Math.Max(W(ck.Widest, _valueFont), W(ck.Value, _valueFont)));
                            }
                            p.Width = p.LabelW + Scale(4, dpi) + vw;
                            break;
                        default:
                            p.LabelW = W(c.Label, _labelFont);
                            p.Width = p.LabelW + Scale(4, dpi) + vw;
                            break;
                    }
                    if (r.Pieces.Count > 0) x += pieceGap;
                    p.X = x;
                    x += p.Width;
                    r.Pieces.Add(p);
                    i += p.Count - 1;
                }
                r.Width = x;
            }
            return r;
        }

        private void DrawRow(Graphics g, List<MeterCell> cells, Row r, int x0, int top, int dpi, bool dark, Color ink, Color dim, Color alert)
        {
            Color track = dark ? Color.FromArgb(70, 70, 78) : Color.FromArgb(200, 200, 208);
            Color tileBack = dark ? Color.FromArgb(52, 52, 60) : Color.FromArgb(222, 222, 230);
            float cy = top + r.Height / 2f;
            int gap = Scale(5, dpi);
            // Two lines meet in the middle; one line sits centred.
            float line1 = cy - r.Pitch, line2 = cy, single = cy - r.Pitch / 2f;

            foreach (Piece p in r.Pieces)
            {
                int x = x0 + p.X;
                MeterCell c = cells[p.First];
                Color lc = (c.LabelInk != Color.Empty && dark) ? c.LabelInk : dim;
                switch (p.Shape)
                {
                    case MeterShape.Pie:
                    {
                        Rectangle pr = new Rectangle(x, (int)Math.Round(cy - r.Pie / 2f), r.Pie, r.Pie);
                        Fold.DrawPie(g, pr, c.Fraction, c.Alert ? alert : (c.Fill.IsEmpty ? ink : c.Fill), track);
                        int tx = x + r.Pie + gap;
                        // The label in its own colour where it has one: a battery's turns yellow on charge.
                        if (r.TwoLines)
                        {
                            Text(g, c.Label, _labelFont, lc, tx, line1);
                            Text(g, c.Value, _valueFont, c.Alert ? alert : ink, tx, line2);
                        }
                        else
                        {
                            Text(g, c.Label, _labelFont, lc, tx, single);
                            Text(g, c.Value, _valueFont, c.Alert ? alert : ink, tx + W(c.Label, _labelFont) + gap, single);
                        }
                        break;
                    }
                    case MeterShape.Tile:
                    {
                        RectangleF tr = new RectangleF(x, cy - r.Tile / 2f, p.Width, r.Tile);
                        SmoothingMode was = g.SmoothingMode;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (GraphicsPath path = Rounded(tr, Scale(4, dpi)))
                        using (SolidBrush b = new SolidBrush(tileBack)) g.FillPath(b, path);
                        g.SmoothingMode = was;
                        string v = c.Short ?? c.Value;
                        float lh = _tileLabelFont.GetHeight(96f), vh = _tileValueFont.GetHeight(96f);
                        bool both = lh + vh <= r.Tile + 1;
                        float y = both ? tr.Top + (r.Tile - lh - vh) / 2f : tr.Top + (r.Tile - vh) / 2f;
                        if (both)
                        {
                            Centered(g, c.Label, _tileLabelFont, dim, tr.Left, tr.Width, y);
                            y += lh;
                        }
                        Centered(g, v, _tileValueFont, c.Alert ? alert : ink, tr.Left, tr.Width, y);
                        break;
                    }
                    default:
                    {
                        // Speeds (and anything else): label and right-aligned value, one or two lines.
                        int valueRight = x + p.Width;
                        for (int k = 0; k < p.Count; k++)
                        {
                            MeterCell ck = cells[p.First + k];
                            Color lk = (ck.LabelInk != Color.Empty && dark) ? ck.LabelInk : dim;
                            float y = p.Count == 2 ? (k == 0 ? line1 : line2) : single;
                            Text(g, ck.Label, _labelFont, lk, x, y);
                            Text(g, ck.Value, _valueFont, ck.Alert ? alert : ink, valueRight - W(ck.Value, _valueFont), y);
                        }
                        break;
                    }
                }
            }
        }

        private static void Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, x, y, Typo);
        }

        private void Centered(Graphics g, string s, Font f, Color c, float left, float width, float y)
        {
            if (string.IsNullOrEmpty(s)) return;
            float w = W(s, f);
            Text(g, s, f, c, left + (width - w) / 2f, y);
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        internal Bitmap Draw(Size size, Rectangle content, int rows, int dpi, bool dark)
        {
            return Draw(_cells, size, content, rows, dpi, dark, _where == Where.Strip, _graphicNow);
        }

        private Bitmap Draw(List<MeterCell> cells, Size size, Rectangle content, int rows, int dpi, bool dark, bool strip, bool graphic)
        {
            Bitmap bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppArgb);
            DrawOn(bmp, cells, content, rows, dpi, dark, strip, graphic);
            return bmp;
        }

        // Draws a meter onto the meter's own picture, made at the right size or kept from the last time:
        // every pixel is cleared first, so a picture drawn over is the same as a new one.
        internal bool Paint(Surface s, List<MeterCell> cells, Size size, Rectangle content, int rows, int dpi, bool dark, bool strip, bool graphic)
        {
            if (!s.Fit(new Size(Math.Max(1, size.Width), Math.Max(1, size.Height)))) return false;
            DrawOn(s.Canvas, cells, content, rows, dpi, dark, strip, graphic);
            s.Copy();
            return true;
        }

        private void DrawOn(Bitmap bmp, List<MeterCell> cells, Rectangle content, int rows, int dpi, bool dark, bool strip, bool graphic)
        {
            Color ink, dim, alert;
            if (strip) { ink = _stripInk; dim = _stripDim; alert = _stripAlert; }
            else
            {
                ink = dark ? Color.FromArgb(242, 242, 245) : Color.FromArgb(24, 24, 28);
                dim = dark ? Color.FromArgb(168, 168, 176) : Color.FromArgb(92, 92, 100);
                alert = dark ? Color.FromArgb(255, 102, 102) : Color.FromArgb(196, 32, 32);
            }

            using (Graphics g = Graphics.FromImage(bmp))
            {
                // Transparent, but not fully: a pixel with zero alpha lets the click through to the
                // taskbar underneath, and the whole meter should answer to the mouse.
                g.Clear(strip ? _stripBack : Color.FromArgb(1, 0, 0, 0));
                // Grayscale antialiasing: ClearType needs an opaque background to blend against.
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (graphic)
                {
                    Row gr = MeasureRow(cells, content.Height, dpi);
                    int gx = strip ? content.Right - gr.Width : content.Left;   // the strip: near the clock
                    DrawRow(g, cells, gr, gx, content.Top, dpi, dark, ink, dim, alert);
                    return;
                }

                Block b = Measure(cells, rows, dpi);
                int x0 = content.Left, y0 = content.Top;
                if (strip)
                {
                    x0 = content.Right - b.Width;                       // right-aligned, near the clock
                    y0 = content.Top + (content.Height - b.Height) / 2;
                }
                for (int i = 0; i < cells.Count; i++)
                {
                    MeterCell c = cells[i];
                    int col = i / b.Rows, row = i % b.Rows;
                    int x = x0 + b.ColX[col], y = y0 + row * b.Pitch;

                    // A custom label colour (the net arrows) only where it can be seen: the default
                    // green and red are made for a dark background.
                    Color lc = (c.LabelInk != Color.Empty && dark) ? c.LabelInk : dim;
                    using (SolidBrush lb = new SolidBrush(lc))
                        g.DrawString(c.Label ?? "", _labelFont, lb, x, y, Typo);

                    // Values right-aligned in their column, so the digits line up.
                    int vw = W(c.Value, _valueFont);
                    int vx = x + b.LabelW[col] + b.Gap + (b.ValueW[col] - vw);
                    using (SolidBrush vb = new SolidBrush(c.Alert ? alert : ink))
                        g.DrawString(c.Value ?? "", _valueFont, vb, vx, y, Typo);
                }
            }
        }

        // A meter's picture, kept from one redraw to the next while its size stays the same: drawn into
        // Canvas, then copied with its alpha premultiplied - as UpdateLayeredWindow takes it - into a DIB
        // section, which the window is updated from. Each redraw used to make a new bitmap and a new GDI
        // copy of it, about once a second for every meter. The copy is GDI+'s own conversion, the one
        // Bitmap.GetHbitmap made before, so the pixels are the same. One GDI object, let go with the
        // meter's window (Spot.Teardown) or when the size changes.
        internal sealed class Surface : IDisposable
        {
            public Bitmap Canvas;
            public IntPtr Dib, Bits;
            public Size Size;

            // At this size: kept if it is already, made afresh if not. False if Windows would not make it.
            public bool Fit(Size size)
            {
                if (Canvas != null && Dib != IntPtr.Zero && Size == size) return true;
                Dispose();
                BITMAPINFOHEADER h = new BITMAPINFOHEADER();
                h.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                h.biWidth = size.Width;
                h.biHeight = -size.Height;   // top-down, row by row as GDI+ lays them out
                h.biPlanes = 1;
                h.biBitCount = 32;
                IntPtr bits;
                IntPtr dib = CreateDIBSection(IntPtr.Zero, ref h, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    if (dib != IntPtr.Zero) DeleteObject(dib);
                    return false;
                }
                Dib = dib;
                Bits = bits;
                Size = size;
                Canvas = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                return true;
            }

            // Canvas into the DIB, premultiplied.
            public void Copy()
            {
                GdiFlush();   // nothing of GDI's own may still be on its way into the bits
                BitmapData d = new BitmapData();
                d.Width = Size.Width;
                d.Height = Size.Height;
                d.Stride = Size.Width * 4;
                d.PixelFormat = PixelFormat.Format32bppPArgb;
                d.Scan0 = Bits;
                Canvas.LockBits(new Rectangle(Point.Empty, Size), ImageLockMode.ReadOnly | ImageLockMode.UserInputBuffer,
                    PixelFormat.Format32bppPArgb, d);
                Canvas.UnlockBits(d);
            }

            public void Dispose()
            {
                if (Canvas != null) { Canvas.Dispose(); Canvas = null; }
                if (Dib != IntPtr.Zero) { DeleteObject(Dib); Dib = IntPtr.Zero; }
                Bits = IntPtr.Zero;
                Size = Size.Empty;
            }
        }

        // Pushes the picture to the layered window. dst null keeps the position (a child is positioned
        // with SetWindowPos, in its parent's coordinates).
        private static bool Push(IntPtr hwnd, Surface s, POINT? dst)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            IntPtr old = SelectObject(mem, s.Dib);
            try
            {
                SIZE size = new SIZE(s.Size.Width, s.Size.Height);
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
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ---- environment ----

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

        // ---- interop ----

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int W, H; public SIZE(int w, int h) { W = w; H = h; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TOOLINFO
        {
            public int cbSize;
            public uint uFlags;
            public IntPtr hwnd;
            public IntPtr uId;
            public RECT rect;
            public IntPtr hinst;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszText;
            public IntPtr lParam;
            public IntPtr lpReserved;
        }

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
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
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
        // 32 bits a pixel, no colour table: the header alone is the whole BITMAPINFO.
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref TOOLINFO l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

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
        private const int WM_DPICHANGED = 0x02E0, WM_TIMER = 0x0113;
        private const int WM_LOOKED = 0x8000 + 0x4C;       // WM_APP: a look at the taskbar's buttons is done
        private const int TimerLook = 0x4C56;
        private const int MA_NOACTIVATE = 3;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint EVENT_OBJECT_CREATE = 0x8000, EVENT_OBJECT_REORDER = 0x8004;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const int OBJID_WINDOW = 0;
        private const int WM_MOUSEMOVE = 0x0200, WM_MOUSEHOVER = 0x02A1, WM_MOUSELEAVE = 0x02A3;
        private const uint TME_HOVER = 0x1, TME_LEAVE = 0x2, HOVER_DEFAULT = 0xFFFFFFFF;
        private const uint TTS_ALWAYSTIP = 0x1, TTS_NOPREFIX = 0x2;
        private const uint TTF_TRACK = 0x20, TTF_ABSOLUTE = 0x80;
        private const int TTM_TRACKACTIVATE = 0x0411, TTM_TRACKPOSITION = 0x0412, TTM_SETMAXTIPWIDTH = 0x0418;
        private const int TTM_GETBUBBLESIZE = 0x041E, TTM_ADDTOOLW = 0x0432, TTM_UPDATETIPTEXTW = 0x0439;
    }
}
