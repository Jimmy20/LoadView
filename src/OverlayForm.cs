using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LoadView
{
    // The draggable, semi-transparent overlay. Sections (clock, metric graphs, net totals,
    // top processes, drives, IP, date/weekday) are laid out in a user-defined order; each is
    // sizable/colorable/toggleable from Settings. Can float on top or behave like a normal
    // (coverable) window.
    internal sealed class OverlayForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_ACTIVATE = 0x0006;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const double GiB = 1024.0 * 1024.0 * 1024.0;

        private readonly MetricsSampler _sampler;
        private readonly ProcessSampler _procs;
        private readonly SystemInfoProvider _sysinfo;
        private readonly BatteryProvider _batteries;
        private readonly Timer _timer;
        // The helper's heartbeat on a clock of its own: the main tick follows the refresh setting,
        // which may be as slow as 10 s - longer than the helper waits for a heartbeat (8 s).
        private readonly Timer _beatTimer;
        private Settings _settings;

        private ClockPanel _clock;
        private GraphPanel _cpu, _gpu, _ram, _disk, _net, _power;
        private NetTotalsPanel _netTotals;
        // DATA: the data used this billing period (see DataUsage), which reads nothing while nothing
        // shows it - the section, the meter's reading or the data limit's notification.
        private DataPanel _dataPanel;
        private readonly DataUsage _data = new DataUsage(DataStore.DefaultPath());
        private string _dataLayout = "";
        private ListPanel _topCpu, _topRam, _topGpu, _topVram, _topDisk, _topNet;
        private VramKind _vramShown = VramKind.Unknown;   // what TOP VRAM was last laid out for (see VramVisible)
        // "Is the RAM enough?" (see RamVerdict), fed every tick, worded every few seconds.
        private readonly RamVerdict _ramVerdict = new RamVerdict();
        private DateTime _ramFedUtc = DateTime.MinValue, _ramWordedUtc = DateTime.MinValue;
        // The overlay's own hover texts: the RAM verdict's reason, what TOP VRAM counts.
        private readonly ToolTip _tips = new ToolTip();
        private readonly Dictionary<Control, string> _tipText = new Dictionary<Control, string>();
        private DrivesPanel _drives;
        private TilePanel _tempTiles, _fanTiles;
        private string _tileSig = "";     // relayout only when the set of tiles changes
        private BatteryPanel _battery;
        private string _batterySig = "";  // likewise for the battery tiles and their detail line
        private DateTime _lastBatteryUtc = DateTime.MinValue;
        private BatteryReading[] _shownBatteries = new BatteryReading[0];
        private IpPanel _ip;
        // Who is using the microphone and the camera (see MicWatch): watched only while the section, the
        // meter or a notification rule wants it; what was last put on screen, to redo only on a change.
        private MicPanel _micPanel;
        private readonly MicWatch _micWatch = new MicWatch();
        private MicState _micShown = MicState.Off;
        private string _micSig;   // null: worked out afresh at the next look
        private readonly Dictionary<string, Image> _flagCache = new Dictionary<string, Image>();
        // Connection quality (see ConnectionMonitor): pinged only while the section, or the meter's PING,
        // shows it. _connSig: which of the section's lines there are, to lay out again only when that
        // changes.
        private readonly ConnectionMonitor _conn = new ConnectionMonitor();
        // The sync folder (see SettingsSync): made once the window exists, so what it hands over can be
        // brought to the UI thread. How far it has got is its own to know; the overlay saves that.
        private SettingsSync _sync;
        private ConnPanel _connPanel;
        private string _connSig = "";
        private FooterPanel _footer;

        private ContextMenuStrip _menu;
        private ToolStripMenuItem _lockItem;
        private ToolStripMenuItem _topItem;
        private ToolStripMenuItem _reserveItem, _trayReserveItem;
        // "Dock to edge" submenus (one per menu: a ToolStripItem lives in one menu only), by DockSide.
        private readonly ToolStripMenuItem[] _dockItems = new ToolStripMenuItem[5];
        private readonly ToolStripMenuItem[] _trayDockItems = new ToolStripMenuItem[5];
        private ToolStripMenuItem _resetItem, _trayResetItem;
        private ToolStripMenuItem _meterItem, _trayMeterItem;
        // Shown only while the helper is in trouble (see CurrentTrouble): Try again, from the menu.
        private ToolStripMenuItem _helperItem, _trayHelperItem;
        private NotifyIcon _tray;

        // Notifications, shown from the tray icon (see Notifier). The reader is kept in a field so the
        // tick does not make a new delegate every second.
        private readonly Notifier _notifier;
        private readonly Func<NotifyInputs> _readNotify;
        private BatteryReading[] _allBatteries = new BatteryReading[0];   // every battery, the laptop's included

        // Drive health (see DiskHealth): the latest readings and the generation they came with, and what
        // has been seen and told of each drive across restarts - shared with the notification rules.
        private DiskHealthMemory _diskMemory;
        private DiskHealthReading[] _health = new DiskHealthReading[0];
        private int _healthGen = -1;
        private bool _healthDirty = true;   // the lines want building again: a new reading, a switch, a language
        private int _healthLines = -1;      // how many the DRIVES section was last laid out with

        // Every menu item with the English text it was built from, so a language change can relabel
        // the existing menus in place instead of rebuilding them (they are shared by every panel).
        private readonly Dictionary<ToolStripItem, string> _menuText = new Dictionary<ToolStripItem, string>();

        // Docking. With Reserve the strip is an appbar (see AppBar) and the shell keeps windows out of
        // it; without, the overlay only sits in _snapRect against the edge of the work area. Either
        // way the window fills the strip: a full-height column at the left or right, a band of side-
        // by-side sections at the top or bottom.
        private readonly AppBar _appBar = new AppBar();
        private DockChoice _dock = DockChoice.None;   // as applied (a refused reservation snaps instead)
        private Rectangle _snapRect = Rectangle.Empty;

        private bool _closing;   // set by ReleaseScreen: nothing docks again after that

        private bool Docked { get { return _dock.Side != DockSide.Off; } }
        private Rectangle DockRect { get { return _appBar.Active ? _appBar.Bounds : _snapRect; } }
        private bool _fullscreenApp;     // a fullscreen app is up on our monitor: stop asserting topmost

        // Compact readout on the taskbar (see TaskbarMeter), fed from the same samples as the panels.
        private readonly TaskbarMeter _meter = new TaskbarMeter();
        private readonly List<MeterCell> _meterCells = new List<MeterCell>();
        private SensorReading[] _meterSensors = new SensorReading[0];
        private DateTime _meterSensorsUtc = DateTime.MinValue;
        private MetricsSnapshot _lastSnapshot;

        // "Hide the overlay window" as applied, which can lag the setting: never while the Settings
        // dialog (owned by this window) is open, and only on a change, so Show / Hide still works.
        private bool _overlaySuppressed;
        private bool _inSettings;
        private bool _hideOnShown;

        // New-version check (see UpdateCheck): the open Settings dialog, so an answer that arrives
        // while it is up can still add its page; and the start time, to wait a little before asking.
        private SettingsForm _openSettings;
        private readonly DateTime _startedUtc = DateTime.UtcNow;

        // Broadcast when Explorer (re)creates the taskbar - after it crashed or was restarted.
        private static readonly int WM_TASKBARCREATED = RegisterWindowMessage("TaskbarCreated");

        private bool _dragging;
        private Point _dragMouseStart;
        private Point _dragFormStart;

        private string _driveSig = "";
        private string _activeSig = "";
        private bool _lastNetUnitBytes;
        private double _totalDownBytes, _totalUpBytes;

        // POWER (see PowerMath): the latest figures, whether the section has anything to show (it is laid
        // out again when that changes), and the energy counted for the running cost - created when a price
        // is first set, so without one there is no energy.ini at all.
        private PowerFigures _powerNow;
        private DateTime _powerSeenUtc = DateTime.MinValue;
        private bool _powerShown;
        // Once POWER has had a figure in this session it stays on screen, greyed, when the figure goes:
        // a laptop whose only figure is its battery would otherwise lose and regain a whole graph at
        // every plug-in. Forgotten when nothing wants the section any more.
        private bool _powerEverShown;
        private PowerTotal _powerKind = PowerTotal.None;
        private PowerLedger _ledger;
        private const double PowerHoldSec = 10;

        // The CPU's throttling state behind the "limited" badge (see CpuThrottleTracker).
        private readonly CpuThrottleTracker _throttle = new CpuThrottleTracker();

        // History (see HistoryRecorder): fed every tick from what the tick has read, shown in a window of
        // its own (see HistoryForm) - one at a time. The temperatures are taken from the sensors every few
        // seconds, as they move no faster.
        private readonly HistoryRecorder _history = new HistoryRecorder(HistoryStore.DefaultPath());
        private readonly double[] _historyValues = new double[HistoryCh.Count];
        private DateTime _historyTempsUtc = DateTime.MinValue;
        private double _historyCpuC = double.NaN, _historyGpuC = double.NaN, _historyDiskC = double.NaN;
        private HistoryForm _historyForm;
        private string _historyKey = Settings.SecCpu;   // the reading the window last showed
        private ToolStripMenuItem _historyItem, _trayHistoryItem;
        // A left press, for telling a click on a graph (its history) from a drag of the overlay.
        private Control _pressed;
        private Point _pressAt;
        private int _pressTick;

        // For anything that wants to react to the CPU being held back, not just draw a badge (a
        // notification rule, say). Only kept up to date while WantLimit() says it is read: such a rule
        // has to be added there.
        internal CpuThrottle Throttle { get { return _throttle == null ? new CpuThrottle() : _throttle.State; } }

        public OverlayForm()
        {
            _settings = Settings.Load();
            Log.Enabled = _settings.DebugLog;
            // The antivirus refused this very version's helper in an earlier session: no start, and no
            // setup, until Try again (see RememberBlocked). A refusal of another version is history.
            if (_settings.HelperBlocked == AppInfo.Version) _starts.RememberBlocked();
            else _settings.HelperBlocked = "";
            Startup.RemoveLegacyRunKey(); // clean up the HKCU\Run value older builds wrote
            _lastNetUnitBytes = _settings.NetUnitBytes;
            _sampler = new MetricsSampler();
            _procs = new ProcessSampler();
            _sysinfo = new SystemInfoProvider();
            _batteries = new BatteryProvider();
            DeviceReport.Earbuds = _batteries.Earbuds;
            DeviceReport.Vendors = _batteries.Vendors;
            DeviceReport.AirPods = _batteries.AirPods;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(12, 12, 14);
            Font = new Font("Segoe UI", 9f);
            DoubleBuffered = true;
            Text = "LoadView";

            BuildPanels();
            BuildTray();
            _notifier = new Notifier(_tray);
            _readNotify = ReadNotifyInputs;
            _diskMemory = DiskHealthMemory.ForUser();
            _notifier.DiskMemory = _diskMemory;
            // The overlay is a tool window that is seldom the active one; without ShowAlways its hover
            // texts would only appear after a click on it.
            _tips.ShowAlways = true;
            _tips.AutoPopDelay = 20000;
            ContextMenuStrip = SharedMenu();
            WireDrag(this);

            _timer = new Timer();
            _timer.Interval = 1000;
            _timer.Tick += OnTick;
            // Only while a job is on (see UpdateHelper): a timer that ticks for nothing keeps waking the
            // computer from its idle states.
            _beatTimer = new Timer();
            _beatTimer.Interval = 1000;
            _beatTimer.Tick += OnBeat;
            // Started and stopped with the helper (see WatchAwake).
            _awakeWatch = new System.Threading.Timer(OnAwakeWatch, null, System.Threading.Timeout.Infinite,
                System.Threading.Timeout.Infinite);

            // A click on the meter shows or hides the full overlay; a right-click gets the tray menu,
            // which is the one with Show / Hide in it.
            _meter.LeftClick += delegate { if (Visible) Visible = false; else ShowToFront(); };
            _meter.RightClick += ShowMeterMenu;
            // Where the meter ended up is sometimes known only a moment later; an open Settings page
            // that says where it is keeps up.
            _meter.StatusChanged += delegate
            {
                if (_openSettings != null && !_openSettings.IsDisposed) _openSettings.MeterMoved();
            };

            UpdateCheck.Answered += OnUpdateAnswered;
            HelperLink.TryAgainRequested += OnTryAgainRequested;
            // The watch answers on a thread of its own the moment something changes; the screen follows
            // at once rather than at the next tick.
            _micWatch.Changed += OnMicChanged;
            // The process lists are read only while they can be seen (see ApplySampling), and shown as soon
            // as they are read again; the open Settings dialog's sensor list fills in the same way.
            VisibleChanged += delegate { ApplySampling(); };
            _procs.Fresh += OnListsFresh;
            _sampler.SensorsFresh += OnSensorsFresh;
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= WS_EX_TOOLWINDOW; return cp; }
        }

        // ---------- panels ----------

        private void BuildPanels()
        {
            _clock = new ClockPanel();
            _cpu  = NewGraph("CPU",  false);
            _gpu  = NewGraph("GPU",  false);
            _ram  = NewGraph("MEM",  false);
            _disk = NewGraph("DISK", false);
            _net  = NewGraph("NET",  true);
            _net.Percent = false;
            _power = NewGraph("POWER", false);
            _power.Percent = false;
            _power.MinScale = 10;   // watts: an idle laptop's 3 W should not fill the graph

            _netTotals = new NetTotalsPanel();
            _dataPanel = new DataPanel();
            _topCpu = new ListPanel(); _topCpu.Header = "TOP CPU"; _topCpu.Kind = ListValue.Percent;
            _topRam = new ListPanel(); _topRam.Header = "TOP RAM"; _topRam.Kind = ListValue.Bytes;
            _topGpu = new ListPanel(); _topGpu.Header = "TOP GPU"; _topGpu.Kind = ListValue.Percent;
            _topVram = new ListPanel(); _topVram.Header = "TOP VRAM"; _topVram.Kind = ListValue.Bytes;
            _topDisk = new ListPanel(); _topDisk.Header = "TOP DISK"; _topDisk.Kind = ListValue.Rate;
            _topNet = new ListPanel(); _topNet.Header = "TOP NET"; _topNet.Kind = ListValue.Net;
            _drives = new DrivesPanel();
            _ip = new IpPanel();
            _connPanel = new ConnPanel();
            _footer = new FooterPanel();
            foreach (string key in Settings.FoldableSections)
            {
                string k = key;   // a fresh variable per pass, for the closure
                Fold f = FoldOf(PanelFor(k));
                if (f != null) f.ToggleRequested += delegate { ToggleCollapsed(k); };
            }

            _tempTiles = new TilePanel();
            _tempTiles.Header = "TEMPERATURES";
            _fanTiles = new TilePanel();
            _fanTiles.Header = "FANS (RPM)";
            _battery = new BatteryPanel();
            _micPanel = new MicPanel();
            // Muted or unmuted as the line showed it when it was clicked, not as it may be by the time the
            // audio engine is asked.
            _micPanel.MuteClicked += delegate { _micWatch.SetMute(MicWatch.MuteWish(_micShown.Mute)); };

            Control[] all = new Control[]
            {
                _clock, _micPanel, _tempTiles, _fanTiles, _battery, _cpu, _gpu, _ram, _disk, _net, _power,
                _netTotals, _dataPanel, _topCpu, _topRam, _topGpu, _topVram, _topDisk, _topNet, _drives, _ip, _connPanel, _footer
            };
            foreach (Control c in all)
            {
                c.ContextMenuStrip = SharedMenu();
                WireDrag(c);
                Controls.Add(c);
            }
        }

        private static GraphPanel NewGraph(string title, bool two)
        {
            GraphPanel p = new GraphPanel(two);
            p.Title = title;
            return p;
        }

        private Control PanelFor(string key)
        {
            switch (key)
            {
                case Settings.SecClock: return _clock;
                case Settings.SecCpu: return _cpu;
                case Settings.SecGpu: return _gpu;
                case Settings.SecMem: return _ram;
                case Settings.SecDisk: return _disk;
                case Settings.SecNet: return _net;
                case Settings.SecPower: return _power;
                case Settings.SecNetTotals: return _netTotals;
                case Settings.SecData: return _dataPanel;
                case Settings.SecTopCpu: return _topCpu;
                case Settings.SecTopRam: return _topRam;
                case Settings.SecTopGpu: return _topGpu;
                case Settings.SecTopVram: return _topVram;
                case Settings.SecTopDisk: return _topDisk;
                case Settings.SecTopNet: return _topNet;
                case Settings.SecDrives: return _drives;
                case Settings.SecIp: return _ip;
                case Settings.SecFooter: return _footer;
                case Settings.SecTemps: return _tempTiles;
                case Settings.SecFans: return _fanTiles;
                case Settings.SecBattery: return _battery;
                case Settings.SecConn: return _connPanel;
                case Settings.SecMic: return _micPanel;
            }
            return null;
        }

        // ---------- menus / tray ----------

        private ContextMenuStrip SharedMenu()
        {
            if (_menu != null) return _menu;
            _menu = new ContextMenuStrip();
            _lockItem = MenuItem(_menu.Items, "Lock", delegate { ToggleLock(); });
            _topItem = MenuItem(_menu.Items, "Always on top", delegate { ToggleAlwaysOnTop(); });
            DockMenu(_menu.Items, _dockItems);
            _reserveItem = MenuItem(_menu.Items, "Reserve screen space", delegate { ToggleReserve(); });
            _meterItem = MenuItem(_menu.Items, "Taskbar meter", delegate { ToggleMeter(); });
            MenuItem(_menu.Items, "Refresh WAN now", delegate { _sysinfo.RefreshWanNow(); });
            _helperItem = MenuItem(_menu.Items, "Try starting the helper again", delegate { TryHelperAgain(); });
            _menu.Opening += delegate { _helperItem.Visible = HelperLink.Trouble != HelperTrouble.None; };
            _resetItem = MenuItem(_menu.Items, "Reset position", delegate { ResetPosition(); });
            // On a graph, its own history; anywhere else the one shown last.
            _historyItem = MenuItem(_menu.Items, "History...", delegate { OpenHistory(GraphKey(_menu.SourceControl)); });
            _menu.Opening += delegate { _historyItem.Visible = HistoryOffered(); };
            MenuItem(_menu.Items, "Settings...", delegate { OpenSettings(); });
            MenuItem(_menu.Items, "Contact me", delegate { OpenContact(); });
            MenuItem(_menu.Items, "About", delegate { OpenAbout(); });
            _menu.Items.Add(new ToolStripSeparator());
            MenuItem(_menu.Items, "Exit", delegate { ExitApp(); });
            return _menu;
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Text = "LoadView";
            _tray.Icon = LoadTrayIcon();
            _tray.Visible = true;
            _tray.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ShowToFront();
            };
            // A click on a notification is a click on what it is about: bring the overlay up.
            _tray.BalloonTipClicked += delegate { ShowToFront(); };

            ContextMenuStrip tm = new ContextMenuStrip();
            MenuItem(tm.Items, "Show / Hide", delegate { ToggleVisible(); });
            tm.Items.Add(new ToolStripSeparator());
            DockMenu(tm.Items, _trayDockItems);
            _trayReserveItem = MenuItem(tm.Items, "Reserve screen space", delegate { ToggleReserve(); });
            _trayMeterItem = MenuItem(tm.Items, "Taskbar meter", delegate { ToggleMeter(); });
            MenuItem(tm.Items, "Refresh WAN now", delegate { _sysinfo.RefreshWanNow(); });
            _trayHelperItem = MenuItem(tm.Items, "Try starting the helper again", delegate { TryHelperAgain(); });
            tm.Opening += delegate { _trayHelperItem.Visible = HelperLink.Trouble != HelperTrouble.None; };
            _trayResetItem = MenuItem(tm.Items, "Reset position", delegate { ResetPosition(); });
            _trayHistoryItem = MenuItem(tm.Items, "History...", delegate { OpenHistory(null); });
            tm.Opening += delegate { _trayHistoryItem.Visible = HistoryOffered(); };
            MenuItem(tm.Items, "Settings...", delegate { OpenSettings(); });
            MenuItem(tm.Items, "Contact me", delegate { OpenContact(); });
            MenuItem(tm.Items, "About", delegate { OpenAbout(); });
            tm.Items.Add(new ToolStripSeparator());
            MenuItem(tm.Items, "Exit", delegate { ExitApp(); });
            _tray.ContextMenuStrip = tm;
        }

        private ToolStripMenuItem MenuItem(ToolStripItemCollection into, string english, EventHandler click)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(Lang.T(english));
            item.Click += click;
            into.Add(item);
            _menuText[item] = english;
            return item;
        }

        private static readonly string[] DockNames = { "Off", "Left", "Right", "Top", "Bottom" };

        private void DockMenu(ToolStripItemCollection into, ToolStripMenuItem[] items)
        {
            ToolStripMenuItem sub = MenuItem(into, "Dock to edge", null);
            for (int i = 0; i < DockNames.Length; i++)
            {
                DockSide side = (DockSide)i;   // a fresh variable per pass, for the closure
                items[i] = MenuItem(sub.DropDownItems, DockNames[i], delegate { DockTo(side); });
            }
        }

        private void LocalizeMenus()
        {
            foreach (KeyValuePair<ToolStripItem, string> e in _menuText) e.Key.Text = Lang.T(e.Value);
        }

        // Prefer the exe's own embedded icon so the tray and the .exe show the same glyph.
        private static Icon LoadTrayIcon()
        {
            try
            {
                Icon ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) return ico;
            }
            catch { }
            return MakeIcon();
        }

        private static Icon MakeIcon()
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    using (SolidBrush b1 = new SolidBrush(Color.FromArgb(0x4F, 0x8C, 0xFF)))
                    using (SolidBrush b2 = new SolidBrush(Color.FromArgb(0x36, 0xC7, 0x9B)))
                    using (SolidBrush b3 = new SolidBrush(Color.FromArgb(0xFF, 0x9F, 0x40)))
                    {
                        g.FillRectangle(b1, 4, 16, 6, 12);
                        g.FillRectangle(b2, 13, 9, 6, 19);
                        g.FillRectangle(b3, 22, 4, 6, 24);
                    }
                    IntPtr h = bmp.GetHicon();
                    try { return (Icon)Icon.FromHandle(h).Clone(); }
                    finally { DestroyIcon(h); }
                }
            }
            catch { return SystemIcons.Application; }
        }

        // ---------- dragging ----------

        private void WireDrag(Control c)
        {
            c.MouseDown += DragDown;
            c.MouseMove += DragMove;
            c.MouseUp += DragUp;
        }

        private void DragDown(object sender, MouseEventArgs e)
        {
            Fold fold = FoldOf(sender);
            bool chevron = fold != null && fold.OverChevron(e.Location);   // a click on the fold chevron
            // Kept for DragUp, which tells a click from a drag - locked or docked as well, where nothing moves.
            _pressed = e.Button == MouseButtons.Left && !chevron ? sender as Control : null;
            _pressAt = Control.MousePosition;
            _pressTick = Environment.TickCount;
            if (_settings.Locked || Docked || chevron) return;   // a docked overlay does not move
            if (sender == _micPanel && _micPanel.OverMute(e.Location)) return;   // a click that mutes
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragMouseStart = Control.MousePosition;
                _dragFormStart = Location;
            }
        }

        private void DragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point now = Control.MousePosition;
            Location = new Point(_dragFormStart.X + (now.X - _dragMouseStart.X),
                                 _dragFormStart.Y + (now.Y - _dragMouseStart.Y));
        }

        private void DragUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _dragging)
            {
                _dragging = false;
                SaveSettings();
            }
            // A short press that came up where it went down was a click: on a graph, its history. Measured on
            // the screen, as a drag carries the panel along with the mouse.
            Control pressed = _pressed;
            _pressed = null;
            if (e.Button == MouseButtons.Left && pressed != null && pressed == sender
                && IsClick(_pressAt, Control.MousePosition, unchecked(Environment.TickCount - _pressTick)))
                GraphClicked(pressed);
        }

        // Within the system's drag distance either way, and no longer than its double-click time: anything
        // more is a drag, or a press held while deciding - not a click.
        internal static bool IsClick(Point down, Point up, int heldMs)
        {
            Size d = SystemInformation.DragSize;
            return heldMs >= 0 && heldMs <= SystemInformation.DoubleClickTime
                && Math.Abs(up.X - down.X) <= Math.Max(2, d.Width) && Math.Abs(up.Y - down.Y) <= Math.Max(2, d.Height);
        }

        // ---------- commands ----------

        private void OpenSettings()
        {
            Settings original = _settings.Clone();
            // A newer release found earlier opens as the first page; a stale answer is refreshed in
            // the background, and if that finds one the page is added to the open dialog.
            UpdateInfo update = null;
            if (_settings.CheckUpdates)
            {
                update = UpdateCheck.Available;
                UpdateCheck.CheckIfOlderThan(TimeSpan.FromHours(1));
            }
            _inSettings = true;
            ApplySampling();   // the dialog lists every temperature there is: read them (see OnSensorsFresh)
            bool sensorsPending = _sampler.SensorsPending;   // asked before the list is made: on the safe side
            string staged = null;
            try
            {
                using (SettingsForm f = new SettingsForm(_settings.Clone(), PreviewSettings, _sampler.TileSensors,
                    delegate { return _meter.StatusEnglish; }, update, _batteries.Readings, _meter.Notes))
                {
                    _openSettings = f;
                    f.SensorsPending = sensorsPending;   // its temperature list fills in when they are read
                    f.TestNotification = _notifier.ShowTest;
                    f.ShowOutages = ShowOutageLog;
                    f.HistoryDelete = _history.Delete;
                    f.HistoryStatus = _history.Status;
                    if (f.ShowDialog(this) == DialogResult.OK)
                    {
                        PreviewSettings(f.Result);
                        SaveSettings(true);      // persist only on OK - kept, so the sync folder is told
                        _helperStateUnsaved = false;
                        staged = f.StagedUpdate;
                    }
                    else
                    {
                        PreviewSettings(original); // Cancel reverts the live preview
                    }
                }
            }
            finally { _inSettings = false; _openSettings = null; }
            ApplySampling();   // what only the dialog wanted is not read any more
            // An antivirus refusal (or its end) that came while the dialog was open: saved now, with
            // whatever the dialog left in place (an OK has just saved it already).
            if (_helperStateUnsaved) { _helperStateUnsaved = false; SaveSettings(); }
            if (_sync != null) _sync.LookSoon();   // another PC's change that waited for the dialog
            // The days kept were left as they were while the dialog was open (see ApplyHistory): now they count.
            ApplyHistory();
            if (staged != null && ApplyUpdate(staged)) return;
            ApplyOverlayVisibility();   // "Hide the overlay window" waits for the dialog to close
            if (_helperEngaged && NeedsSetup()) PromptAndSetup();   // so does asking for a setup
        }

        // Update now finished in Settings: the new exe goes in, starts, and this one closes the usual
        // way (settings saved, the taskbar and the screen edge given back). False if it could not.
        private bool ApplyUpdate(string staged)
        {
            string error;
            if (Updater.Swap(staged, out error)) { ExitApp(); return true; }   // see ExitApp: the setup's download window
            MessageBox.Show(this, Lang.F("LoadView could not replace its exe ({0}). Nothing was changed; the download "
                + "page has the new version.", error), "LoadView", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        // On the checker's worker thread.
        private void OnUpdateAnswered(object sender, EventArgs e)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new MethodInvoker(OfferUpdate)); }
            catch (InvalidOperationException) { }   // the window is going away
        }

        private void OfferUpdate()
        {
            if (_openSettings == null || _openSettings.IsDisposed || !_settings.CheckUpdates) return;
            _openSettings.ShowUpdate(UpdateCheck.Available);
        }

        // "Show outage log..." in Settings: the log as it is on disk, with what has ended so far.
        private void ShowOutageLog(IWin32Window owner)
        {
            using (OutageLogForm f = new OutageLogForm(_conn.Outages.Entries(DateTime.UtcNow), _conn.Outages.FilePath))
                f.ShowDialog(owner);
        }

        private void OpenAbout()
        {
            using (AboutForm a = new AboutForm())
                a.ShowDialog(this);
        }

        // Open the default mail client to contact the author.
        private void OpenContact()
        {
            try { System.Diagnostics.Process.Start("mailto:loadview@mull.cz?subject=LoadView"); }
            catch (Exception ex) { Log.Write("mailto", ex); }
        }

        private void ToggleLock()
        {
            _settings.Locked = !_settings.Locked;
            if (_lockItem != null) _lockItem.Checked = _settings.Locked;
            SaveSettings();
        }

        private void ToggleAlwaysOnTop()
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            TopMost = _settings.AlwaysOnTop;
            if (_settings.AlwaysOnTop) AssertTopmost();
            else if (IsHandleCreated)
                SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (_topItem != null) _topItem.Checked = _settings.AlwaysOnTop;
            SaveSettings();
        }

        // The fold of a graph or a process list; null for sections that do not fold.
        private static Fold FoldOf(object panel)
        {
            GraphPanel g = panel as GraphPanel;
            if (g != null) return g.Fold;
            ListPanel l = panel as ListPanel;
            return l != null ? l.Fold : null;
        }

        private void SetFoldable(bool on)
        {
            foreach (string key in Settings.FoldableSections)
            {
                Fold f = FoldOf(PanelFor(key));
                if (f != null) f.Collapsible = on;
            }
        }

        // The chevron on a graph or a list: fold it to one row, or back. Remembered like the other choices.
        private void ToggleCollapsed(string key)
        {
            if (_settings.Collapsed.Contains(key)) _settings.Collapsed.Remove(key);
            else _settings.Collapsed.Add(key);
            Fold f = FoldOf(PanelFor(key));
            if (f != null) f.Collapsed = _settings.Collapsed.Contains(key);
            DoLayout();
            ApplyRegion();
            SaveSettings();
        }

        private void ToggleMeter()
        {
            _settings.MeterOn = !_settings.MeterOn;
            ApplyMeter();
            ApplyConnection();   // the meter's PING may be all that wants the pings
            ApplyNetInputs();    // ... and its drives the drives
            ApplySampling();     // ... and its temperatures or GPU all that wants those
            UpdateMeter(_lastSnapshot);
            ApplyOverlayVisibility();
            SaveSettings();
        }

        private void ApplyMeter()
        {
            _meter.Apply(_settings.MeterOn, _settings.MeterPlace, _settings.MeterTextSize,
                _settings.MeterItems.Count > 0, _settings.MeterStyle, _settings.MeterDisplay, _settings.MeterPosition,
                _settings.MeterAvoid);
            if (_meterItem != null) _meterItem.Checked = _settings.MeterOn;
            if (_trayMeterItem != null) _trayMeterItem.Checked = _settings.MeterOn;
        }

        private void ShowMeterMenu(Point at)
        {
            if (_tray == null || _tray.ContextMenuStrip == null) return;
            // As for a tray icon: unless LoadView is the foreground app, clicking elsewhere would not
            // close the menu.
            if (IsHandleCreated) SetForegroundWindow(Handle);
            _tray.ContextMenuStrip.Show(at);
        }

        private bool OverlaySuppressed { get { return _settings.MeterOn && _settings.HideOverlay; } }

        // Hides or brings back the overlay when "Hide the overlay window" (with the meter on) changes.
        // Only on a change: a click on the meter or Show / Hide can still show it in the meantime.
        private void ApplyOverlayVisibility()
        {
            if (_inSettings) return;   // hiding the dialog's owner from under it is asking for trouble
            bool want = OverlaySuppressed;
            if (want == _overlaySuppressed) return;
            _overlaySuppressed = want;
            if (want) Visible = false;
            else
            {
                Visible = true;
                if (_settings.AlwaysOnTop) { TopMost = true; AssertTopmost(); }
            }
            ApplyDock();   // a hidden overlay keeps no strip of the screen for itself
        }

        // "Reserve screen space" in the menu. Floating, it docks to whichever side of its monitor the
        // overlay is nearer and reserves that strip (what the item did on its own in 3.1.0); docked,
        // it only switches the reservation, and "Dock to edge" is where the side changes.
        internal static DockChoice ReserveToggled(DockChoice current, DockSide nearer)
        {
            if (current.Side == DockSide.Off) return new DockChoice(nearer, true);
            return new DockChoice(current.Side, !current.Reserve);
        }

        private void ToggleReserve()
        {
            string sig = CurrentSig();
            DockSide nearer = DockSide.Right;
            if (IsHandleCreated)
            {
                Rectangle mon = Screen.FromHandle(Handle).Bounds;
                int centre = Left + Width / 2;
                nearer = centre < mon.Left + mon.Width / 2 ? DockSide.Left : DockSide.Right;
            }
            _settings.SetDock(sig, ReserveToggled(_settings.DockFor(sig), nearer));
            ApplyDock();
            SaveSettings();
        }

        // "Dock to edge" in the menu: the side; the reservation stays as it was (none when floating).
        private void DockTo(DockSide side)
        {
            string sig = CurrentSig();
            _settings.SetDock(sig, new DockChoice(side, _settings.DockFor(sig).Reserve));
            ApplyDock();
            SaveSettings();
        }

        // Makes the window match the dock remembered for the current display setup: claims or re-
        // claims a reserved strip, or snaps to the edge of the work area, or lets go and returns to
        // where the overlay floated before.
        private void ApplyDock()
        {
            if (!IsHandleCreated || _closing) return;
            DockChoice want = _overlaySuppressed ? DockChoice.None : _settings.DockFor(CurrentSig());

            if (want.Side == DockSide.Off)
            {
                if (Docked)
                {
                    _appBar.Undock();
                    _dock = DockChoice.None;
                    _snapRect = Rectangle.Empty;
                    DoLayout();          // back to the height of the content
                    RestorePosition();   // and to where it floated on this setup
                    ApplyRegion();
                }
                UpdateDockMenu();
                return;
            }

            // Remember where it floated, so undocking returns it there.
            if (!Docked) _settings.SetPos(CurrentSig(), Location.X, Location.Y);

            Screen screen = Screen.FromHandle(Handle);
            int thick = want.Horizontal ? BandHeight() : (int)(_settings.Width * Scale());
            _dock = want;
            if (want.Reserve)
            {
                AppBarEdge edge = AppBar.EdgeFor(want.Side);
                if (_appBar.Active && _appBar.Edge != edge) _appBar.Undock();
                Rectangle r = _appBar.Dock(Handle, edge, thick, screen);
                if (r.IsEmpty)
                {
                    Log.Write("dock: the shell refused the appbar registration; snapping without reserving");
                    _dock = new DockChoice(want.Side, false);
                }
            }
            else _appBar.Undock();

            if (!_appBar.Active) _snapRect = SnapRect(want.Side, thick, screen.WorkingArea);
            ApplyDockedBounds();
            UpdateDockMenu();
        }

        // Against an edge of the work area - so at the bottom it sits above the taskbar, not on it -
        // the full height for a side, the full width for the top or bottom.
        internal static Rectangle SnapRect(DockSide side, int thick, Rectangle wa)
        {
            switch (side)
            {
                case DockSide.Left: return new Rectangle(wa.Left, wa.Top, thick, wa.Height);
                case DockSide.Right: return new Rectangle(wa.Right - thick, wa.Top, thick, wa.Height);
                case DockSide.Top: return new Rectangle(wa.Left, wa.Top, wa.Width, thick);
                case DockSide.Bottom: return new Rectangle(wa.Left, wa.Bottom - thick, wa.Width, thick);
            }
            return Rectangle.Empty;
        }

        // A band at the top or bottom is as tall as a graph.
        private int BandHeight() { return (int)(_settings.GraphHeight * Scale()); }

        private void ApplyDockedBounds()
        {
            DoLayout();      // takes the strip's rectangle while docked
            ApplyRegion();
        }

        private void UpdateDockMenu()
        {
            for (int i = 0; i < _dockItems.Length; i++)
            {
                bool on = (int)_dock.Side == i;
                if (_dockItems[i] != null) _dockItems[i].Checked = on;
                if (_trayDockItems[i] != null) _trayDockItems[i].Checked = on;
            }
            bool reserved = _appBar.Active;
            if (_reserveItem != null) _reserveItem.Checked = reserved;
            if (_trayReserveItem != null) _trayReserveItem.Checked = reserved;
            if (_resetItem != null) _resetItem.Enabled = !Docked;
            if (_trayResetItem != null) _trayResetItem.Enabled = !Docked;
            // A docked overlay does not move anyway: Lock has nothing to do there (its tick stays
            // for when it floats again).
            if (_lockItem != null) _lockItem.Enabled = !Docked;
        }

        private void ToggleVisible()
        {
            Visible = !Visible;
            if (Visible && _settings.AlwaysOnTop) { TopMost = true; AssertTopmost(); }
        }

        // Bring the overlay to the foreground, even when it's a normal (non-topmost) window
        // or currently hidden/covered.
        private void ShowToFront()
        {
            if (!Visible) Visible = true;
            if (!IsHandleCreated) return;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (!_settings.AlwaysOnTop)
                SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetForegroundWindow(Handle);
        }

        private void ResetPosition()
        {
            if (Docked) return;   // the menu item is disabled then; this guards the tray race
            DoLayout();
            Location = DefaultLocation(Size);
            ApplyRegion();
            SaveSettings();
        }

        // Load (and cache) the flag PNG for a country code; null until the provider has a whole one. It is
        // read into memory and checked - its size from its header - before anything decodes it (see
        // SystemInfoProvider.FlagBytesOk). A file read whole that is no flag, or that GDI+ will not take, goes
        // back to the provider, which throws it away and fetches it again later; it, and a file not there yet,
        // are not looked at again until the provider has saved a new one - not on every tick. A file that could
        // not be read at all (held open by something else, say) is no verdict on it: looked at again in 30 s.
        private string _flagWaitCc;
        private int _flagWaitGen;
        private bool _flagWaitTimed;
        private int _flagWaitTick;
        private const int FlagLookAgainMs = 30000;
        private string _flagLoggedCc;   // its file could not be read, and the log said so: said once, not every 30 s

        private Image FlagImage(string cc)
        {
            if (string.IsNullOrEmpty(cc)) return null;
            Image img;
            if (_flagCache.TryGetValue(cc, out img)) return img;
            int gen = _sysinfo.FlagGeneration;   // before the look: a file saved during it is looked at again
            if (cc == _flagWaitCc && gen == _flagWaitGen
                && (!_flagWaitTimed || unchecked(Environment.TickCount - _flagWaitTick) < FlagLookAgainMs)) return null;
            _flagWaitCc = cc;
            _flagWaitGen = gen;
            _flagWaitTimed = false;
            string path = _sysinfo.FlagPath(cc);
            byte[] png;
            try
            {
                if (path == null || !System.IO.File.Exists(path)) return null;
                png = SystemInfoProvider.ReadFlagFile(path);
            }
            catch (Exception ex)
            {
                if (_flagLoggedCc != cc) Log.Write("flag " + cc + ": not readable just now", ex);
                _flagLoggedCc = cc;
                _flagWaitTimed = true;
                _flagWaitTick = Environment.TickCount;
                return null;
            }
            _flagLoggedCc = null;
            img = DecodeFlag(png);
            if (img == null) { _sysinfo.FlagUnusable(cc, gen); return null; }
            _flagCache[cc] = img;
            return img;
        }

        // A flag file's bytes as a bitmap of its own; null when they are not a whole flag, or GDI+ will not
        // take them.
        internal static Image DecodeFlag(byte[] png)
        {
            if (!SystemInfoProvider.FlagBytesOk(png)) return null;
            try
            {
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream(png))
                using (Image tmp = Image.FromStream(ms))
                    return new Bitmap(tmp);
            }
            catch (Exception) { return null; }
        }

        // The same from a file (the file is not kept open).
        internal static Image LoadFlag(string path) { return DecodeFlag(SystemInfoProvider.ReadFlagFile(path)); }

        // ---------- apply settings ----------

        // Apply settings to the overlay without persisting (used for live preview from the
        // Settings dialog; disk is written only on OK via SaveSettings).
        private void PreviewSettings(Settings s)
        {
            // Whether the antivirus refused the helper is the overlay's to know, not the dialog's: its
            // copy is from when it opened.
            s.HelperBlocked = _settings.HelperBlocked;
            _settings = s;
            ApplyVisuals();
            DoLayout();
            ApplyDock();
            ApplyOverlayVisibility();
            if (_settings.AlwaysOnTop) AssertTopmost();
            UpdateMeter(_lastSnapshot);
        }

        private void ApplyVisuals()
        {
            if (Lang.NeedsApply(_settings.Language))
            {
                Lang.Apply(_settings.Language);
                LocalizeMenus();
            }
            _tempTiles.Header = Lang.T("TEMPERATURES");
            _fanTiles.Header = Lang.T("FANS (RPM)");
            _battery.Header = Lang.T("BATTERIES");
            _topCpu.Header = Lang.T("TOP CPU");
            _topRam.Header = Lang.T("TOP RAM");
            _topGpu.Header = Lang.T("TOP GPU");
            _topVram.Header = Lang.T("TOP VRAM");
            _topDisk.Header = Lang.T("TOP DISK");
            _topNet.Header = Lang.T("TOP NET");
            _connPanel.Header = Lang.T("CONNECTION");
            _cpu.Title = Lang.T("CPU");
            _gpu.Title = Lang.T("GPU");
            _ram.Title = Lang.T("MEM");
            _disk.Title = Lang.T("DISK");
            _net.Title = Lang.T("NET");
            _power.Title = Lang.T("POWER");

            ApplyTheme();
            ApplyMeter();   // after the theme: the strip takes its colours from it
            ApplyHistory();
            Opacity = ClampOpacity(_settings.Opacity);
            TopMost = _settings.AlwaysOnTop;
            Log.Enabled = _settings.DebugLog;

            int ms = _settings.RefreshMs;
            if (ms < 200) ms = 200; else if (ms > 10000) ms = 10000;
            if (_timer != null) _timer.Interval = ms;
            if (_sampler != null) _sampler.IntervalMs = ms;
            if (_sampler != null) _sampler.ReadSleepingGpu = _settings.ReadSleepingGpu;

            _clock.SizePt = _settings.ClockSize;
            _clock.Ink = _settings.ClockColor;

            _footer.DateSizePt = _settings.DateSize;
            _footer.DaySizePt = _settings.DaySize;
            _footer.DateBold = _settings.DateBold;
            _footer.DayBold = _settings.DayBold;
            _footer.DateInk = _settings.DateColor;
            _footer.DayInk = _settings.DayColor;

            _drives.LabelSize = _settings.DriveLabelSize;
            _drives.LabelBold = _settings.DriveLabelBold;
            // Off is off: nothing read, no line and no hover text (taken away on the next tick).
            if (_sampler != null) _sampler.DiskHealthWanted = WantDiskHealth();
            _healthDirty = true;

            _topNet.Bits = !_settings.NetUnitBytes;
            foreach (ListPanel lp in new ListPanel[] { _topCpu, _topRam, _topGpu, _topVram, _topDisk, _topNet })
            {
                lp.TextSize = _settings.ListSize;
                lp.MaxRows = _settings.TopRows;
            }
            ApplyMemoryOptions();
            _ip.TextSize = _settings.IpSize;
            _connPanel.TextSize = _settings.ConnSize;
            ApplyConnection();

            _cpu.Accent = _settings.CpuColor;  _cpu.FixedMax = _settings.CpuMax;  _cpu.AlertThreshold = _settings.CpuAlert;
            _gpu.Accent = _settings.GpuColor;  _gpu.FixedMax = _settings.GpuMax;  _gpu.AlertThreshold = _settings.GpuAlert;
            _ram.Accent = _settings.MemColor;  _ram.FixedMax = _settings.MemMax;  _ram.AlertThreshold = _settings.MemAlert;
            _disk.Accent = _settings.DiskColor; _disk.FixedMax = _settings.DiskMax; _disk.AlertThreshold = _settings.DiskAlert;
            _net.Accent = _settings.NetDownColor; _net.Accent2 = _settings.NetUpColor;
            _net.FixedMax = _settings.NetMax;  _net.AlertThreshold = _settings.NetAlert;
            _power.Accent = _settings.PowerColor; _power.FixedMax = _settings.PowerMax; _power.AlertThreshold = _settings.PowerAlert;
            // The process lists' headings in their graphs' colours.
            _topCpu.HeaderInk = _settings.CpuColor;
            _topRam.HeaderInk = _settings.MemColor;
            _topGpu.HeaderInk = _settings.GpuColor;
            _topVram.HeaderInk = _settings.GpuColor;
            _topDisk.HeaderInk = _settings.DiskColor;
            _topNet.HeaderInk = _settings.NetDownColor;
            _net.MinScale = _settings.NetUnitBytes ? 0.1 : 1.0;

            _netTotals.TextSize = _settings.NetTotalsSize;
            _netTotals.DownColor = _settings.NetDownColor;
            _netTotals.UpColor = _settings.NetUpColor;

            _dataPanel.TextSize = _settings.DataSize;
            _dataPanel.Accent = _settings.NetDownColor;
            _dataPanel.AppRows = _settings.DataApps;
            _data.Configure(_settings);
            _dataLayout = "";   // the section's height follows its options: measured again on the next tick

            if (_lastNetUnitBytes != _settings.NetUnitBytes)
            {
                _lastNetUnitBytes = _settings.NetUnitBytes;
                _net.ClearHistory();
            }

            TilePanel[] tiles = new TilePanel[] { _tempTiles, _fanTiles };
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i].TilePx = _settings.TileHeight;
                tiles[i].ColumnsWanted = _settings.TileColumns;
                tiles[i].LabelSize = _settings.TileLabelSize;
                tiles[i].ValueSize = _settings.TileValueSize;
                tiles[i].Fahrenheit = _settings.TempFahrenheit;
                tiles[i].FillRow = _settings.TilesFill;
            }
            _battery.TilePx = _settings.TileHeight;
            _battery.LabelSize = _settings.TileLabelSize;
            _battery.ValueSize = _settings.TileValueSize;
            _battery.LowPct = _settings.BatteryLowPct;
            _micPanel.TextSize = _settings.ListSize;
            _micWatch.SetIgnored(_settings.MicIgnoreAlways, _settings.MicIgnore);
            _micWatch.SetWanted(WantMic(), WantCam());
            _micSig = null;   // worded again, in the language now set
            _batteries.SetWanted(WantBatteries(), _settings.BatteryLogitech, _settings.BatteryVendors, _settings.BatteryApple);
            _batteries.SetChosen(_settings.BatteryTiles);
            _batteries.SetSystemWanted(WantSystemBattery());
            bool power = WantPower();
            _sampler.Want(WantClock(), WantLimit(), power && _settings.PowerCpu, power && _settings.PowerGpu);
            _batterySig = "";   // names are translated and sizes may have changed: lay out again
            _lastBatteryUtc = DateTime.MinValue;

            // Fans have no "too hot", so only the temperature tiles get thresholds.
            _tempTiles.HotCpuC = _settings.TempHotCpuC;
            _tempTiles.HotGpuC = _settings.TempHotGpuC;
            _tempTiles.HotDiskC = _settings.TempHotDiskC;
            _tempTiles.HotOtherC = _settings.TempHotOtherC;

            // The helper reads this when it opens the sensors, so a change only takes effect when it
            // restarts.
            //
            // The first pass always writes the flag, even when the setting matches the field's
            // initial value: otherwise a flag file left behind by a crash (or by an earlier session
            // that had the option on) would keep the helper probing hardware the settings say to
            // leave alone. (It is also rewritten with every heartbeat - see SyncHelperFlags.)
            if (!_wideSensorsSynced || _wideSensorsApplied != _settings.WideSensors)
            {
                _wideSensorsSynced = true;
                _wideSensorsApplied = _settings.WideSensors;
                TempIpc.SetWideSensors(_settings.WideSensors);
                if (_helperEngaged && _engagedTemp)
                {
                    RestartHelper();
                    if (!_settings.WideSensors) _sampler.ClearExtraSensors();
                }
            }

            foreach (string key in Settings.FoldableSections)
            {
                Fold f = FoldOf(PanelFor(key));
                if (f != null) f.Collapsed = _settings.Collapsed.Contains(key);
            }

            _ip.ShowWan = _settings.ExternalIpEnabled;
            _ip.ShowCountry = _settings.ShowWanCountry;
            _ip.ShowFlag = _settings.ShowWanFlag;
            ApplyNetInputs();

            foreach (string key in Settings.AllSections)
            {
                Control c = PanelFor(key);
                if (c != null) c.Visible = _settings.GetShow(key);
            }

            if (_lockItem != null) _lockItem.Checked = _settings.Locked;
            if (_topItem != null) _topItem.Checked = _settings.AlwaysOnTop;

            UpdateHelper();
            RefreshMic();
            ApplySampling();   // last: it goes by the history's settings, applied above
        }

        // ---------- the helper: accurate CPU temperature and TOP NET (opt-in, scheduled task) ----------
        //
        // Both jobs need administrator rights - the temperature for the PawnIO driver, TOP NET to start
        // an event trace - so both run in the same helper, a SYSTEM task set up once with one UAC
        // prompt. The overlay itself never runs elevated: it asks for a job through a flag file,
        // keeps the helper alive with a heartbeat, and reads what it publishes.
        //
        // Starting it is rationed (see HelperStarts): at most two automatic starts a session, and none
        // once the antivirus has refused one - which is remembered for this version, so later sessions
        // do not try either. On 27 Dec 2026 a helper that would not start was asked for again every
        // 15 s, and each of those starts was a fresh Defender detection. Every time below that decides
        // when to start, look or write is awake time (AwakeClock): sleep and hibernation never make
        // anything look late.

        private bool _helperEngaged;      // some job is wanted this session
        private bool _engagedTemp, _engagedNet;
        private bool _promptedTemp, _promptedNet;   // asked for the setup this session, per job
        private bool _tempReady, _netReady;         // cached: set up for that job (temperature implies TOP NET)
        private readonly HelperStarts _starts = new HelperStarts();
        // Off the UI thread, once a second: the longest gap between two of its looks since HelperTick
        // last asked. A long gap there too means Windows froze the whole process (Modern Standby); a
        // gap on the UI thread alone is a window stuck for a while (see HelperStarts.Tick).
        private System.Threading.Timer _awakeWatch;
        private long _awakeLastMs = -1, _awakeMaxGapMs;
        private TaskSnapshot _runBefore;            // the task just before the last start, for its check
        private System.Diagnostics.Process _setupProc;   // the elevated setup this session started, until it ends
        private bool _setupPending;                 // ... and it has not been seen through yet
        private DateTime _setupLaunchedUtc = DateTime.MinValue;   // a setup we started may still be running
        private HelperTrouble _setupTrouble = HelperTrouble.None; // why a setup could not be done, until tried again
        private string _setupTroubleDetail = "";
        private bool _helperStateUnsaved;           // the antivirus refusal (or its end) waits for Settings to close
        private bool _heartbeatTempsCleaned;
        // Awake seconds (AwakeClock).
        private double _lastReadyCheck = double.NegativeInfinity;
        private double _lastHeartbeat = double.NegativeInfinity;
        private double _lastTempRead = double.NegativeInfinity;
        private double _lastNetRead = double.NegativeInfinity;
        private double _helperRestartAt = double.NaN;  // a restart is pending until then
        private int _readyChecks;         // drives the Ready() back-off
        private bool _wideSensorsApplied; // last value pushed to the helper's request flag
        private bool _wideSensorsSynced;  // false until the flag file has been made to match once

        // TOP NET's latest reading: received/sent bytes per second by process ID, or why there is none.
        private Dictionary<int, double[]> _netRates;
        private int _netError;

        // How old a published reading may be before it is ignored. Generous on purpose: the reader
        // publishes every ~2 s but can miss a cycle, and a tile that disappears for a few seconds is
        // worse than one showing a value a few seconds old. (Only what is shown depends on this;
        // whether the helper counts as gone is HelperStarts' business, in awake time.)
        private const double SensorMaxAgeSec = 30.0;
        // Network rates are only worth showing while they are current: the helper writes them every
        // second.
        private const double NetMaxAgeSec = 5.0;

        private bool WantTemp { get { return _settings.AccurateCpuTempDriver; } }
        private bool WantNet { get { return _settings.ShowTopNet; } }

        // Something wanted can run now.
        private bool HelperUsable() { return (WantTemp && _tempReady) || (WantNet && _netReady); }
        // Something wanted still waits for its setup.
        private bool NeedsSetup() { return (WantTemp && !_tempReady) || (WantNet && !_netReady); }

        // Engage/disengage the helper to match the settings.
        private void UpdateHelper()
        {
            bool temp = WantTemp, net = WantNet;
            // Switching a job off and on again asks for its setup again, if it is still missing.
            if (!temp) _promptedTemp = false;
            if (!net) { _promptedNet = false; _netRates = null; _netError = 0; }

            if (temp || net)
            {
                bool changed = !_helperEngaged || temp != _engagedTemp || net != _engagedNet;
                // A job switched on is the user's doing: this session's starts are theirs again. (An
                // antivirus refusal stays until Try again.)
                bool added = !_helperEngaged || (temp && !_engagedTemp) || (net && !_engagedNet);
                if (!_helperEngaged) WatchAwake(true);
                _helperEngaged = true;
                if (!_closing) _beatTimer.Start();
                _engagedTemp = temp;
                _engagedNet = net;
                if (added) _starts.Reset(false);
                if (changed) EngageHelper();
            }
            else if (_helperEngaged)
            {
                _helperEngaged = false;
                _engagedTemp = _engagedNet = false;
                _helperRestartAt = double.NaN;
                WatchAwake(false);
                _beatTimer.Stop();
                TempIpc.SetWants(false, false);
                TempIpc.ClearHeartbeat();   // helper self-exits within a second
                PublishTrouble();
            }
        }

        private void EngageHelper()
        {
            double now = AwakeClock.Now();
            CheckHelperReady();
            _lastReadyCheck = now;
            _readyChecks = 0;
            SyncHelperFlags();
            // No UAC: it runs elevated via the task. One already running takes the new flags within a
            // pass, so only a helper that is not there is started.
            if (HelperUsable() && _starts.Quiet(now)) StartHelper(now);
            // Not over the open Settings dialog, whose checkboxes apply live: OpenSettings asks once
            // it has closed with OK, and a Cancel never asks at all.
            if (NeedsSetup() && !_inSettings) PromptAndSetup();
            PublishTrouble();
        }

        private void CheckHelperReady()
        {
            _tempReady = WantTemp && PawnIoSetup.Ready(true);
            _netReady = _tempReady || (WantNet && PawnIoSetup.Ready(false));
        }

        // Tell the helper what to do. Only jobs that are set up: a request the helper cannot serve
        // would only fill its log. Rewritten with every heartbeat, because a setup may have made in\
        // afresh.
        private void SyncHelperFlags()
        {
            TempIpc.SetWants(WantTemp && _tempReady, WantNet && _netReady);
            TempIpc.SetWideSensors(_settings.WideSensors);
        }

        // The one place the helper is started from: a heartbeat, the flags, and a request to Task
        // Scheduler - only as far as HelperStarts allows (two starts a session, SpacingSec apart, none
        // after the antivirus refused one). How the start went is looked at a few seconds later (see
        // WatchHelper). False when it did not ask.
        private bool StartHelper(double now)
        {
            if (!HelperUsable() || !_starts.MayStart(now)) return false;
            if (!_heartbeatTempsCleaned)
            {
                _heartbeatTempsCleaned = true;
                TempIpc.CleanHeartbeatTemps();
            }
            SyncHelperFlags();
            TempIpc.WriteHeartbeat();
            _lastHeartbeat = now;
            TaskSnapshot before;
            bool asked = PawnIoSetup.RunHelperTask(out before);
            _runBefore = before;
            _starts.Started(now, asked);
            if (!asked) Log.Write("helper: Task Scheduler did not take the start request");
            return true;
        }

        // Stop the helper and start it again a moment later. Without the pause the next heartbeat
        // could land before the old helper noticed the missing one, and it would carry on unchanged.
        // The start goes through StartHelper like any other (see HelperTick).
        private void RestartHelper()
        {
            TempIpc.ClearHeartbeat();
            _helperRestartAt = AwakeClock.Now() + 2;
        }

        // Try again, from Settings or the menu: this session's starts and an antivirus refusal are
        // forgotten, a missing setup is offered again, and the helper is started once more.
        private void TryHelperAgain()
        {
            if (!_helperEngaged) return;
            double now = AwakeClock.Now();
            _starts.Reset(true);
            ForgetBlocked();
            _setupTrouble = HelperTrouble.None;
            _setupTroubleDetail = "";
            _promptedTemp = _promptedNet = false;
            CheckHelperReady();
            _lastReadyCheck = now;
            _readyChecks = 0;
            if (HelperUsable()) StartHelper(now);
            bool setup = NeedsSetup();
            HelperLink.SetupWaits = setup && _inSettings;
            if (setup && !_inSettings) PromptAndSetup();
            PublishTrouble();
        }

        private void OnTryAgainRequested(object sender, EventArgs e)
        {
            if (!IsDisposed) TryHelperAgain();
        }

        // The antivirus would not let the helper start: not again by itself for this version - in
        // this session or a later one (settings.ini: helperblocked=<version>) - until Try again or an
        // update.
        private void RememberBlocked()
        {
            if (_settings.HelperBlocked == AppInfo.Version) return;
            _settings.HelperBlocked = AppInfo.Version;
            SaveHelperState();
        }

        private void ForgetBlocked()
        {
            if (string.IsNullOrEmpty(_settings.HelperBlocked)) return;
            _settings.HelperBlocked = "";
            SaveHelperState();
        }

        // Saved now - or, while the Settings dialog is open (_settings then holds what it has not
        // confirmed yet), once it has closed.
        private void SaveHelperState()
        {
            if (_inSettings) _helperStateUnsaved = true;
            else SaveSettings();
        }

        private void SetSetupTrouble(HelperTrouble t, string detail)
        {
            _setupTrouble = t;
            _setupTroubleDetail = detail ?? "";
            PublishTrouble();
        }

        // Why the helper is not doing its job, if it is not - for TOP NET's list, the line under the
        // temperature tiles, the menu and Settings.
        private HelperTrouble CurrentTrouble(double now, out string detail)
        {
            detail = "";
            if (!_helperEngaged) return HelperTrouble.None;
            if (_starts.Blocked) return HelperTrouble.Blocked;
            if (_setupTrouble != HelperTrouble.None && NeedsSetup())
            {
                detail = _setupTroubleDetail;
                return _setupTrouble;
            }
            if (!HelperUsable()) return HelperTrouble.None;   // waiting for its setup: TOP NET says so
            return _starts.Trouble(now);
        }

        private void PublishTrouble()
        {
            string detail;
            HelperTrouble t = CurrentTrouble(AwakeClock.Now(), out detail);
            HelperLink.Publish(t, detail);
        }

        // The question before the one-time setup. full: the temperature's setup, which covers TOP NET
        // too; otherwise TOP NET's alone. hadTemp / hadNet: what the installed setup was for, which
        // tells a first install from a re-run after an update. Every variant says, just before its
        // question, that a work computer's security software may take this for an attack.
        internal static string SetupPromptText(bool full, bool hadTemp, bool hadNet, bool wantNet, out string title)
        {
            string body, ask;
            if (full)
            {
                title = Lang.T("LoadView — accurate CPU temperature");
                if (!hadTemp)
                {
                    body = Lang.T("To show the real CPU temperature, LoadView needs two things: the small hardware-"
                        + "sensor driver PawnIO (free, open-source, digitally signed) and a reader that runs "
                        + "with system rights — the CPU's temperature register cannot be read without "
                        + "them.") + "\r\n\r\n"
                        + Lang.T("Windows will ask for administrator permission once, and again after each "
                        + "LoadView update. Otherwise the temperature appears silently on every launch, and it "
                        + "keeps working even if your Windows account is not an administrator. It also works "
                        + "with Windows Memory Integrity turned on.");
                    ask = Lang.T("Set it up now?");
                }
                else
                {
                    body = wantNet && hadNet
                        ? Lang.T("LoadView has been updated, so the accurate CPU temperature and TOP NET need "
                          + "their one-time setup again (the helper that runs with system rights has to be "
                          + "refreshed).")
                        : Lang.T("LoadView has been updated, so the accurate CPU temperature needs its one-time "
                          + "setup again (the reader that runs with system rights has to be refreshed).");
                    ask = Lang.T("Windows will ask for administrator permission once. Run it now?");
                }
            }
            else
            {
                title = Lang.T("LoadView — TOP NET");
                if (hadNet)
                {
                    body = Lang.T("LoadView has been updated, so TOP NET needs its one-time setup again (the "
                        + "helper that runs with system rights has to be refreshed).");
                    ask = Lang.T("Windows will ask for administrator permission once. Run it now?");
                }
                else
                {
                    body = Lang.T("TOP NET shows which programs use the network. Windows tells that only to "
                        + "programs with administrator rights, so LoadView sets up a small helper that runs "
                        + "with system rights while LoadView is open. LoadView itself keeps running without "
                        + "them.") + "\r\n\r\n"
                        + Lang.T("The helper only counts the bytes each program sends and receives: no "
                        + "addresses, no content, and nothing is sent anywhere.");
                    ask = Lang.T("Windows will ask for administrator permission once, and again after each "
                        + "LoadView update. Set it up now?");
                }
            }
            return body + "\r\n\r\n" + Lang.T(WorkComputerWarning) + "\r\n\r\n" + ask;
        }

        internal const string WorkComputerWarning = "On a work or managed computer, security software may treat "
            + "this as an attack. Ask your IT department first.";

        // One-time, one-UAC setup: stage the helper into an admin-only folder and register the SYSTEM
        // task that runs it - and for the temperature also install the PawnIO driver and the sensor
        // library. A temperature setup covers TOP NET too.
        private void PromptAndSetup()
        {
            // The antivirus refused this version's helper: no setup either (it would copy the same exe
            // again) until Try again - which says so wherever the helper's state is shown.
            if (_starts.Blocked) return;
            if (_setupFetching) return;   // the user has just said yes; its downloads are under way
            // Each job is offered once per session. A temperature setup covers TOP NET as well, so
            // after it has been declined, switching TOP NET on still offers TOP NET's own.
            bool askTemp = WantTemp && !_tempReady && !_promptedTemp;
            bool askNet = WantNet && !_netReady && !_promptedNet;
            if (!askTemp && !askNet) return;
            bool full = askTemp;
            if (full) _promptedTemp = true;
            if (WantNet) _promptedNet = true;

            // What the installed setup was for tells a first install from a re-run after an update.
            string[] old = TempIpc.InstalledStamp();
            int oldSchema = 0;
            if (old != null) int.TryParse(old[0], out oldSchema);
            bool hadTemp = old != null && old.Length == 3 && old[2] != "none";
            bool hadNet = oldSchema >= 3;   // a helper from before 3.5.0 never did TOP NET
            string title;
            string msg = SetupPromptText(full, hadTemp, hadNet, WantNet, out title);

            // Never asked for administrator rights from a folder where Windows or .NET could load a
            // planted DLL into the elevated process before a line of LoadView runs (see Elevation).
            string planted = Elevation.PlantedBesideSelf();
            if (planted != null)
            {
                Log.Write("helper setup not offered: " + planted + " sits next to the exe");
                SetSetupTrouble(HelperTrouble.Planted, planted);
                MessageBox.Show(this, HelperLink.Text(HelperTrouble.Planted, planted), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult r = MessageBox.Show(this, msg, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;

            if (!full) { LaunchSetup("--net-setup", title); return; }

            // What the setup installs is fetched first, as the logged-on user: this process is the one
            // that has the proxy's credentials, and the elevated setup then downloads nothing itself.
            // The elevated side checks each file's hash (and the installer's signature) itself, so it
            // isn't trusting us. Only what is not installed yet - in a small window of its own (see
            // SetupFetchForm): the overlay and the helper's heartbeat go on meanwhile, and the prompt
            // that follows comes from the window in front.
            bool needZip = !TempIpc.LibraryReady(), needDriver = !PawnIoSetup.DriverInstalled();
            _setupTrouble = HelperTrouble.None;   // a new try: what went wrong last time is not news
            _setupTroubleDetail = "";
            if (!needZip && !needDriver) { LaunchSetup("--temp-setup \"\" \"\"", title); return; }

            bool ok;
            _setupFetching = true;
            PublishTrouble();
            try
            {
                using (SetupFetchForm f = new SetupFetchForm(title, needZip, needDriver))
                {
                    _setupWindow = f;
                    f.Fetched = delegate
                    {
                        // Switched off meanwhile, or set up by somebody else: nothing to ask for any more.
                        if (_closing || IsDisposed || !WantTemp || _tempReady) return;
                        LaunchSetup("--temp-setup \"" + f.Zip + "\" \"" + f.Installer + "\"", title);
                    };
                    if (f.ShowDialog(this) != DialogResult.OK) { ok = true; return; }   // cancelled: as a No
                    ok = f.Ok;
                }
            }
            finally
            {
                _setupFetching = false;
                _setupWindow = null;
                if (!_closing && !IsDisposed) PublishTrouble();
            }
            if (_closing || IsDisposed) return;
            if (!ok && WantTemp && !_tempReady)
            {
                // No administrator prompt for a setup that could only fail.
                SetSetupTrouble(HelperTrouble.Offline, "");
                MessageBox.Show(this, HelperLink.Text(HelperTrouble.Offline, ""), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // The temperature switched off meanwhile and TOP NET on: TOP NET's own setup, now.
            if (!WantTemp && NeedsSetup() && !_inSettings) PromptAndSetup();
        }

        // A setup download is under way (see PromptAndSetup): no second prompt meanwhile.
        private bool _setupFetching;
        private SetupFetchForm _setupWindow;

        // Exit, from the overlay's menu or the tray's. The tray and the meter still work while the
        // setup's download window is open, so Exit can come from inside its loop: that window goes
        // first (as a Cancel), and the overlay closes once the loop has ended - not from within it,
        // under whatever called the setup.
        private void ExitApp()
        {
            if (_setupWindow != null && !_setupWindow.IsDisposed)
            {
                _setupWindow.Close();
                try { BeginInvoke(new MethodInvoker(Close)); } catch { }
                return;
            }
            Close();
        }

        // The one UAC prompt, and the elevated setup behind it. What was checked before the question is
        // checked again here: the downloads may have taken minutes, and meanwhile the antivirus may have
        // refused the helper, or a DLL may have arrived next to LoadView.exe (see Elevation).
        private void LaunchSetup(string args, string title)
        {
            if (_starts.Blocked) { PublishTrouble(); return; }
            string planted = Elevation.PlantedBesideSelf();
            if (planted != null)
            {
                Log.Write("helper setup not started: " + planted + " sits next to the exe");
                SetSetupTrouble(HelperTrouble.Planted, planted);
                MessageBox.Show(HelperLink.Text(HelperTrouble.Planted, planted), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(
                    Application.ExecutablePath, args);
                psi.UseShellExecute = true;
                psi.Verb = "runas";   // the one UAC prompt
                // Not the folder LoadView sits in: the elevated setup starts in System32.
                psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
                System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi);
                if (_setupProc != null) _setupProc.Dispose();
                _setupProc = p;   // its exit code says how it went (see WatchSetup); null if Windows gave none
                _setupPending = true;
                _setupLaunchedUtc = DateTime.UtcNow;
                _setupTrouble = HelperTrouble.None;
                _setupTroubleDetail = "";
                _readyChecks = 0;     // check again soon: it takes seconds, not minutes
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // 225 / 226: the antivirus would not let the setup start - the same as refusing the helper.
                if (ex.NativeErrorCode == 225 || ex.NativeErrorCode == 226)
                {
                    Log.Write("helper setup launch blocked by the antivirus", ex);
                    _starts.RememberBlocked();
                    RememberBlocked();
                }
                else Log.Write("helper setup launch (UAC declined?)", ex);
            }
            catch (Exception ex) { Log.Write("helper setup launch", ex); }
            PublishTrouble();
        }

        // The watch runs only while a job is on.
        private void WatchAwake(bool on)
        {
            if (_awakeWatch == null) return;
            if (on)
            {
                System.Threading.Interlocked.Exchange(ref _awakeLastMs, -1);
                System.Threading.Interlocked.Exchange(ref _awakeMaxGapMs, 0);
                _awakeWatch.Change(1000, 1000);
            }
            else _awakeWatch.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }

        // A thread-pool thread, every second while a job is on (see _awakeWatch).
        private void OnAwakeWatch(object state)
        {
            long now = (long)(AwakeClock.Now() * 1000);
            long last = System.Threading.Interlocked.Exchange(ref _awakeLastMs, now);
            if (last < 0) return;
            long gap = now - last, max;
            do
            {
                max = System.Threading.Interlocked.Read(ref _awakeMaxGapMs);
                if (gap <= max) return;
            }
            while (System.Threading.Interlocked.CompareExchange(ref _awakeMaxGapMs, gap, max) != max);
        }

        // Every 3 s while a job is on and no restart is pending (see _beatTimer).
        private void OnBeat(object sender, EventArgs e)
        {
            if (_helperEngaged && double.IsNaN(_helperRestartAt)) Beat(AwakeClock.Now());
        }

        private void Beat(double now)
        {
            if (now - _lastHeartbeat < 3) return;
            _lastHeartbeat = now;
            SyncHelperFlags();
            TempIpc.WriteHeartbeat();
        }

        // Once a tick while a job is on. Everything here is throttled below the tick rate: the
        // heartbeat and the reads are I/O on the UI thread, Task Scheduler is asked only around a
        // start and when the helper has gone quiet, and the helper itself only publishes every 2 s.
        private void HelperTick()
        {
            double now = AwakeClock.Now();
            // The whole process was frozen if the watch saw a gap of its own, or - when this tick runs
            // before the watch's first look after a wake - has not looked for a while. While only the
            // window is stuck, the watch keeps looking every second.
            long gapMs = System.Threading.Interlocked.Exchange(ref _awakeMaxGapMs, 0);
            long lastMs = System.Threading.Interlocked.Read(ref _awakeLastMs);
            bool whole = gapMs > 5000 || (lastMs >= 0 && (long)(now * 1000) - lastMs > 5000);
            _starts.Tick(now, whole);
            WatchSetup();

            // A restart in progress: no heartbeat until the old helper has gone, then a fresh start.
            bool restarting = !double.IsNaN(_helperRestartAt);
            if (restarting && now >= _helperRestartAt)
            {
                _helperRestartAt = double.NaN;
                restarting = false;
                // The user changed a setting the helper reads only as it starts: their doing, so this
                // session's starts are theirs again - and the start goes through the budget all the
                // same (an antivirus refusal stays).
                _starts.Reset(false);
                StartHelper(now);
            }
            if (!restarting) Beat(now);

            // Back off while waiting for the one-time setup: Ready() ends in a late-bound COM
            // round-trip to Task Scheduler, and if the user declines the UAC prompt this would
            // otherwise repeat every 4 s for the rest of the session.
            double readyGap = _readyChecks < 5 ? 4.0 : (_readyChecks < 10 ? 30.0 : 60.0);
            if (NeedsSetup() && now - _lastReadyCheck >= readyGap)
            {
                bool was = HelperUsable();
                bool wasTemp = _tempReady, wasNet = _netReady;
                CheckHelperReady();
                _lastReadyCheck = now;
                _readyChecks++;
                if (HelperUsable() && (!was || _tempReady != wasTemp || _netReady != wasNet))
                {
                    // Just set up. By the setup this overlay started: the user has just agreed to it, so
                    // the session's starts - and an antivirus refusal - are forgotten.
                    if (_setupPending)
                    {
                        _setupPending = false;
                        _setupTrouble = HelperTrouble.None;
                        _starts.Reset(true);
                        ForgetBlocked();
                        // What it installed came from these: not needed again unless it is (and then
                        // fetched anew).
                        if (_tempReady) TempIpc.DeleteSetupDownloads();
                    }
                    // Start it now rather than at the next look - within the budget.
                    if (!restarting) StartHelper(now);
                }
            }

            if (!restarting && HelperUsable()) WatchHelper(now);
            PublishTrouble();
        }

        // The elevated setup this session started: once it has ended, check for its result at once,
        // and keep its reason when it refused to use a folder that is not LoadView's own.
        private void WatchSetup()
        {
            if (_setupProc == null) return;
            bool ended;
            try { ended = _setupProc.HasExited; }
            catch { ended = true; }
            if (!ended) return;
            int code = -1;   // unknown: the handle to an elevated process may not let it be read
            try { code = _setupProc.ExitCode; } catch { }
            try { _setupProc.Dispose(); } catch { }
            _setupProc = null;
            _setupLaunchedUtc = DateTime.MinValue;
            _lastReadyCheck = double.NegativeInfinity;   // look now, not at the next back-off step
            _readyChecks = 0;
            if (code > 0) _setupPending = false;
            if (code != PawnIoSetup.SetupOk) Log.Write("helper setup ended with " + code);
            switch (code)
            {
                case PawnIoSetup.SetupDataNotOurs: SetSetupTrouble(HelperTrouble.SetupRefused, TempIpc.SharedDir()); break;
                case PawnIoSetup.SetupProgNotOurs: SetSetupTrouble(HelperTrouble.SetupRefused, TempIpc.ProgDir()); break;
                case PawnIoSetup.SetupFailed: SetSetupTrouble(HelperTrouble.SetupFailed, ""); break;
                case PawnIoSetup.SetupPlanted:
                    SetSetupTrouble(HelperTrouble.Planted, Elevation.PlantedBesideSelf() ?? "?");
                    break;
            }
        }

        // The helper is set up: how its last start went, what it publishes, and - within the budget
        // only - a new start when it has gone.
        private void WatchHelper(double now)
        {
            if (_starts.CheckDue(now))
            {
                TaskStartResult r = _starts.Checked(now, HelperStarts.Classify(_runBefore, PawnIoSetup.HelperTaskState()));
                if (r == TaskStartResult.Blocked)
                {
                    Log.Write("helper: the antivirus would not let it start; not again for this version without Try again");
                    RememberBlocked();
                }
                else if (r == TaskStartResult.Failed) Log.Write("helper: start " + _starts.Attempts + " did not run");
            }

            // The readings' own times are the helper's wall clock, so their age is too.
            DateTime utc = DateTime.UtcNow;

            // TOP NET every second (the helper publishes that often), so the list keeps pace with the
            // NET graph beside it.
            if (WantNet && _netReady && now - _lastNetRead >= 0.9)
            {
                _lastNetRead = now;
                DateTime nw; int err;
                Dictionary<int, double[]> rates = TempIpc.ReadNet(out nw, out err);
                bool fresh = nw != DateTime.MinValue && (utc - nw).TotalSeconds < NetMaxAgeSec;
                _netRates = fresh ? rates : null;
                _netError = fresh ? err : 0;
                if (_netRates != null || _netError != 0) _starts.Alive(now);
            }

            if (WantTemp && _tempReady && now - _lastTempRead >= 2)
            {
                _lastTempRead = now;
                // Chipset + fan readings, if the wider probing is switched on. Only what actually
                // arrived is merged in: a read that failed, or data old enough that the helper is
                // plainly gone, says nothing about whether a given fan still exists, and the
                // readings expire by themselves — so there is deliberately nothing to clear here.
                if (_settings.WideSensors)
                {
                    DateTime sw;
                    SensorReading[] extra = TempIpc.ReadSensors(out sw);
                    if (sw != DateTime.MinValue && (utc - sw).TotalSeconds < SensorMaxAgeSec)
                    {
                        _sampler.SetExtraSensors(extra);
                        _starts.Alive(now);
                    }
                }

                double hc; DateTime hw;
                if (TempIpc.TryReadCpuTemp(out hc, out hw) && (utc - hw).TotalSeconds < SensorMaxAgeSec)
                {
                    _sampler.SetCpuTempOverride(hc);
                    _starts.Alive(now);
                }
            }

            // Nothing from the helper for a while: ask Task Scheduler whether it still runs (it may
            // simply have nothing to publish), and start it again only if it does not - which the
            // budget may well refuse. Up to 4.1.2 this was a start every 15 s, whatever happened.
            if (_starts.ProbeDue(now))
            {
                TaskSnapshot s = PawnIoSetup.HelperTaskState();
                if (s.Found && s.State == HelperStarts.StateRunning) _starts.FoundRunning(now);
                else if (!StartHelper(now)) _starts.NotRunning(now);
            }
        }

        // What TOP NET says while it has no list to show, or null when it has one.
        private string TopNetMessage()
        {
            string detail;
            HelperTrouble t = CurrentTrouble(AwakeClock.Now(), out detail);
            if (t != HelperTrouble.None) return HelperLink.Text(t, detail);
            if (!_netReady)
                return _setupFetching || _setupProc != null || (DateTime.UtcNow - _setupLaunchedUtc).TotalMinutes < 3
                    ? Lang.T("Setting up…")
                    : Lang.T("Not set up yet: switch TOP NET off and on in Settings to set it up.");
            if (_netError != 0)
                return Lang.F("Windows did not allow the network trace (error {0}).", _netError);
            if (_netRates == null) return Lang.T("Starting…");
            return null;
        }

        // One line under the temperature tiles while the accurate CPU temperature is on and its helper
        // is in trouble; null otherwise.
        private string TempTileNote()
        {
            if (!WantTemp) return null;
            string detail;
            HelperTrouble t = CurrentTrouble(AwakeClock.Now(), out detail);
            return t == HelperTrouble.None ? null : HelperLink.Text(t, detail);
        }

        // ---------- repainting ----------

        // The sections repaint themselves when what they show changes (see InfoPanelBase.Set), so a tick
        // that brings nothing new - the same minute, the same addresses, the same date - paints nothing.
        // Whatever changes how they look without changing what they show repaints them all, here: every
        // layout (which is where settings, the theme and the language, docking, folding and a new scaling
        // all end up - see DoLayout), the overlay shown again (OnVisibleChanged), and the system changes
        // in RepaintsAll.
        private void RepaintPanels()
        {
            foreach (string key in Settings.AllSections)
            {
                Control c = PanelFor(key);
                if (c != null) c.Invalidate();
            }
        }

        // The scaling (WM_DPICHANGED), the display (WM_DISPLAYCHANGE), a system setting such as font
        // smoothing or the theme (WM_SETTINGCHANGE, WM_THEMECHANGED, WM_SYSCOLORCHANGE), fonts installed
        // or removed (WM_FONTCHANGE), the desktop's composition (WM_DWMCOMPOSITIONCHANGED), and waking up
        // (WM_POWERBROADCAST with PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC).
        internal static bool RepaintsAll(int msg, long wParam)
        {
            switch (msg)
            {
                case WM_DPICHANGED:
                case WM_DISPLAYCHANGE:
                case WM_SETTINGCHANGE:
                case 0x031A:   // WM_THEMECHANGED
                case 0x0015:   // WM_SYSCOLORCHANGE
                case 0x001D:   // WM_FONTCHANGE
                case 0x031E:   // WM_DWMCOMPOSITIONCHANGED
                    return true;
                case WM_POWERBROADCAST:
                    return wParam == 0x0007 || wParam == 0x0012;
            }
            return false;
        }

        // Shown again - from the tray, the meter or Show / Hide - with nothing missed while it was hidden.
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) RepaintPanels();
        }

        // ---------- sizing / layout ----------

        private float Scale() { return DeviceDpi / 96f; }

        private void DoLayout()
        {
            RepaintPanels();
            float s = Scale();
            int w = (int)(_settings.Width * s);
            int gap = Math.Max(1, (int)(1 * s));
            int graphH = (int)(_settings.GraphHeight * s);

            _drives.HeaderPx = (int)(18 * s);
            _drives.DriveRowPx = (int)(_settings.DriveRowHeight * s);
            int driveCount = _drives.Drives != null ? _drives.Drives.Length : 0;

            if (Docked && _dock.Horizontal) { LayoutBand(DockRect, w, gap, driveCount); return; }

            // Stacked: the sections lay themselves out by width, not by a band's height.
            _tempTiles.BandRows = 0;
            _fanTiles.BandRows = 0;
            _battery.BandRows = 0;
            _drives.RowsPerColumn = 0;
            SetFoldable(true);

            int y = 0;
            foreach (string key in _settings.Order)
            {
                if (!_settings.GetShow(key)) continue;
                Control c = PanelFor(key);
                if (c == null) continue;
                int h = HeightFor(key, w, graphH, driveCount);
                // A section can ask for no height at all (the tile panel does when it has nothing to
                // show); treat that exactly like being hidden, or it would leave an empty gap.
                if (h <= 0) { c.Visible = false; continue; }
                c.Visible = true;
                c.SetBounds(0, y, w, h);
                y += h + gap;
            }
            // Docked, the window is the whole strip: the sections stack from the top and the panel
            // background fills the rest, like a sidebar. Floating, it is as tall as its content.
            if (Docked) Bounds = DockRect;
            else ClientSize = new Size(w, y > 0 ? y - gap : 1);
        }

        // Docked at the top or bottom: the sections side by side, in the user's order, each as tall as
        // the band. Every section is a column of the overlay's width, except the tiles and drives,
        // which take as many columns as their content needs at this height; the graphs then share
        // whatever is left, so the band is filled edge to edge (see FitBand).
        private void LayoutBand(Rectangle band, int w, int gap, int driveCount)
        {
            int h = band.Height;
            SetFoldable(false);
            List<Control> cs = new List<Control>();
            List<int> widths = new List<int>();
            List<bool> flex = new List<bool>();
            foreach (string key in _settings.Order)
            {
                if (!_settings.GetShow(key)) continue;
                Control c = PanelFor(key);
                if (c == null) continue;
                int cw = w;
                bool graph = false;
                switch (key)
                {
                    case Settings.SecCpu:
                    case Settings.SecGpu:
                    case Settings.SecMem:
                    case Settings.SecDisk:
                    case Settings.SecNet: graph = true; break;
                    // Nothing to read: like a tile section without tiles, no column at all.
                    case Settings.SecPower: graph = true; if (!_powerShown) cw = 0; break;
                    case Settings.SecTemps: cw = _tempTiles.BandWidth(h); break;
                    case Settings.SecFans: cw = _fanTiles.BandWidth(h); break;
                    case Settings.SecBattery: cw = _battery.BandWidth(h); break;
                    case Settings.SecMic: cw = _micPanel.BandWidth(w); break;
                    case Settings.SecDrives: cw = _drives.BandWidth(h, driveCount, w); break;
                    case Settings.SecTopVram: if (!VramVisible(_vramShown)) cw = 0; break;
                    case Settings.SecData: if (_dataPanel.ContentHeight() <= 0) cw = 0; break;
                }
                if (cw <= 0) { c.Visible = false; continue; }   // nothing to show, like a zero height
                cs.Add(c);
                widths.Add(cw);
                flex.Add(graph);
            }

            int minGraph = Math.Max((int)(120 * Scale()), w / 2);
            int[] fit = FitBand(band.Width, gap, widths.ToArray(), flex.ToArray(), minGraph);
            int x = 0;
            for (int i = 0; i < cs.Count; i++)
            {
                if (fit[i] <= 0) { cs[i].Visible = false; continue; }   // did not fit: dropped from the right
                cs[i].Visible = true;
                cs[i].SetBounds(x, 0, fit[i], h);
                x += fit[i] + gap;
            }
            Bounds = band;
        }

        // Widths for a band: the fixed sections keep theirs and the flexible ones (the graphs) share the
        // rest equally, which fills the band exactly. If that would make a graph narrower than
        // minFlex, sections are dropped from the right - a 0 in the result - until the rest fits.
        // With no graph at all, whatever is left over stays empty at the right.
        internal static int[] FitBand(int bandW, int gap, int[] widths, bool[] flex, int minFlex)
        {
            int n = widths.Length;
            for (int count = n; count > 0; count--)
            {
                int fixedW = 0, nFlex = 0, smallestFlex = int.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    if (flex[i]) { nFlex++; smallestFlex = Math.Min(smallestFlex, widths[i]); }
                    else fixedW += widths[i];
                }
                int room = bandW - fixedW - (count - 1) * gap;   // what the graphs can have between them
                bool fits = nFlex == 0
                    ? room >= 0
                    : room / nFlex >= Math.Min(minFlex, smallestFlex);
                if (!fits) continue;

                int[] r = new int[n];
                int share = nFlex > 0 ? room / nFlex : 0;
                int lastFlex = -1;
                for (int i = 0; i < count; i++)
                {
                    if (flex[i]) { r[i] = share; lastFlex = i; }
                    else r[i] = widths[i];
                }
                if (lastFlex >= 0) r[lastFlex] += room - share * nFlex;   // the odd pixels
                return r;
            }
            return new int[n];
        }

        // w is the width the section is about to be laid out at - the very value DoLayout hands to
        // SetBounds a few lines later. The tile sections need it: their height is a row count, the row
        // count depends on how many tiles fit across, and their own Width is still 0 the first time a
        // section that had nothing to show is measured.
        private int HeightFor(string key, int w, int graphH, int driveCount)
        {
            switch (key)
            {
                case Settings.SecClock: return _clock.PreferredHeight();
                case Settings.SecCpu:
                case Settings.SecGpu:
                case Settings.SecMem:
                case Settings.SecDisk:
                case Settings.SecNet:
                    GraphPanel gp = (GraphPanel)PanelFor(key);
                    return gp.Collapsed ? gp.CollapsedHeight(w) : graphH;
                // 0 while nothing can be read (no energy meter, no card, not on battery): no empty graph.
                case Settings.SecPower:
                    if (!_powerShown) return 0;
                    return _power.Collapsed ? _power.CollapsedHeight(w) : graphH;
                case Settings.SecNetTotals: return _netTotals.PreferredHeight();
                case Settings.SecData: return _dataPanel.ContentHeight();   // 0 while there is nothing to show
                case Settings.SecTopCpu:
                case Settings.SecTopRam:
                case Settings.SecTopGpu:
                case Settings.SecTopVram:
                case Settings.SecTopDisk:
                case Settings.SecTopNet:
                    // No GPU memory counters on this computer, or no reading yet: no TOP VRAM, rather
                    // than an empty frame.
                    if (key == Settings.SecTopVram && !VramVisible(_vramShown)) return 0;
                    ListPanel lp = (ListPanel)PanelFor(key);
                    return lp.Collapsed ? lp.CollapsedHeight() : lp.PreferredHeight();
                case Settings.SecDrives: return _drives.ContentHeight(driveCount);
                case Settings.SecIp: return _ip.PreferredHeight();
                case Settings.SecFooter: return _footer.PreferredHeight();
                case Settings.SecTemps: return _tempTiles.ContentHeight(w);   // 0 when nothing is readable
                case Settings.SecFans: return _fanTiles.ContentHeight(w);
                case Settings.SecBattery: return _battery.ContentHeight(w);   // 0 with no battery at all
                case Settings.SecConn: return _connPanel.PreferredHeight();
                case Settings.SecMic: return _micPanel.ContentHeight();      // 0 while nothing listens or films
            }
            return graphH;
        }

        private Point DefaultLocation(Size sz)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int margin = (int)(12 * Scale());
            return new Point(wa.Right - sz.Width - margin, wa.Top + margin);
        }

        private static bool IsOnScreen(Rectangle r)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            Rectangle handle = new Rectangle(r.Left, r.Top, Math.Min(40, r.Width), Math.Min(40, r.Height));
            return vs.IntersectsWith(r) && vs.Contains(handle);
        }

        // Signature of the current display layout (resolution + multi-monitor arrangement).
        internal static string CurrentSig()
        {
            Rectangle v = SystemInformation.VirtualScreen;
            return v.Left + "," + v.Top + "," + v.Width + "," + v.Height;
        }

        // Restore the position remembered for the current display layout, else the legacy
        // single position (if it fits), else the default top-right.
        private void RestorePosition()
        {
            _activeSig = CurrentSig();
            int px, py;
            if (_settings.TryGetPos(_activeSig, out px, out py) &&
                IsOnScreen(new Rectangle(px, py, Width, Height)))
            {
                Location = new Point(px, py);
                return;
            }
            if (_settings.HasPosition && IsOnScreen(new Rectangle(_settings.X, _settings.Y, Width, Height)))
            {
                Location = new Point(_settings.X, _settings.Y);
                return;
            }
            Location = DefaultLocation(Size);
        }

        private void ApplyRegion()
        {
            if (!IsHandleCreated) return;
            if (Docked) { Region = null; return; }   // flush against the screen edge
            int radius = (int)(10 * Scale());
            IntPtr rgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, radius, radius);
            Region = Region.FromHrgn(rgn);
            DeleteObject(rgn);
        }

        // ---------- lifecycle ----------

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // Before ApplyVisuals hands the settings to anything that goes online.
            bool asked = false;
            if (!_settings.NetworkAsked)
            {
                using (NetworkPrompt p = new NetworkPrompt(_settings))
                {
                    p.ShowDialog();
                    p.ApplyTo(_settings);
                }
                asked = true;
            }

            RefreshDrives(false);
            _overlaySuppressed = OverlaySuppressed;   // before ApplyDock: a hidden overlay stays undocked
            ApplyVisuals();
            DoLayout();

            RestorePosition();

            ApplyRegion();
            ApplyDock();

            _sampler.Warmup();
            OnTick(null, null);
            _timer.Start();
            // _beatTimer: started by ApplyVisuals above when a job is on (see UpdateHelper).
            if (_settings.AlwaysOnTop) AssertTopmost();
            if (asked) SaveSettings();   // the answer; before the opacity trick below, which would be saved too
            StartSync();

            // Started with only the taskbar meter wanted. The form still has to be shown once - that is
            // what runs this Load - so it goes up fully transparent and is hidden as soon as it is.
            if (_overlaySuppressed)
            {
                Opacity = 0;
                _hideOnShown = true;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_hideOnShown)
            {
                _hideOnShown = false;
                Visible = false;
                Opacity = ClampOpacity(_settings.Opacity);
            }
            NetInputsUp();
        }

        // Explorer came back after a crash or restart. It has forgotten every appbar, so a reserved
        // strip has to be registered again (without this the overlay sat in a strip nothing reserved
        // any more), and the taskbar meter has a new taskbar to go into.
        private void OnTaskbarCreated()
        {
            if (_appBar.Active)
            {
                _appBar.Undock();   // tells the new shell nothing, but clears our side of it
                ApplyDock();        // still docked, so this registers again rather than undocking
            }
            _meter.TaskbarCreated();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRegion();
        }

        protected override void WndProc(ref Message m)
        {
            if (RepaintsAll(m.Msg, m.WParam.ToInt64())) RepaintPanels();
            if (m.Msg == WM_TASKBARCREATED && WM_TASKBARCREATED != 0)
            {
                OnTaskbarCreated();
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == AppBar.CallbackMessage && AppBar.CallbackMessage != 0)
            {
                int code = m.WParam.ToInt32();
                if (code == AppBar.ABN_POSCHANGED && _appBar.Active)
                {
                    _appBar.Position(Screen.FromHandle(Handle));
                    ApplyDockedBounds();
                }
                else if (code == AppBar.ABN_FULLSCREENAPP)
                {
                    // A fullscreen game or video on our monitor: step out of its way, and come back
                    // on top when it ends.
                    _fullscreenApp = m.LParam != IntPtr.Zero;
                    if (_fullscreenApp)
                        SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    else AssertTopmost();
                }
                return;
            }
            if (m.Msg == WM_DPICHANGED && Docked)
            {
                ApplyDock();   // the strip is measured in device pixels: re-claim it
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_DPICHANGED)
            {
                RECT r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                Location = new Point(r.left, r.top);
                DoLayout();
                ApplyRegion();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_ACTIVATE) _appBar.Activated();
            else if (m.Msg == WM_WINDOWPOSCHANGED) _appBar.WindowPosChanged();
            else if (m.Msg == WM_DISPLAYCHANGE)
            {
                // Resolution/layout changed — this setup has its own position and its own
                // dock, so restore both.
                if (!Docked) RestorePosition();
                ApplyRegion();
                ApplyDock();
                _meter.Tick();
            }
            else if (m.Msg == WM_POWERBROADCAST && m.WParam.ToInt64() == PBT_APMSUSPEND)
            {
                // Going to sleep, which may end in a flat battery: the day's energy so far goes to disk, and
                // the history up to this moment (the sleep itself is a gap).
                if (_ledger != null) _ledger.Save(DateTime.UtcNow);
                _history.Flush(DateTime.UtcNow, true);
            }
            else if (m.Msg == WM_SETTINGCHANGE)
            {
                // The work area moved (the taskbar resized, an appbar came or went - the meter's strip
                // included): an overlay that only snaps to its edge has to follow. A reserved one is
                // told by the shell itself (ABN_POSCHANGED).
                if (m.WParam.ToInt64() == SPI_SETWORKAREA && Docked && !_appBar.Active) ApplyDock();

                // Sent with "ImmersiveColorSet" when the light/dark app theme is switched.
                string what = null;
                try { if (m.LParam != IntPtr.Zero) what = Marshal.PtrToStringAuto(m.LParam); }
                catch { }
                if (what == null || what.IndexOf("ImmersiveColorSet", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _meter.Repaint();   // the taskbar has a light/dark setting of its own
                    OnSystemThemeMaybeChanged();
                }
                // The taskbar's own settings: its alignment, or taskbars on all displays switched on or
                // off. The next tick would notice too; this is sooner.
                if (what != null && what.IndexOf("TraySettings", StringComparison.OrdinalIgnoreCase) >= 0)
                    _meter.Tick();
            }
        }

        // Gives back everything LoadView holds on the screen, for good. _closing matters: handing the
        // strip back changes the work area, Windows tells every window so, and without it a still-
        // "docked" overlay would take that as its cue to dock again on the way out.
        private void ReleaseScreen()
        {
            _closing = true;
            _appBar.Undock();   // give the strip back, or the desktop stays shrunk
            _meter.Dispose();   // out of the taskbar, and its strip given back too
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _timer.Stop();
            _beatTimer.Stop();
            _conn.Dispose();   // the pings stop, and an outage still running goes into the log as far as it went
            SaveSettings();
            if (_ledger != null) _ledger.Save(DateTime.UtcNow);
            // What LoadView counted itself since its last save - and whether Windows is ending the session
            // with it running, so nothing goes unseen until its next start (see DataUsage.Activate).
            if (e.CloseReason == CloseReason.WindowsShutDown) _data.SessionEnding();
            else _data.Save();
            _history.Flush(DateTime.UtcNow, true);   // closing, or Windows shutting down
            _history.Close();
            ReleaseScreen();
            if (_helperEngaged) TempIpc.ClearHeartbeat(); // let the elevated helper exit (and its trace stop)
            if (_tray != null) _tray.Visible = false;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_timer != null) _timer.Dispose();
                if (_beatTimer != null) _beatTimer.Dispose();
                if (_awakeWatch != null) _awakeWatch.Dispose();
                if (_tray != null) _tray.Dispose();
                _appBar.Dispose();
                _meter.Dispose();
                UpdateCheck.Answered -= OnUpdateAnswered;
                HelperLink.TryAgainRequested -= OnTryAgainRequested;
                if (_setupProc != null) { _setupProc.Dispose(); _setupProc = null; }
                if (_sampler != null) _sampler.Dispose();
                if (_procs != null) _procs.Dispose();
                if (_history != null) _history.Close();
                _tips.Dispose();
                if (_sysinfo != null) _sysinfo.Dispose();
                if (_batteries != null) _batteries.Dispose();
                _conn.Dispose();
                _micWatch.Changed -= OnMicChanged;
                _micWatch.Dispose();
                if (_sync != null) _sync.Dispose();
                _data.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------- IP addresses and drives: what is read (see SystemInfoProvider.SetWanted) ----------

        // Up on the screen: after the first Shown (a start with only the meter wanted shows the window once,
        // fully transparent, and hides it at once - nothing is wanted for that), and not hidden since.
        private bool _netInputsUp;

        // Nothing is read that nothing shows or watches. The IP and DRIVES sections count while the overlay
        // is up; the meter's drives and the notification rules whether it is or not: drive almost full wants
        // the fixed drives, public IP changed the public IP. The country and the flag only while they show.
        // Called wherever one of these changes: settings applied (OK, Cancel, a live preview, the sync
        // folder's), the meter switched from the menu, the overlay shown or hidden (any way: the tray, the
        // meter, "Hide the overlay window" - see NetInputsUp).
        private void ApplyNetInputs()
        {
            if (_sysinfo == null || _settings == null) return;
            Settings s = _settings;
            bool up = _netInputsUp && Visible && !_hideOnShown;
            bool ip = up && s.ShowIp;
            DriveNeed drives = (up && s.ShowDrives) || (s.MeterOn && s.MeterItems.Contains(TaskbarMeter.Drives))
                ? DriveNeed.All
                : s.NotifyOn && s.NotifyDriveFull ? DriveNeed.Fixed : DriveNeed.None;
            // The refresh times first: whether the last public IP is still fresh enough is judged by them.
            _sysinfo.LanRefreshSec = s.IpLanRefreshSec;
            _sysinfo.WanRefreshSec = s.IpWanRefreshSec;
            _sysinfo.ExternalIpEnabled = s.ExternalIpEnabled;   // this PC's switch: off, no lookups at all
            _sysinfo.GeoEnabled = s.ShowWanCountry || s.ShowWanFlag;
            _sysinfo.FlagEnabled = s.ShowWanFlag;
            _sysinfo.SetWanted(ip, drives, ip || (s.NotifyOn && s.NotifyIpChange), ip);
            // Painted at once as the provider has it now: shown again after a while, an old public IP (and the
            // country and flag beside it) is not shown while the new one comes. The drives wait for the tick,
            // which lays the overlay out again if their number changed.
            if (_ip == null) return;
            _ip.Lan = _sysinfo.InternalIp();
            _ip.Wan = _sysinfo.ExternalIp();
            _ip.Country = _sysinfo.WanCountry();
            _ip.Flag = s.ShowWanFlag && _flagCache != null ? FlagImage(_sysinfo.WanCc()) : null;
            _ip.Invalidate();
        }

        // From the first Shown on, every time the overlay is shown or hidden.
        private void NetInputsUp()
        {
            if (!_netInputsUp) VisibleChanged += delegate { ApplyNetInputs(); };
            _netInputsUp = true;
            ApplyNetInputs();
        }

        // ---------- drives ----------

        private void RefreshDrives(bool allowRelayout)
        {
            DriveLine[] arr = _sysinfo.Drives();

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (DriveLine dl in arr) { sb.Append(dl.Label); sb.Append((int)dl.TotalGB); sb.Append(';'); }
            string sig = sb.ToString();

            _drives.Drives = arr;   // repainted only when a row reads differently

            if (sig != _driveSig)
            {
                _driveSig = sig;
                if (allowRelayout) DoLayout();
            }
        }

        // ---------- theme ----------

        private bool _themeIsDark = true;
        private bool _themeKnown;

        // Resolve the mode, and when the effective theme actually flips, repaint everything and move
        // any text colour the user never chose to the new theme's default (see Theme.Remap: white
        // clock hands on a white panel would otherwise be the first thing anyone reports).
        private void ApplyTheme()
        {
            Theme.Apply(_settings.Theme);
            if (_themeKnown && _themeIsDark == Theme.IsDark) return;
            _themeKnown = true;
            _themeIsDark = Theme.IsDark;

            // Also on the very first resolution, not just on a later flip: starting up in the light
            // theme with a saved white clock colour drew white on near-white, which is exactly the
            // case this exists for. Remap only ever touches a colour that still equals the other
            // theme's default, so a colour the user actually picked survives untouched.
            _settings.ClockColor = Theme.Remap(_settings.ClockColor, Theme.IsDark, Theme.DefaultClock);
            _settings.DateColor = Theme.Remap(_settings.DateColor, Theme.IsDark, Theme.DefaultDate);
            _settings.DayColor = Theme.Remap(_settings.DayColor, Theme.IsDark, Theme.DefaultDay);

            BackColor = Theme.WindowBack;
            foreach (Control c in Controls) { c.BackColor = Theme.PanelBack; c.Invalidate(); }
            Invalidate();
        }

        // Windows broadcasts this when the user switches between the light and dark app theme, which
        // is the whole point of "follow system" — without it the overlay would only notice on restart.
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_POWERBROADCAST = 0x0218;
        private const long PBT_APMSUSPEND = 0x0004;
        private const long SPI_SETWORKAREA = 0x002F;

        private void OnSystemThemeMaybeChanged()
        {
            if (_settings.Theme != ThemeMode.System) return;
            ApplyVisuals();
            DoLayout();
        }

        // ---------- temperature tiles ----------

        // Pick the sensors the user wants, in their order, and relayout only when the set changes —
        // sensors come and go (a drive is attached, the helper starts), and the section's height
        // depends on how many tiles there are.
        private readonly List<SensorReading> _tileBuf = new List<SensorReading>();
        private readonly System.Text.StringBuilder _tileSb = new System.Text.StringBuilder();
        private DateTime _lastTileUtc = DateTime.MinValue;

        private void RefreshTiles()
        {
            bool wantTemps = _settings.GetShow(Settings.SecTemps);
            bool wantFans = _settings.GetShow(Settings.SecFans);
            if (!wantTemps && !wantFans) return;

            // The sensors behind this only move every ~3 s, so there is nothing to gain from
            // rebuilding the lists on every tick — and the buffers are reused for the same reason.
            DateTime utc = DateTime.UtcNow;
            if ((utc - _lastTileUtc).TotalSeconds < 2) return;
            _lastTileUtc = utc;

            // With a sleeping laptop GPU's place-holder, so its tile stays put (with a moon) instead of
            // leaving and coming back - and moving everything under it - each time the GPU sleeps.
            SensorReading[] all = _sampler.TileSensors();
            _tileSb.Length = 0;
            if (wantTemps)
            {
                Fill(_tempTiles, all, SensorKind.Temperature, _settings.TempTiles);
                // Why the accurate CPU temperature is not coming, under the tiles. It changes the
                // section's height, so it is part of what decides a new layout.
                _tempTiles.Note = TempTileNote();
                _tileSb.Append(_tempTiles.Note).Append('|');
            }
            if (wantFans) Fill(_fanTiles, all, SensorKind.Fan, _settings.FanTiles);

            string sig = _tileSb.ToString();
            if (sig != _tileSig)
            {
                _tileSig = sig;
                DoLayout();   // the section's height depends on how many tiles there are
            }
        }

        private void Fill(TilePanel panel, SensorReading[] all, SensorKind kind, List<string> chosen)
        {
            List<SensorReading> show = _tileBuf;
            show.Clear();
            if (chosen.Count == 0)
            {
                // No explicit choice yet: show everything of this kind that reads, which is what
                // makes the section work out of the box.
                for (int i = 0; i < all.Length; i++)
                    if (all[i].Kind == kind) show.Add(all[i]);
            }
            else
            {
                foreach (string id in chosen)
                    for (int i = 0; i < all.Length; i++)
                        if (all[i].Id == id && all[i].Kind == kind) { show.Add(all[i]); break; }
            }

            for (int i = 0; i < show.Count; i++) { _tileSb.Append(show[i].Id); _tileSb.Append(';'); }
            _tileSb.Append('|');
            panel.Items = show.ToArray();
            panel.Invalidate();
        }

        // ---------- batteries ----------

        // Read only while something shows them: the section, or the meter with its battery item. (A
        // notification rule about the laptop has its one battery read alone, see RefreshBatteries.)
        private bool WantBatteries()
        {
            return _settings.GetShow(Settings.SecBattery)
                || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Battery));
        }

        // The computer's own battery alone, with no battery shown, for whichever wants it: a laptop
        // notification rule (it reads the charge from Readings()), or POWER taking a laptop's drain on
        // battery as the whole PC's draw (from Power()). One switch, so neither takes it from the other.
        private bool WantSystemBattery()
        {
            return Notifier.WantsSystemBattery(_settings) || (WantPower() && _settings.PowerBattery);
        }

        // The user's choice and order, as for the temperature tiles: an empty list means every
        // battery found.
        internal static BatteryReading[] PickBatteries(BatteryReading[] all, List<string> chosen)
        {
            if (chosen == null || chosen.Count == 0) return all;
            List<BatteryReading> show = new List<BatteryReading>();
            foreach (string id in chosen)
                for (int i = 0; i < all.Length; i++)
                    if (all[i].Id == id) { show.Add(all[i]); break; }
            return show.ToArray();
        }

        private void RefreshBatteries()
        {
            // AirPods are listened for only while their tile can be seen: the overlay up with BATTERIES
            // in it, or the meter showing batteries (Show / Hide does not go through the settings).
            _batteries.SetAirPodsSeen((Visible && _settings.GetShow(Settings.SecBattery))
                || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Battery)));
            bool shown = WantBatteries();
            if (!shown && !Notifier.WantsSystemBattery(_settings))
            {
                _shownBatteries = _allBatteries = new BatteryReading[0];
                return;
            }
            DateTime utc = DateTime.UtcNow;
            if ((utc - _lastBatteryUtc).TotalSeconds < 2) return;   // the provider moves every 3 s
            _lastBatteryUtc = utc;

            _allBatteries = _batteries.Readings();
            // Only the laptop's own battery, for a notification rule: there is nothing to show.
            if (!shown) { _shownBatteries = new BatteryReading[0]; return; }
            BatteryReading[] show = PickBatteries(_allBatteries, _settings.BatteryTiles);
            _shownBatteries = show;
            // Under the tiles: the computer's battery line, then a line per pair of earbuds read directly.
            List<string> lines = new List<string>();
            for (int i = 0; i < show.Length; i++)
                if (show[i].Id == "sys") lines.Add(BatteryProvider.Describe(_batteries.Power(), show[i].Percent));
            for (int i = 0; i < show.Length; i++)
                if (show[i].HasParts) lines.Add(BatteryPanel.DisplayName(show[i]) + ": " + BatteryProvider.PartsText(show[i]));
            lines.RemoveAll(delegate(string l) { return string.IsNullOrEmpty(l); });
            string detail = string.Join("\n", lines.ToArray());

            // What changes the section's size: which tiles, how wide their text, how many rows the
            // lines under them take (a long one breaks in two). The values themselves only need a repaint.
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < show.Length; i++)
                sb.Append(show[i].Id).Append('|').Append(show[i].Approx).Append(show[i].Percent >= 100)
                  .Append(show[i].Percent >= 10).Append(show[i].State == ChargeState.Charging).Append(';');
            _battery.Items = show;
            _battery.Detail = detail;
            sb.Append(_battery.DetailRows(_battery.Width).Count);
            _battery.Invalidate();
            string sig = sb.ToString();
            if (sig != _batterySig && _settings.GetShow(Settings.SecBattery))
            {
                _batterySig = sig;
                DoLayout();
            }
        }

        // ---------- connection ----------

        // Pinged while the section shows it, or the meter shows the ping.
        private bool WantConnection()
        {
            return _settings.GetShow(Settings.SecConn)
                || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Ping));
        }

        private void ApplyConnection()
        {
            _conn.Apply(WantConnection(), _settings.ConnTarget, _settings.ConnIntervalSec, _settings.ConnLog, _settings.ConnLink);
            _connSig = "";   // the words are translated and the size may have changed: lay out again
        }

        // Fills the section from the monitor. Its height changes only when one of its lines comes or goes
        // (no router known, the link details, the status line), so that alone lays the overlay out again.
        private void RefreshConnection()
        {
            if (!_conn.On || !_settings.GetShow(Settings.SecConn)) return;
            SetTip(_connPanel, FillConnection(_connPanel, _conn, _settings, DateTime.UtcNow));
            string sig = _connPanel.LinesKey();
            if (sig != _connSig)
            {
                _connSig = sig;
                DoLayout();
            }
            _connPanel.Invalidate();
        }

        // The section's rows and lines as the monitor has them now; returns what its tooltip says. The
        // status line says the one thing that matters most: an outage, being offline, a target that
        // cannot be reached at all (its name not found, no IPv4 route), Windows finding no internet, a
        // target that does not answer pings - or, when all is well, today's outages.
        internal static string FillConnection(ConnPanel p, ConnectionMonitor m, Settings s, DateTime utc)
        {
            ConnJudge j = m.Judge;
            NetEnv env = m.Env;
            ConnVerdict v = j.Verdict;
            bool offline = v == ConnVerdict.Offline;
            bool routerDown = j.Down && j.Kind == OutageKind.Router;

            FillConnRow(p.Router, j.Router, s, !offline && env != null && env.Router != null, Lang.T("Router"), true, routerDown);
            FillConnRow(p.Internet, j.Internet, s, !offline, Lang.T("Internet"), false, j.Down);
            double top = 10;
            for (int i = 0; i < p.Router.Count; i++) top = Math.Max(top, p.Router.Rtt[i]);
            for (int i = 0; i < p.Internet.Count; i++) top = Math.Max(top, p.Internet.Rtt[i]);
            p.GraphTopMs = NiceMs(top);
            p.Vpn = s.ConnVpn && !offline && env != null && env.Vpn;
            p.Link = s.ConnLink && !offline ? ConnText.Link(env) : null;
            Frugal frugal = offline ? Frugal.None : m.Frugal;
            p.Note = frugal == Frugal.Metered ? Lang.F("metered: every {0} s", ConnectionMonitor.FrugalSec)
                : (frugal == Frugal.Saver ? Lang.F("battery saver: every {0} s", ConnectionMonitor.FrugalSec) : null);

            p.StatusRight = null;
            p.StatusInk = Theme.Warn;
            string why = null;
            if (v == ConnVerdict.Down)
            {
                p.Status = ConnText.KindShort(j.Kind);
                p.StatusRight = ConnText.Duration((utc - j.DownSinceUtc).TotalSeconds);
                p.StatusInk = Theme.Alert;
                why = ConnText.KindLong(j.Kind);
            }
            else if (offline)
            {
                p.Status = Lang.T("Not connected to a network");
                p.StatusInk = Color.Empty;
            }
            else if (m.ResolveFailed)
            {
                p.Status = Lang.F("{0}: name not found", m.Target);
                why = Lang.F("Windows could not look up {0}. The name can be checked on the Connection page in Settings.", m.Target);
            }
            else if (m.NoIpv4Route)
            {
                p.Status = Lang.F("No IPv4 route to {0}", m.Target);
                why = Lang.T("This network reaches the internet over IPv6 only, so an IPv4 address cannot be pinged. A host name "
                    + "or an IPv6 address as the target can.");
            }
            else if (v == ConnVerdict.Limited)
            {
                p.Status = Lang.T("No internet - sign-in page?");
                why = Lang.T("Windows' own check finds no internet on this network, and has not found it here before: often a "
                    + "sign-in page (a hotel, a train) or a network that lets nothing out. Not counted as an outage.");
            }
            else if (v == ConnVerdict.NoReply)
            {
                p.Status = Lang.F("{0} does not answer pings", m.Target);
                why = Lang.F("Windows says the internet works, so pings to {0} are probably blocked on this network. "
                    + "Another target can be set on the Connection page in Settings.", m.Target);
                if (m.Quiet(PingTarget.Internet, utc))
                {
                    // The slower pace at the right of the line, short enough for any language.
                    p.StatusRight = "1/min";
                    why += " " + Lang.T("It has not answered a single ping here for 3 minutes, so it is pinged once a minute until it does.");
                }
            }
            else if (s.ConnLog)
            {
                int count;
                double secs;
                m.Outages.Today(utc, null, out count, out secs);
                p.Status = count == 0 ? Lang.T("No outages today")
                    : Lang.F("Outages today: {0} ({1})", count, ConnText.Duration(secs));
                p.StatusInk = Color.Empty;
            }
            else p.Status = null;
            return ConnTip(m, env, utc, why);
        }

        // One target's row. The router's ping is never red for being slow (routers answer pings to
        // themselves last); its "no reply" is news only while the connection is down because of it.
        // Loss turns red only once there are enough pings for a share to mean something.
        private static void FillConnRow(ConnRow row, PingSeries ps, Settings s, bool shown, string label, bool router, bool down)
        {
            row.Shown = shown;
            if (!shown) return;
            row.Label = label;
            row.Count = ps.CopyTo(row.Rtt);
            row.ValueRed = row.LossRed = row.Quiet = row.Word = false;
            if (ps.Count == 0) { row.Value = "\u2026"; row.Jitter = row.Loss = ""; row.Quiet = true; return; }
            if (!ps.Answered || ps.RunLost >= 2)
            {
                row.Value = Lang.T("no reply");
                row.Word = true;
                row.ValueRed = down;
                row.Quiet = !down;
            }
            else
            {
                row.Value = ConnText.Ms(ps.LastRtt);
                row.ValueRed = !router && ps.LastRtt > s.ConnRedMs;
            }
            double jitter = ps.JitterMs(), loss = ps.LossPct();
            row.Jitter = jitter >= 0 ? "\u00B1" + Math.Round(jitter).ToString("0", CultureInfo.InvariantCulture) : "";
            row.Loss = loss >= 0 ? Pct(loss) : "";
            row.LossRed = ps.Count >= 10 && loss > s.ConnRedLossPct;
        }

        // The graphs' top: 10, 20, 50, 100 ... ms.
        internal static double NiceMs(double ms)
        {
            double top = 10;
            while (top < ms) top *= top.ToString(CultureInfo.InvariantCulture).StartsWith("2") ? 2.5 : 2;
            return top;
        }

        // What the section measures, and why it says what it says when something is wrong.
        private static string ConnTip(ConnectionMonitor m, NetEnv env, DateTime utc, string why)
        {
            StringBuilder sb = new StringBuilder();
            string router = env != null && env.Router != null ? env.Router.ToString() : null;
            int inet = (int)Math.Round(m.Period(PingTarget.Internet, utc));
            sb.Append(router != null
                ? Lang.F("Router {0} pinged every {1} s, {2} every {3} s.", router, (int)Math.Round(m.Period(PingTarget.Router, utc)), m.Target, inet)
                : Lang.F("{0} pinged every {1} s. No router found to compare with.", m.Target, inet));
            if (router != null && m.Quiet(PingTarget.Router, utc))
                sb.Append(" ").Append(Lang.T("The router does not answer pings, so it is asked once a minute."));
            sb.Append("\n").Append(Lang.T("The latest ping, ± how much it varies (jitter), and the share of the last 60 pings that got no reply."));
            if (env != null && env.Vpn && !string.IsNullOrEmpty(env.Internet.Description))
                sb.Append("\n").Append(Lang.F("VPN: {0}", env.Internet.Description));
            if (why != null) sb.Append("\n\n").Append(why);
            return sb.ToString();
        }

        // ---------- notifications ----------

        // What the rules look at, as this tick has already read it for the sections: the wireless
        // devices as the BATTERIES section picks them, and only while it or the meter shows them; the
        // laptop's battery from all of them (so unticking its tile does not silence a rule switched on
        // for it - with nothing shown, it is the one battery read); the sensors only when Too hot has
        // something to watch; the connection only while its pings are being sent anyway (the section or
        // the meter's PING). Called by the Notifier every couple of seconds, not every tick.
        private NotifyInputs ReadNotifyInputs()
        {
            NotifyInputs n = new NotifyInputs();
            n.Devices = _shownBatteries;
            for (int i = 0; i < _allBatteries.Length; i++)
                if (_allBatteries[i].Kind == BatteryKind.System) { n.Laptop = _allBatteries[i]; break; }
            if (Notifier.WantsSensors(_settings)) n.Sensors = _sampler.Sensors();
            n.Drives = _drives.Drives ?? new DriveLine[0];
            n.WanIp = _ip.Wan ?? "";
            if (Notifier.WantsDiskHealth(_settings)) n.Disks = _health;
            n.Conn = _conn.On ? _conn.Reading() : null;
            // Only while watched for the rule itself: with the section's camera off, say, the camera is
            // still watched for its rule, and with every rule and display off, nothing is.
            MicState mic = _micWatch.State;
            if (WantMic()) n.Mic = mic.Mic;
            if (WantCam()) n.Cam = mic.Cam;
            n.Data = DataCapInputs();
            return n;
        }

        // The data limit's rule, while there is a limit and a figure for it.
        private DataCapInput DataCapInputs()
        {
            DataSnapshot d = _data.Snapshot;
            if (!d.Ready || d.Cap <= 0 || !_data.Active) return null;
            DataCapInput c = new DataCapInput();
            c.Used = d.Used;
            c.Cap = d.Cap;
            c.DaysLeft = d.DaysLeft;
            string period = d.PeriodKey;
            double gb = _settings.DataCapGb;
            c.Told = delegate(int at) { return _data.Told(period, at, gb); };
            c.MarkTold = delegate(int at) { _data.MarkTold(period, at, gb); };
            return c;
        }

        // ---------- what the background readers read ----------

        // What the temperature thread, the GPU engine counter and the process lists' sampler are needed
        // for (see SamplingFor).
        internal struct SamplingWants
        {
            public bool CpuTemp, GpuTemp, DiskTemps;   // TempProvider.Want
            public bool GpuUse;                         // MetricsSampler.WantGpuUse
            public bool Procs;                          // ProcessSampler.SetWanted
        }

        // Everything that uses each of them. Something new that shows a temperature, the GPU's use or a
        // process list has to be added here, or it will find nothing read.
        //   shown         the overlay is up. Only the process lists go by it: they are read afresh in a
        //                 pass, while the graphs and the temperature tiles build up their readings over
        //                 time and are kept while the overlay is hidden, so that they are whole when it is
        //                 shown - as they always were.
        //   inSettings    the Settings dialog is open: its temperature list and its rules want every one.
        //   history...    what the history records (HistoryRecorder.Wants, off while it is off).
        internal static SamplingWants SamplingFor(Settings s, bool shown, bool inSettings, bool historyTemps,
            bool historyGpu, bool historyProcs)
        {
            SamplingWants w = new SamplingWants();
            // The tiles show the sensors chosen in Settings (none chosen: all of them), and Too hot watches
            // the components with a temperature set, among those chosen (see Notifier.Temperatures).
            bool tiles = s.GetShow(Settings.SecTemps);
            bool hot = Notifier.WantsSensors(s);
            List<string> chosen = s.TempTiles;
            bool cpuChosen = chosen.Count == 0 || chosen.Contains("cpu");
            bool gpuChosen = chosen.Count == 0 || chosen.Contains("gpu");
            bool diskChosen = chosen.Count == 0;
            foreach (string id in chosen) if (id != null && id.StartsWith("disk:", StringComparison.Ordinal)) diskChosen = true;
            bool meter = s.MeterOn;

            w.CpuTemp = inSettings || historyTemps || (tiles && cpuChosen)
                || (meter && s.MeterItems.Contains(TaskbarMeter.CpuTemp))
                || (hot && s.TempHotCpuC > 0 && cpuChosen);
            w.GpuTemp = inSettings || historyTemps || (tiles && gpuChosen)
                || (meter && s.MeterItems.Contains(TaskbarMeter.GpuTemp))
                || (hot && s.TempHotGpuC > 0 && gpuChosen);
            w.DiskTemps = inSettings || historyTemps || (tiles && diskChosen)
                || (hot && s.TempHotDiskC > 0 && diskChosen);

            // The GPU graph, TOP GPU (its per-process figures come from the same counter), the meter's GPU,
            // the history's. The temperature thread keeps the counter for itself too (see MetricsSampler).
            w.GpuUse = s.GetShow(Settings.SecGpu) || s.GetShow(Settings.SecTopGpu)
                || (meter && s.MeterItems.Contains(TaskbarMeter.Gpu)) || historyGpu;

            // Every TOP list is the sampler's (TOP GPU and TOP NET name their processes from its map), and the
            // history's busiest apps are its TOP CPU, RAM and DISK. Nothing on the meter or in the
            // notification rules names a process from it.
            bool lists = s.GetShow(Settings.SecTopCpu) || s.GetShow(Settings.SecTopRam) || s.GetShow(Settings.SecTopDisk)
                || s.GetShow(Settings.SecTopGpu) || s.GetShow(Settings.SecTopVram) || s.GetShow(Settings.SecTopNet);
            w.Procs = (shown && lists) || historyProcs;
            return w;
        }

        private int _gpuRejoinsSeen;

        // Hands SamplingFor's answer to the readers. Called wherever it can change: the settings applied
        // (start, Settings and its live preview, Cancel, the sync folder), the overlay shown or hidden, the
        // meter switched from its menu, the Settings dialog opened and closed. Sleep changes none of it: the
        // readers carry on after a resume by themselves. Nothing here waits for them: what they read when
        // switched on comes to the screen when it is there (OnListsFresh, OnSensorsFresh).
        private void ApplySampling()
        {
            if (_closing || IsDisposed || _sampler == null || _procs == null || _settings == null || _history == null) return;
            SamplingWants w = SamplingFor(_settings, Visible, _inSettings, _history.Wants(HistoryCh.ItemTemps),
                _history.Wants(HistoryCh.ItemGpu), _history.Wants(HistoryCh.ItemProcs));
            _sampler.WantSampling(w.CpuTemp, w.GpuTemp, w.DiskTemps, w.GpuUse);
            // Back in the query after a while out of it: the GPU graph starts afresh rather than draw on
            // from where it stopped.
            if (_sampler.GpuRejoins != _gpuRejoinsSeen)
            {
                _gpuRejoinsSeen = _sampler.GpuRejoins;
                if (_gpu != null) _gpu.ClearHistory();
            }
            _procs.SetWanted(w.Procs, _timer != null ? _timer.Interval : 1000);
        }

        // On the process sampler's thread: its first passes after a start or a pause are in.
        private void OnListsFresh(object sender, EventArgs e) { OnUiQuiet(RefreshLists); }

        // On the temperature thread: what was switched on has been read.
        private void OnSensorsFresh(object sender, EventArgs e) { OnUiQuiet(SensorsRead); }

        private void OnUiQuiet(MethodInvoker m)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(m); }
            catch (InvalidOperationException) { }   // the window is going away
        }

        // The lists the sampler makes, on screen now rather than at the next refresh, which can be ten
        // seconds off: the overlay has just been shown, and its lists were paused.
        private void RefreshLists()
        {
            if (_closing || IsDisposed || !Visible || _procs == null) return;
            _topCpu.Rows = _procs.TopCpu(); _topCpu.Invalidate();
            _topRam.Rows = _procs.TopRam(); _topRam.Invalidate();
            _topDisk.Rows = _procs.TopDisk(); _topDisk.Invalidate();
            if (_settings.ShowTopVram) RefreshVram();
        }

        // The Settings dialog opened with temperatures that were not being read; they are now, and its list
        // of sensors is made again with them.
        private void SensorsRead()
        {
            if (_openSettings != null && !_openSettings.IsDisposed) _openSettings.SensorsChanged();
        }

        // ---------- drive health ----------

        // Read while something uses it: the lines under DRIVES and the disks' tiles, or one of its
        // notification rules. Every 15 minutes, on the temperature thread (see TempProvider.HealthPass).
        private bool WantDiskHealth()
        {
            return (_settings.DiskHealthLines != DiskHealthShow.Off && (_settings.ShowDrives || _settings.ShowTemps))
                || Notifier.WantsDiskHealth(_settings);
        }

        // Takes in a new reading when one has come (the memory sees each one once: it is what tells a rise
        // in the error count from old news), and words the lines again when that or a setting changed. The
        // DRIVES section is laid out again only when the number of lines changes.
        private void RefreshDiskHealth()
        {
            int gen = _sampler.DiskHealthGeneration;
            if (gen != _healthGen)
            {
                _healthGen = gen;
                _health = _sampler.DiskHealth() ?? new DiskHealthReading[0];
                if (_diskMemory != null) _diskMemory.Observe(_health, DateTime.UtcNow, Notifier.WatchesDiskErrors(_settings));
                DiskHealth.Latest = WantDiskHealth() ? _health : null;   // for the Settings page
                _healthDirty = true;
            }
            if (!_healthDirty) return;
            _healthDirty = false;

            // Only when a drive reports a problem (the default): its line, and none for the others, whose
            // figures stay in their tiles' hover texts. A red tile label only for a fault, not for wear.
            DateTime utc = DateTime.UtcNow;
            DiskHealthShow mode = _settings.DiskHealthLines;
            List<DiskHealthLine> lines = new List<DiskHealthLine>();
            Dictionary<string, string> tips = null;
            HashSet<string> flagged = null;
            if (mode != DiskHealthShow.Off)
            {
                tips = new Dictionary<string, string>(StringComparer.Ordinal);
                flagged = new HashSet<string>(StringComparer.Ordinal);
                foreach (DiskHealthReading r in _health)
                {
                    DiskHealthLine line = DiskHealth.Line(r, _diskMemory != null ? _diskMemory.Added(r.Id, utc) : 0);
                    if (mode == DiskHealthShow.Always || line.Level != DiskHealthLevel.Fine) lines.Add(line);
                    tips[r.Id] = line.Tip;
                    if (line.Level == DiskHealthLevel.Fault) flagged.Add(r.Id);
                }
            }
            _drives.Health = lines.ToArray();
            _tempTiles.Tips = tips;
            _tempTiles.Flagged = flagged;
            _tempTiles.Invalidate();
            if (lines.Count != _healthLines)
            {
                _healthLines = lines.Count;
                DoLayout();
            }
        }

        // ---------- tick ----------

        private void OnTick(object sender, EventArgs e)
        {
            // The helper (opt-in): keep it alive, and feed what it publishes to the sampler and to
            // TOP NET. Throttled below the tick rate, and its starts rationed (see HelperTick).
            if (_helperEngaged) HelperTick();

            MetricsSnapshot s = _sampler.Sample();
            _lastSnapshot = s;
            DateTime now = DateTime.Now;

            RefreshTiles();
            RefreshBatteries();
            RefreshConnection();
            RefreshMic();

            // The sections below repaint themselves when what they show changes (see InfoPanelBase.Set).
            _clock.TimeText = now.ToString(_settings.ShowSeconds ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture);

            _cpu.Available = s.CpuValid;
            _cpu.ValueForms = s.CpuValid ? CpuValue(s) : null;
            _cpu.ValueText = s.CpuValid ? _cpu.ValueForms[0] : "n/a";
            UpdateThrottle(s);
            _cpu.Badge = _settings.CpuLimitBadge ? CpuThrottleTracker.Badge(_throttle.State) : null;
            _cpu.BadgeMuted = _throttle.State.Expected;
            if (s.CpuValid) _cpu.Add(s.CpuPercent); else _cpu.Invalidate();

            _gpu.Available = s.GpuValid;
            _gpu.ValueText = s.GpuValid ? Pct(s.GpuPercent) : "n/a";
            if (s.GpuValid) _gpu.Add(s.GpuPercent); else _gpu.Invalidate();

            _ram.Available = s.RamValid;
            if (s.RamValid)
            {
                _ram.ValueText = string.Format(CultureInfo.InvariantCulture, "{0:0.0}/{1:0.0} GB ({2:0}%)",
                    s.RamUsedBytes / GiB, s.RamTotalBytes / GiB, s.RamPercent);
                _ram.Add(s.RamPercent);
            }
            else { _ram.ValueText = "n/a"; _ram.Invalidate(); }

            _disk.Available = s.DiskValid;
            if (s.DiskValid)
            {
                _disk.ValueText = string.Format(CultureInfo.InvariantCulture, "{0:0}%  R {1} / W {2} MB/s",
                    s.DiskPercent, MBnum(s.DiskReadBps), MBnum(s.DiskWriteBps));
                _disk.Add(s.DiskPercent);
            }
            else { _disk.ValueText = "n/a"; _disk.Invalidate(); }

            _net.Available = s.NetValid;
            if (s.NetValid)
            {
                double down = ToUnit(s.NetDownBps);
                double up = ToUnit(s.NetUpBps);
                _net.ValueText = "↓ " + RateText(s.NetDownBps) + "  ↑ " + RateText(s.NetUpBps);
                _net.Add(down, up);
            }
            else { _net.ValueText = "n/a"; _net.Invalidate(); }

            UpdatePower(s);

            // session totals (data volume, always in bytes-based units)
            double interval = _timer.Interval / 1000.0;
            _totalDownBytes += s.NetDownBps * interval;
            _totalUpBytes += s.NetUpBps * interval;
            _netTotals.DownText = "↓ " + Volume(_totalDownBytes);
            _netTotals.UpText = "↑ " + Volume(_totalUpBytes);
            RefreshData();

            _topCpu.Rows = _procs.TopCpu();
            _topRam.Rows = _procs.TopRam();
            _topDisk.Rows = _procs.TopDisk();
            if (_settings.ShowTopNet)
            {
                string msg = TopNetMessage();
                _topNet.Rows = msg == null ? _procs.TopNet(_netRates) : new ProcEntry[0];
                // A quiet moment is a real answer, not a missing one, and says so.
                _topNet.Message = msg ?? (_topNet.Rows.Length == 0 ? Lang.T("No network traffic") : null);
            }
            if (_settings.ShowTopGpu)
                _topGpu.Rows = _procs.TopByPid(_sampler.GpuByProcess(), 100.0);
            if (_settings.ShowTopVram) RefreshVram();
            if (_settings.ShowRamVerdict) RefreshRamVerdict(s);

            _ip.Lan = _sysinfo.InternalIp();
            _ip.Wan = _sysinfo.ExternalIp();
            _ip.Country = _sysinfo.WanCountry();
            _ip.Flag = _settings.ShowWanFlag ? FlagImage(_sysinfo.WanCc()) : null;

            RefreshDrives(true);
            RefreshDiskHealth();

            // After everything it watches has been read for this tick.
            DateTime nowUtc = DateTime.UtcNow;
            FeedThrottle(s, nowUtc);
            _notifier.Tick(_settings, nowUtc, _readNotify);
            FeedHistory(s, nowUtc);

            _footer.DateText = now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            _footer.DayText = Capitalize(now.ToString("dddd", Lang.DayCulture(_settings.DayLanguage)));

            UpdateMeter(s);
            _meter.TickAfterShow();
            AssertTopmost();

            // A little after start (not in the first seconds of a Windows logon), then twice a day.
            if (_settings.CheckUpdates && (DateTime.UtcNow - _startedUtc).TotalSeconds >= 20)
                UpdateCheck.CheckIfOlderThan(TimeSpan.FromHours(12));
        }

        // ---------- the microphone and the camera ----------

        // Shown: the section, or the meter's reading. The camera only where it is wanted too; each
        // notification rule watches its own device whatever is shown.
        private bool MicShownAnywhere()
        {
            return _settings.GetShow(Settings.SecMic)
                || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Mic));
        }

        private bool WantMic() { return MicShownAnywhere() || (_settings.NotifyOn && _settings.NotifyMic); }

        private bool WantCam()
        {
            return (MicShownAnywhere() && _settings.MicCamera) || (_settings.NotifyOn && _settings.NotifyCam);
        }

        // On the watch's thread.
        private void OnMicChanged(object sender, EventArgs e)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new MethodInvoker(RefreshMic)); }
            catch (InvalidOperationException) { }   // the window is going away
        }

        // The section and the meter from the watch's latest answer - only when what they would show has
        // changed, and laid out again only when the section's size has.
        private void RefreshMic()
        {
            if (_micPanel == null) return;
            MicState st = _micWatch.State;
            if (st == _micShown && _micSig != null) return;   // nothing new (a settings change clears _micSig)
            bool section = _settings.GetShow(Settings.SecMic);
            MicLine[] lines = section ? MicPanel.Build(st, _settings.MicCamera, _settings.MicAlways) : new MicLine[0];
            // A click mutes only where there is a microphone to mute.
            bool click = _settings.MicClickMute && st.HasMic;
            string sig = MicSig(lines) + (click ? "|click" : "");
            if (sig == _micSig && st == _micShown) return;
            bool resize = lines.Length != _micPanel.Lines.Length || (Docked && _dock.Horizontal && sig != _micSig);
            _micShown = st;
            _micSig = sig;
            _micPanel.Lines = lines;
            _micPanel.Clickable = click;
            _micPanel.Invalidate();
            SetTip(_micPanel, lines.Length > 0 ? MicTip(st, _settings.MicCamera, click) : null);
            if (resize) DoLayout();
            if (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Mic)) UpdateMeter(_lastSnapshot);
        }

        private static string MicSig(MicLine[] lines)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (MicLine l in lines)
                sb.Append(l.Mic).Append(l.Cam).Append(l.Live).Append('|').Append(l.Word).Append('|').Append(l.Names).Append(';');
            return sb.ToString();
        }

        // The whole story, for the section's tooltip and the meter's: who listens and on which microphone,
        // whether it is muted, who films.
        internal static string MicTip(MicState st, bool cam, bool click)
        {
            List<string> lines = new List<string>();
            if (st.MicInUse) lines.Add(Lang.F("Microphone in use by {0}", MicState.Names(st.Mic)));
            if (st.Mute == MicMute.Muted) lines.Add(Lang.T("The microphone is muted in Windows."));
            else if (st.Mute == MicMute.NotMuted) lines.Add(Lang.T("The microphone is not muted."));
            if (!string.IsNullOrEmpty(st.MicName) && (st.MicInUse || st.Mute != MicMute.Unknown))
                lines.Add(Lang.F("Microphone: {0}", st.MicName));
            if (cam && st.CamInUse) lines.Add(Lang.F("Camera in use by {0}", MicState.Names(st.Cam)));
            if (click && st.HasMic) lines.Add(Lang.T("Click to mute or unmute it."));
            return lines.Count > 0 ? string.Join("\n", lines.ToArray()) : null;
        }

        // The meter's reading: MIC while something listens (or, with the mute always shown, whenever there
        // is a microphone) - "live" in red when it can be heard - and CAM while something films. Who, in
        // the tooltip.
        private void MicCells()
        {
            MicState st = _micWatch.State;
            bool mic = st.MicInUse || (_settings.MicAlways && st.HasMic), cam = _settings.MicCamera && st.CamInUse;
            if (!mic && !cam) return;
            string tip = MicTip(st, _settings.MicCamera, false);
            string live = Lang.T("live"), muted = Lang.T("muted"), open = Lang.T("not muted");
            string widest = Longest(live, muted, open);
            if (mic)
            {
                string v = st.Mute == MicMute.Muted ? muted : (st.MicInUse ? live : open);
                Cell(MicPanel.MicBadge, v, widest, st.Live, Color.Empty, MeterShape.Text, 0, default(Color), null, tip);
            }
            if (cam)
                Cell(MicPanel.CamBadge, live, widest, true, Color.Empty, MeterShape.Text, 0, default(Color), null, tip);
        }

        private static string Longest(params string[] words)
        {
            string w = "";
            foreach (string s in words) if (s.Length > w.Length) w = s;
            return w;
        }

        // ---------- data used this period ----------

        // Repainted when a figure it shows has moved, laid out again when its lines have come or gone.
        private void RefreshData()
        {
            bool wanted = DataUsage.Wanted(_settings);
            bool changed = _data.Tick(DateTime.UtcNow, DateTime.Now, wanted);
            if (!wanted)
            {
                // Switched off: the section forgets what it showed, so switching it on again starts afresh.
                if (_dataPanel.Data.Ready || _dataPanel.Data.Message != null)
                {
                    _dataPanel.Data = _data.Snapshot;
                    SetTip(_dataPanel, null);
                    _dataLayout = "";
                }
                return;
            }
            if (!changed) return;
            DataSnapshot d = _data.Snapshot;
            _dataPanel.Data = d;
            SetTip(_dataPanel, DataPanel.Tip(d));
            string layout = _dataPanel.LayoutKey();
            if (layout != _dataLayout)
            {
                _dataLayout = layout;
                if (_settings.GetShow(Settings.SecData)) DoLayout();
            }
            _dataPanel.Invalidate();
        }

        // ---------- who really uses the memory ----------

        private void ApplyMemoryOptions()
        {
            // The sampler groups from its next pass: within a refresh interval (two seconds at a faster refresh).
            _procs.ByApp = _settings.GroupByApp;
            _procs.WindowsAsOne = _settings.WindowsAsOne;
            _procs.WantVram = _settings.ShowTopVram;
            // How many processes a line adds up: worth showing once lines can add up different exes.
            _topRam.ShowCounts = _topVram.ShowCounts = _settings.GroupByApp || _settings.WindowsAsOne;
            if (!_settings.ShowRamVerdict)
            {
                // Off is off: no word, no tooltips, and no hour of readings kept for later.
                _ramVerdict.Clear();
                _ramFedUtc = DateTime.MinValue;
                _topRam.Note = null;
                _topRam.NoteWarn = false;
                SetTip(_ram, null);
                SetTip(_topRam, null);
            }
            _ramWordedUtc = DateTime.MinValue;   // worded again on the next tick, in the language now set
            if (!_settings.ShowTopVram)
            {
                _vramShown = VramKind.Unknown;
                _topVram.Note = null;
                _topVram.Message = null;
                SetTip(_topVram, null);
            }
        }

        // TOP VRAM: the sampler's list, and whether there is anything to show - only once the first
        // reading is in and found the counters (a section that appeared empty, then filled, or stayed
        // empty on a computer without them, is what this avoids).
        private static bool VramVisible(VramKind k)
        {
            return k == VramKind.Dedicated || k == VramKind.Shared || k == VramKind.Mixed;
        }

        private void RefreshVram()
        {
            VramKind kind = _procs.Vram;
            _topVram.Rows = _procs.TopVram();
            // Say what the figures are: shared main memory, or both kinds on a computer with two GPUs.
            _topVram.Note = kind == VramKind.Shared ? Lang.T("shared")
                : kind == VramKind.Mixed ? Lang.T("dedicated + shared") : null;
            // An idle graphics card can hold nothing at all for a while: said, like TOP NET's quiet.
            _topVram.Message = VramVisible(kind) && _topVram.Rows.Length == 0 ? Lang.T("No graphics memory in use") : null;
            string tip = null;
            if (kind == VramKind.Shared)
                tip = Lang.T("Graphics memory by app. This computer's graphics have no memory of their own and use part of the main memory, so this is that shared memory.");
            else if (kind == VramKind.Dedicated)
                tip = Lang.T("Graphics memory by app: the memory set aside for the graphics (dedicated).");
            else if (kind == VramKind.Mixed)
                tip = Lang.T("Graphics memory by app: on graphics with memory set aside for them, that memory (dedicated); on the others, the part of the main memory they use (shared).");
            SetTip(_topVram, tip);
            if (kind != _vramShown)
            {
                bool relayout = VramVisible(kind) != VramVisible(_vramShown);
                _vramShown = kind;
                if (relayout) DoLayout();
            }
        }

        // Feeds every tick's memory readings to the verdict and words it every few seconds: it moves
        // by the minute, so redoing the sentence every second would only make garbage.
        private void RefreshRamVerdict(MetricsSnapshot s)
        {
            DateTime utc = DateTime.UtcNow;
            double interval = _timer.Interval / 1000.0;
            double secs = _ramFedUtc == DateTime.MinValue ? interval : (utc - _ramFedUtc).TotalSeconds;
            _ramFedUtc = utc;
            // After a sleep the gap stands for nothing: a reading counts for two intervals at most.
            secs = Math.Max(0, Math.Min(secs, Math.Max(2.0, 2 * interval)));
            if (s.RamValid && s.RamTotalBytes > 0)
                _ramVerdict.Add(utc, secs, s.PagesInValid ? s.PagesInPerSec : 0,
                    s.RamTotalBytes - s.RamUsedBytes, s.RamTotalBytes,
                    s.CommitLimitBytes > 0 ? s.CommitUsedBytes / s.CommitLimitBytes : -1);

            if ((utc - _ramWordedUtc).TotalSeconds < 5) return;
            _ramWordedUtc = utc;
            RamState st = _ramVerdict.State(utc);
            _topRam.Note = RamVerdict.Word(st);
            _topRam.NoteWarn = st.Level == RamLevel.Tight;
            string why = RamVerdict.Sentence(st);
            SetTip(_ram, why);
            SetTip(_topRam, why);
        }

        // Only on a change - and not while the mouse is over the control, where setting the text again
        // would restart the tooltip being read (the verdict's minute count moves every minute). It
        // catches up on the next wording after the mouse has gone. Taking one away always happens.
        private void SetTip(Control c, string text)
        {
            string was;
            _tipText.TryGetValue(c, out was);
            if (was == text) return;
            if (text != null && was != null && Hovered(c)) return;
            if (text == null) _tipText.Remove(c); else _tipText[c] = text;
            _tips.SetToolTip(c, text);
        }

        private static bool Hovered(Control c)
        {
            if (!c.IsHandleCreated || !c.Visible) return false;
            return c.ClientRectangle.Contains(c.PointToClient(Cursor.Position));
        }

        // ---------- CPU clock, limits and power ----------

        // "23% · 2.47 GHz": the real clock beside the usage while it is wanted and readable; just the usage
        // when the panel is too narrow for both.
        private string[] CpuValue(MetricsSnapshot s)
        {
            string v = Pct(s.CpuPercent);
            if (_settings.CpuClock && s.ClockValid) return new string[] { v + " · " + CpuClock.Text(s.ClockMhz), v };
            return new string[] { v };
        }

        // Read for the CPU header, or for the meter's clock reading.
        private bool WantClock()
        {
            return (_settings.ShowCpu && _settings.CpuClock)
                || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.CpuClock));
        }

        // Read while the badge can show, or for the CPU throttled notification (see
        // Notifier.WantsThrottleReading). Anything else that watches the CPU's limit has to be added here.
        private bool WantLimit()
        {
            return (_settings.ShowCpu && _settings.CpuLimitBadge) || Notifier.WantsThrottleReading(_settings);
        }

        // CPU throttled gets the badge's own state, so the two never disagree - minus a limit that is the
        // user's own doing (energy saver, the battery), which the badge shows in grey and a notification
        // leaves alone. Only on a machine that has any of the counters behind it: with none, the rule has
        // no row in Settings (see Notifier.CpuThrottle) rather than a switch that does nothing.
        private void FeedThrottle(MetricsSnapshot s, DateTime nowUtc)
        {
            if (!WantLimit() || !s.CpuValid || !(s.LimitValid || s.PerfValid || s.PassivePct < 100)) return;
            CpuThrottle t = _throttle.State;
            bool limited = t.Limited && !t.Expected;
            _notifier.CpuThrottle(limited, limited ? CpuThrottleTracker.NoticeDetail(t) : null, nowUtc);
        }

        // Read while the section or the meter's reading shows it.
        private bool WantPower()
        {
            return _settings.ShowPower || (_settings.MeterOn && _settings.MeterItems.Contains(TaskbarMeter.Power));
        }

        private void UpdateThrottle(MetricsSnapshot s)
        {
            CpuLimitInput x = new CpuLimitInput();
            x.Enabled = WantLimit() && s.CpuValid;
            if (x.Enabled)
            {
                x.LimitValid = s.LimitValid; x.LimitPct = s.LimitPct; x.LimitFlags = s.LimitFlags;
                x.PassivePct = s.PassivePct;
                x.CpuValid = s.CpuValid; x.CpuPct = s.CpuPercent;
                x.PerfValid = s.PerfValid; x.PerfPct = s.PerfPct;
                PowerSource.Read(out x.OnBattery, out x.Saver);
                // Asked only when it could matter: the "under base clock" rule needs a full CPU on mains.
                if (!x.OnBattery && !x.Saver && s.CpuPercent >= CpuThrottleTracker.StayBusyPct)
                    x.BestEfficiency = PowerSource.BestEfficiencyOnMains();
            }
            _throttle.Update(DateTime.UtcNow, x);
        }

        private void UpdatePower(MetricsSnapshot s)
        {
            bool want = WantPower();
            SystemPower battery = _batteries.Power();
            PowerFigures f = want ? PowerMath.Combine(s, battery, _settings) : new PowerFigures();
            // A figure that drops out for a moment (a battery that reports no rate for one read, say, on a
            // laptop where that is the only figure) keeps the last one for a few seconds - the rule the
            // temperature tiles follow too.
            DateTime now = DateTime.UtcNow;
            double since = (now - _powerSeenUtc).TotalSeconds;
            if (f.Valid) _powerSeenUtc = now;
            else if (want && _powerNow.Valid && since >= 0 && since < PowerHoldSec) f = _powerNow;
            _powerNow = f;

            bool valid = _powerNow.Valid;
            if (!want) _powerEverShown = false;
            else if (valid) _powerEverShown = true;
            bool shown = valid || _powerEverShown;

            // Unplugged or plugged in, the total becomes another thing (the battery's measured drain, or
            // the chips): a graph that ran on from one into the other would draw a cliff that is not there.
            if (valid && _powerNow.Kind != _powerKind && _powerKind != PowerTotal.None) _power.ClearHistory();
            if (valid) _powerKind = _powerNow.Kind;

            _power.Available = valid;
            if (valid)
            {
                _power.ValueForms = new string[] { PowerText.Header(_powerNow), PowerText.Short(_powerNow) };
                _power.ValueText = _power.ValueForms[0];
                _power.Add(_powerNow.TotalW);
            }
            else
            {
                // Kept on screen with nothing to read: on a laptop plugged in, say why.
                _power.ValueForms = null;
                _power.ValueText = battery.Present && battery.Online && _settings.PowerBattery
                    ? Lang.T("plugged in") : "";
            }

            // The running cost: counted while it is switched on with a price and there is a figure, of the
            // kind the line says (see PowerText.CostIsWholePc and PowerLedger).
            string[] cost = null;
            if (valid && PowerText.CostShown(_settings))
            {
                if (_ledger == null) _ledger = new PowerLedger(PowerLedger.DefaultPath());
                DateTime utc = DateTime.UtcNow;
                _ledger.Add(_powerNow.ChipsValid ? _powerNow.ChipsW : 0, _powerNow.PcValid ? _powerNow.PcW : 0,
                    utc, DateTime.Now, Math.Max(15.0, _timer.Interval / 1000.0 * 5.0));
                _ledger.SaveIfDue(utc);
                PowerLedger.Count c = PowerText.CostIsWholePc(_settings) ? _ledger.Pc : _ledger.Chips;
                cost = PowerText.CostForms(_powerNow, c.TodayWh, c.MonthWh, _ledger.Day, _settings,
                    CultureInfo.CurrentCulture, Lang.DayCulture(DayLanguage.App));
            }
            else if (_ledger != null) _ledger.Pause();
            _power.SubText = cost;
            _power.Invalidate();

            if (shown != _powerShown)
            {
                _powerShown = shown;
                if (_settings.ShowPower) DoLayout();
            }
        }

        // ---------- history ----------

        // While the Settings dialog is open, the days kept stay as they were: fewer days make the file
        // smaller at the next batch, which deletes what is older - and Cancel could not bring that back. They
        // are applied once the dialog has closed with OK (OpenSettings calls this again then).
        private void ApplyHistory()
        {
            if (_history == null) return;
            int days = _inSettings ? _history.Days : _settings.HistoryDays;
            _history.Configure(_settings.HistoryOn, days, _settings.HistoryItems, DateTime.UtcNow);
            if (!_history.Wants(HistoryCh.ItemTemps)) _historyCpuC = _historyGpuC = _historyDiskC = double.NaN;
            _historyTempsUtc = DateTime.MinValue;
            // A hand over the graphs while a click opens their history.
            Cursor hand = _settings.HistoryOn && _settings.HistoryClick ? Cursors.Hand : Cursors.Default;
            foreach (string k in Settings.GraphSections)
            {
                Control c = PanelFor(k);
                if (c != null) c.Cursor = hand;
            }
            if (_historyForm != null && !_historyForm.IsDisposed) _historyForm.ApplySettings(_settings);
        }

        // History... in the menus: while recording, and while there is a history to look at.
        private bool HistoryOffered()
        {
            return _settings.HistoryOn || _history.FileSize() > 0;
        }

        // What this tick has read, for the history. POWER only while the section or the meter reads it,
        // and as the graph shows it; the busiest apps from the lists' sampler, the temperatures and the
        // GPU's use from readers that it keeps going while nothing else shows them (see SamplingFor). An
        // open history window follows.
        private void FeedHistory(MetricsSnapshot s, DateTime utc)
        {
            if (_history == null) return;
            if (_settings.HistoryOn)
            {
                double[] v = _historyValues;
                v[HistoryCh.Cpu] = s.CpuValid ? s.CpuPercent : double.NaN;
                v[HistoryCh.Gpu] = s.GpuValid ? s.GpuPercent : double.NaN;
                v[HistoryCh.Mem] = s.RamValid ? s.RamPercent : double.NaN;
                v[HistoryCh.DiskPct] = s.DiskValid ? s.DiskPercent : double.NaN;
                v[HistoryCh.DiskRead] = s.DiskValid ? s.DiskReadBps : double.NaN;
                v[HistoryCh.DiskWrite] = s.DiskValid ? s.DiskWriteBps : double.NaN;
                v[HistoryCh.NetDown] = s.NetValid ? s.NetDownBps : double.NaN;
                v[HistoryCh.NetUp] = s.NetValid ? s.NetUpBps : double.NaN;
                v[HistoryCh.Power] = _powerNow.Valid ? _powerNow.TotalW : double.NaN;
                if (_history.Wants(HistoryCh.ItemTemps)) HistoryTemps(utc);
                v[HistoryCh.CpuTemp] = _historyCpuC;
                v[HistoryCh.GpuTemp] = _historyGpuC;
                v[HistoryCh.DiskTemp] = _historyDiskC;
                bool procs = _history.Wants(HistoryCh.ItemProcs);
                _history.Add(utc, _timer.Interval / 1000.0, v, procs ? _procs.TopCpu() : null,
                    procs ? _procs.TopRam() : null, procs ? _procs.TopDisk() : null, HistoryCh.PowerKindOf(_powerNow.Kind));
                _history.FlushIfDue(utc);
            }
            if (_historyForm != null && !_historyForm.IsDisposed) _historyForm.LiveTick(utc);
        }

        // The CPU, the hottest GPU and the hottest disk, from the readings the tiles use - every five
        // seconds, as they change only every three. A sleeping GPU has no reading, and no history then.
        private void HistoryTemps(DateTime utc)
        {
            double since = (utc - _historyTempsUtc).TotalSeconds;
            if (since >= 0 && since < 5) return;
            _historyTempsUtc = utc;
            _historyCpuC = _historyGpuC = _historyDiskC = double.NaN;
            foreach (SensorReading r in _sampler.Sensors())
            {
                if (r.Kind != SensorKind.Temperature || r.IsAsleep) continue;
                switch (r.Class)
                {
                    case SensorClass.Cpu: _historyCpuC = Hotter(_historyCpuC, r.Value); break;
                    case SensorClass.Gpu: _historyGpuC = Hotter(_historyGpuC, r.Value); break;
                    case SensorClass.Disk: _historyDiskC = Hotter(_historyDiskC, r.Value); break;
                }
            }
        }

        private static double Hotter(double was, double c) { return double.IsNaN(was) || c > was ? c : was; }

        // A click on a graph: its history, if history is on and a click is what opens it.
        private void GraphClicked(Control c)
        {
            if (!_settings.HistoryOn || !_settings.HistoryClick) return;
            string key = GraphKey(c);
            if (key != null) OpenHistory(key);
        }

        // The section key of a graph panel; null for anything else.
        private string GraphKey(Control c)
        {
            if (c == null) return null;
            foreach (string k in Settings.GraphSections) if (PanelFor(k) == c) return k;
            return null;
        }

        // The history window for a reading (null: the one shown last), or the open one brought forward.
        private void OpenHistory(string key)
        {
            if (IsDisposed || _closing) return;
            if (key != null) _historyKey = key;
            if (_historyForm != null && !_historyForm.IsDisposed)
            {
                if (key != null) _historyForm.ShowView(key);
                _historyForm.Activate();
                return;
            }
            HistoryForm f = new HistoryForm(_history, _settings, null);
            f.FormClosed += delegate { if (_historyForm == f) _historyForm = null; };
            f.PlaceNear(Bounds, Visible);
            f.Start(_historyKey, 1);
            _historyForm = f;
            f.Show(this);
        }

        // ---------- taskbar meter ----------

        private void UpdateMeter(MetricsSnapshot s)
        {
            if (!_settings.MeterOn) return;
            DateTime utc = DateTime.UtcNow;
            if ((utc - _meterSensorsUtc).TotalSeconds >= 2)   // sensors only move every ~2-3 s
            {
                _meterSensorsUtc = utc;
                _meterSensors = _sampler.TileSensors();   // with a sleeping GPU's place-holder: see TempCell
            }
            _meterCells.Clear();
            foreach (string item in _settings.MeterItems) AddMeterCell(item, s);
            _meter.Show(_meterCells);
        }

        // A reading that is not available right now (no GPU counter, no CPU temperature without the
        // driver) is left out rather than shown as a dash, which in two rows would only be noise.
        // The one exception is a laptop's GPU while it sleeps (see TempCell).
        private void AddMeterCell(string item, MetricsSnapshot s)
        {
            switch (item)
            {
                // In the graphic style the percentages are pies in their graph's colour.
                case TaskbarMeter.Cpu:
                    if (s.CpuValid) PieCell("CPU", s.CpuPercent, _settings.CpuAlert, _settings.CpuColor);
                    break;
                case TaskbarMeter.Mem:
                    if (s.RamValid) PieCell("RAM", s.RamPercent, _settings.MemAlert, _settings.MemColor);
                    break;
                case TaskbarMeter.Gpu:
                    if (s.GpuValid) PieCell("GPU", s.GpuPercent, _settings.GpuAlert, _settings.GpuColor);
                    break;
                case TaskbarMeter.Disk:
                    if (s.DiskValid) PieCell(Lang.T("DISK"), s.DiskPercent, _settings.DiskAlert, _settings.DiskColor);
                    break;
                case TaskbarMeter.CpuTemp: TempCell("CPU", SensorClass.Cpu); break;
                case TaskbarMeter.GpuTemp: TempCell("GPU", SensorClass.Gpu); break;
                case TaskbarMeter.Down:
                    if (s.NetValid) NetCell("↓", s.NetDownBps, _settings.NetDownColor);
                    break;
                case TaskbarMeter.Up:
                    if (s.NetValid) NetCell("↑", s.NetUpBps, _settings.NetUpColor);
                    break;
                // Disk speeds in MB/s whatever the network unit, as the DISK graph shows them.
                case TaskbarMeter.DiskRead:
                    if (s.DiskValid) Cell("R", Units.Rate(s.DiskReadBps, false), "999.9 MB/s", false, Color.Empty, MeterShape.Rate);
                    break;
                case TaskbarMeter.DiskWrite:
                    if (s.DiskValid) Cell("W", Units.Rate(s.DiskWriteBps, false), "999.9 MB/s", false, Color.Empty, MeterShape.Rate);
                    break;
                // Every battery the BATTERIES section shows, as a pie in green, red when low; the label
                // turns the bolt's yellow while it charges.
                case TaskbarMeter.Battery:
                    Dictionary<string, int> seen = new Dictionary<string, int>();
                    foreach (BatteryReading b in _shownBatteries)
                    {
                        string label = BatteryLabel(b.Kind);
                        int count;
                        seen.TryGetValue(label, out count);
                        seen[label] = ++count;
                        if (count > 1) label += count.ToString(CultureInfo.InvariantCulture);
                        Cell(label, BatteryPanel.ValueText(b), "~100%", b.IsLow(_settings.BatteryLowPct),
                            b.State == ChargeState.Charging ? BatteryPanel.Bolt : Color.Empty,
                            MeterShape.Pie, b.Percent / 100.0, BatteryPanel.Charge);
                    }
                    break;
                // Text in both styles: a clock and a wattage have no 100 % to make a pie of.
                case TaskbarMeter.CpuClock:
                    if (s.ClockValid) Cell(Lang.T("CLK"), CpuClock.Text(s.ClockMhz), "9.99 GHz", false, Color.Empty);
                    break;
                case TaskbarMeter.Power:
                    if (_powerNow.Valid)
                        Cell(Lang.T("PWR"), PowerText.Watts(_powerNow.TotalW), "999 W",
                            Over(_powerNow.TotalW, _settings.PowerAlert), Color.Empty);
                    break;
                // The internet's latest ping, red over the line.
                case TaskbarMeter.Ping: PingCell(); break;
                // The data used this period, as the DATA section has it: against the limit as a pie in the
                // NET graph's colour, amber from 80 % and red at the limit; without one, the amount.
                case TaskbarMeter.Data:
                    DataSnapshot ds = _data.Snapshot;
                    if (!ds.Ready) break;
                    string dv = ds.Cap > 0 ? DataText.OfCap(ds.Used, ds.Cap, true) : DataText.Amount(ds.Used);
                    DataLevel dl = ds.Level;
                    if (ds.Cap > 0)
                        Cell(Lang.T("DATA"), dv, Zeros(dv), dl == DataLevel.Over, Color.Empty, MeterShape.Pie,
                            Math.Min(1.0, ds.Fraction), dl == DataLevel.Warn ? MeterAmber : _settings.NetDownColor);
                    else Cell(Lang.T("DATA"), dv, Zeros(dv), false, Color.Empty);
                    break;
                // Every drive of the DRIVES section, red from 90 % as there.
                case TaskbarMeter.Drives:
                    DriveLine[] drives = _drives.Drives ?? new DriveLine[0];
                    for (int i = 0; i < drives.Length; i++)
                        Cell(drives[i].Label, Pct(drives[i].Pct), "100%", drives[i].Pct >= 90, Color.Empty,
                            MeterShape.Pie, drives[i].Pct / 100.0, _drives.Accent);
                    break;
                case TaskbarMeter.Mic: MicCells(); break;
            }
        }

        // The internet's latest ping; a dash in its place until there is one, red while it does not answer.
        private void PingCell()
        {
            if (!_conn.On) return;
            PingSeries ps = _conn.Judge.Internet;
            if (ps.Count == 0 || !ps.Answered)
            {
                // Nothing to show yet, or a target that never answers here (the section says why): a dash,
                // so that the meter does not change size when a ping arrives.
                Cell("PING", "\u2013", "9999 ms", false, Color.Empty);
                return;
            }
            bool failing = ps.RunLost >= 2 || _conn.Judge.Down;
            Cell("PING", failing ? "\u2013" : ConnText.Ms(ps.LastRtt), "9999 ms", failing || ps.LastRtt > _settings.ConnRedMs, Color.Empty);
        }

        // Amber on either taskbar, dark or light (the pies' colours do not follow the theme either).
        private static readonly Color MeterAmber = Color.FromArgb(0xF0, 0xA0, 0x20);

        // A value's widest form at its length: the same text with every digit a 0, which is as wide as
        // any digit in the meter's font - so the column holds still while the number moves.
        private static string Zeros(string s)
        {
            char[] c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++) if (c[i] >= '1' && c[i] <= '9') c[i] = '0';
            return new string(c);
        }

        // Short, like CPU and RAM: what kind of battery it is.
        private static string BatteryLabel(BatteryKind k)
        {
            switch (k)
            {
                case BatteryKind.System: return Lang.T("BAT");
                case BatteryKind.Mouse: return Lang.T("MOUSE");
                case BatteryKind.Keyboard: return Lang.T("KEYB");
                case BatteryKind.Headset: return Lang.T("HEAD");
                case BatteryKind.Gamepad: return Lang.T("PAD");
                case BatteryKind.Phone: return Lang.T("PHONE");
            }
            return Lang.T("DEV");
        }

        private void PieCell(string label, double percent, double alertAt, Color fill)
        {
            Cell(label, Pct(percent), "100%", Over(percent, alertAt), Color.Empty, MeterShape.Pie, percent / 100.0, fill);
        }

        private void Cell(string label, string value, string widest, bool alert, Color labelInk,
            MeterShape shape = MeterShape.Text, double fraction = 0, Color fill = default(Color), string shortValue = null,
            string tip = null)
        {
            MeterCell c = new MeterCell();
            c.Label = label;
            c.Value = value;
            c.Widest = widest;
            c.Alert = alert;
            c.LabelInk = labelInk;
            c.Shape = shape;
            c.Fraction = fraction;
            c.Fill = fill;
            c.Short = shortValue;
            c.Tip = tip;
            _meterCells.Add(c);
        }

        private static bool Over(double value, double threshold) { return threshold > 0 && value >= threshold; }

        // The hottest reading of that kind: one CPU reading, but a machine can have two GPUs.
        //
        // A laptop's discrete GPU that is asleep keeps its place with a dash. It comes and goes as the
        // laptop switches it off and on, and leaving it out would make the whole meter change size
        // (and the taskbar icons next to it move) every time; a dash as wide as a reading does not.
        private void TempCell(string label, SensorClass cls)
        {
            bool found = false, asleep = false;
            double c = 0;
            for (int i = 0; i < _meterSensors.Length; i++)
            {
                SensorReading r = _meterSensors[i];
                if (r.Kind != SensorKind.Temperature || r.Class != cls) continue;
                if (r.IsAsleep) { asleep = true; continue; }
                if (!found || r.Value > c) c = r.Value;
                found = true;
            }
            bool f = _settings.TempFahrenheit;
            if (!found)
            {
                if (asleep) Cell(label, "–", f ? "212°F" : "100°C", false, Color.Empty, MeterShape.Tile, 0, default(Color), "–");
                return;
            }
            double shown = f ? c * 9.0 / 5.0 + 32.0 : c;
            string deg = shown.ToString("0", CultureInfo.InvariantCulture);
            Cell(label, deg + (f ? "°F" : "°C"), f ? "212°F" : "100°C", Over(c, _settings.HotFor(cls)), Color.Empty,
                MeterShape.Tile, 0, default(Color), deg + "°");   // a tile is too small for the unit letter
        }

        private void NetCell(string arrow, double bytesPerSec, Color ink)
        {
            Cell(arrow, RateText(bytesPerSec), _settings.NetUnitBytes ? "999.9 MB/s" : "999.9 Mbps",
                Over(ToUnit(bytesPerSec), _settings.NetAlert), ink, MeterShape.Rate);
        }

        // bytes/sec -> graph value in the selected unit (MB/s or Mbps)
        private double ToUnit(double bytesPerSec)
        {
            return _settings.NetUnitBytes ? bytesPerSec / 1e6 : bytesPerSec * 8.0 / 1e6;
        }

        private string RateText(double bytesPerSec)
        {
            return Units.Rate(bytesPerSec, !_settings.NetUnitBytes);
        }

        private static string Volume(double bytes)
        {
            if (bytes >= GiB) return string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB", bytes / GiB);
            if (bytes >= 1024.0 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / (1024.0 * 1024));
            return string.Format(CultureInfo.InvariantCulture, "{0:0} KB", bytes / 1024.0);
        }

        private static string Pct(double v) { return string.Format(CultureInfo.InvariantCulture, "{0:0}%", v); }

        private static string MBnum(double bytesPerSec)
        {
            double mb = bytesPerSec / 1e6;
            return mb >= 100 ? mb.ToString("0", CultureInfo.InvariantCulture) : mb.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpper(s[0]) + s.Substring(1);
        }

        private void AssertTopmost()
        {
            if (!_settings.AlwaysOnTop || _fullscreenApp) return;
            if (IsHandleCreated)
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private void SaveSettings() { SaveSettings(false); }

        // kept: the Settings dialog's OK - what it previewed is kept now, though it has not quite closed.
        private void SaveSettings(bool kept)
        {
            // Docked, the window sits in the strip; its floating position is what stays remembered.
            if (!Docked)
            {
                _settings.SetPos(CurrentSig(), Location.X, Location.Y); // per-resolution memory
                _settings.HasPosition = true;                            // legacy generic fallback
                _settings.X = Location.X;
                _settings.Y = Location.Y;
            }
            _settings.Opacity = Opacity;
            // The sync folder is told first: whether this is a change of this PC's own it is to have (or a
            // folder just chosen in Settings, which starts it afresh) - and how far it has got goes into
            // settings.ini with the rest, for the next start. Not while Settings is open: _settings is then
            // its live preview, not yet kept (a tray action can save meanwhile); its OK tells it.
            if (_sync != null)
            {
                if (!_inSettings || kept)
                {
                    _sync.Update(_settings.Clone());
                    _settings.SyncStart = SyncStart.None;
                    _settings.SyncBase = null;
                }
                _settings.SyncSeen = _sync.Seen;
                _settings.SyncPending = _sync.Pending;
            }
            _settings.Save();
        }

        // ---------- the sync folder ----------

        private void StartSync()
        {
            _sync = new SettingsSync();
            _sync.Take += delegate(SyncTake t) { OnUi(delegate { TakeSynced(t); }); };
            _sync.State += delegate { OnUi(RememberSync); };
            _sync.Update(_settings.Clone());
        }

        private void OnUi(MethodInvoker m)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(m); }
            catch (InvalidOperationException) { }   // closing
        }

        // Another PC's settings, newer than this PC's: taken in as if chosen in Settings, this PC's own
        // positions, docks, sync folder and hardware choices kept (see Settings.Merge). Not while Settings is
        // open: the folder is looked at again when it closes.
        private void TakeSynced(SyncTake t)
        {
            if (_inSettings || _sync == null || IsDisposed || t == null || t.Settings == null) return;
            Settings merged = Settings.Merge(_settings, t.Settings);
            // Refused when a change of this PC's own came in since it was offered (decided again, with it),
            // or syncing started afresh (another folder).
            if (!_sync.Took(t, merged)) return;
            Log.Write("sync folder: took in the settings saved " + t.Saved);
            PreviewSettings(merged);
            SaveSettings();
            ApplyOverlayVisibility();
        }

        // How far the sync folder has got, saved for the next start - not while Settings is open, whose
        // OK saves it anyway (see SaveSettings).
        private void RememberSync()
        {
            if (IsDisposed || _sync == null) return;
            _settings.SyncSeen = _sync.Seen;
            _settings.SyncPending = _sync.Pending;
            if (!_inSettings) _settings.Save();
        }

        // Written so that NaN comes out as 0.3 too (it fails every comparison): Opacity = NaN made the
        // overlay fully transparent.
        private static double ClampOpacity(double o)
        {
            if (!(o >= 0.3)) return 0.3;
            if (o > 1.0) return 1.0;
            return o;
        }
    }
}
