using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LoadView
{
    // Category-sidebar settings dialog with instant live preview. Every change is pushed to
    // the overlay via the preview callback; OK keeps it (caller persists), Cancel reverts.
    internal sealed class SettingsForm : Form
    {
        // All from Theme, so the dialog matches the overlay — and so choosing a theme inside the
        // dialog can restyle the dialog itself rather than leaving a dark window claiming to preview
        // a light one.
        private static Color Bg { get { return Theme.DialogBack; } }
        private static Color NavBg { get { return Theme.NavBack; } }
        private static Color Ink { get { return Theme.Text; } }
        private static Color Dim { get { return Theme.Dim; } }
        private static Color Accent { get { return Theme.Accent; } }
        private static Color FieldBg { get { return Theme.FieldBack; } }

        private Settings _working;
        private readonly Action<Settings> _preview;
        // Supplies the sensors that are readable right now, so the tile list can show real values
        // instead of bare identifiers. Null in tests, which the list handles.
        private readonly Func<SensorReading[]> _sensors;
        // Where the taskbar meter ended up, in English (the overlay owns the meter). Null in tests.
        private readonly Func<string> _meterStatus;
        // And where that differs from what was asked for, already translated (TaskbarMeter.Notes).
        private readonly Func<string> _meterNotesSource;
        private bool _suspend;

        private ListBox _nav;
        private Panel _host;
        private readonly List<Panel> _pages = new List<Panel>();
        private readonly ToolTip _tips = new ToolTip();

        // layout metrics (within a page)
        private Panel _panel;
        private int _y;
        private const int LabelX = 16;
        private const int LabelW = 176;
        private const int CtrlX = 200;

        // controls
        private NumericUpDown _width, _graphH, _driveH, _refreshMs, _clockSize, _dateSize, _daySize,
            _driveLblSize, _listSize, _topRows, _ipSize, _netTotalsSize, _ipLanSec, _ipWanSec,
            _tileH, _tileCols, _tileLabel, _tileValue;
        private CheckedListBox _tiles, _fans, _batteryList;
        private NumericUpDown _batteryLow;
        private CheckBox _batteryLogi, _batteryVendors, _batteryApple;
        private readonly Func<BatteryReading[]> _batteryReadings;
        private Label _fansEmptyHint, _fansNeedDriver;
        // The temperature list's "nothing readable" line; and set while SensorsChanged remakes the list, whose
        // ticks are then the user's own, not a change.
        private Label _tilesEmptyHint;
        private bool _listQuiet;
        // The choice the temperature list was made from, whether that was "everything" (empty), and whether
        // the user has changed the list since (see TileChoice). Taken afresh when the choice itself is replaced
        // (_tilesNewBase: the first build, Import, Reset); a rebuild of the pages for anything else (the
        // language, the update page) keeps them, so a sensor that comes later is still ticked as it would have
        // been in the list as the dialog opened.
        private List<string> _tilesChosen = new List<string>();
        private bool _tilesShowAll, _tilesEdited;
        private bool _tilesNewBase = true;
        // Set by the overlay as the dialog opens: some temperatures were not being read, and the list fills
        // in when they are (SensorsChanged). Until then it may not list every sensor there is.
        internal bool SensorsPending;
        // Rows that take room only while they say something (see Reflow), and where everything on
        // their pages was put at build time.
        private readonly List<FlexRow> _flexRows = new List<FlexRow>();
        private readonly Dictionary<Control, int> _builtTop = new Dictionary<Control, int>();
        private CheckBox _checkUpdates, _tilesFill;
        // TOP NET's switch on its page: a section switch (see SectionSwitch), and the helper's job as well.
        private CheckBox _topNet;
        private CheckBox _byApp, _windowsAsOne, _ramVerdict;
        private ComboBox _diskHealth;
        // Sections with a switch of their own on their page as well (TOP NET, CONNECTION, Microphone &
        // camera): the switch and the section's row under Sections follow each other.
        private readonly Dictionary<string, CheckBox> _sectionSwitches = new Dictionary<string, CheckBox>();
        private bool _syncingSections;
        // Connection (see BuildConnection). The target is taken when the box is left, not at each key:
        // half-typed, "8.8" is an address too, and the overlay would start pinging it.
        private CheckBox _connLink, _connVpn, _connLog;
        private TextBox _connTarget;
        private NumericUpDown _connInterval, _connRedMs, _connRedLoss, _connSize;
        // A newer release to show on a page of its own, first and selected (null: no such page).
        private UpdateInfo _update;
        private bool _navTouched;   // the user has picked a page; a late update must not take over
        private Button _updateNow;
        private Label _updateStatus;
        private bool _updating;

        // Set when Update now has downloaded, checked and test-started the new exe: the overlay swaps
        // it in and restarts once this dialog has closed (see Updater).
        public string StagedUpdate { get; private set; }
        private Font _bigFont;
        private CheckBox _seconds, _dateBold, _dayBold, _driveLblBold, _extIp, _top, _lock, _startup, _debugLog,
            _accurateDriver, _showWanCountry, _showWanFlag, _wideSensors, _wakeGpu;
        private ComboBox _netUnit, _tempUnit, _theme, _language, _dayLang, _dockSide;
        private CheckBox _dockReserve, _dockAll;
        private CheckBox _meterOn, _hideOverlay, _meterAvoid;
        private ComboBox _meterPlace, _meterStyle, _meterDisplay, _meterPosition;
        private NumericUpDown _meterSize;
        private CheckedListBox _meterList;
        private Label _meterNow, _meterNotes;
        private Panel _meterPage;
        // What each entry of the Display list stands for, in the list's order.
        private readonly List<MeterDisplay> _displayChoices = new List<MeterDisplay>();
        private Button _clockColor, _dateColor, _dayColor, _netDownColor, _netUpColor;
        private CheckedListBox _order;
        private TrackBar _opacity;
        private Label _opacityVal;

        // Notifications: the master switch, then each rule's tick and number (see BuildNotifications).
        private CheckBox _notifyOn, _ruleDevice, _ruleLaptopFull, _ruleLaptopLow, _ruleHot, _ruleThrottle,
            _ruleDrive, _ruleDiskHealth, _ruleDiskErrors, _ruleIp, _ruleConnLost, _ruleHighPing;
        private NumericUpDown _ruleDevicePct, _ruleLaptopFullPct, _ruleLaptopLowPct, _ruleHotSec,
            _ruleThrottleSec, _ruleDrivePct, _ruleDriveGb, _ruleConnLostSec, _ruleHighPingSec;
        private Label _ruleHotNow, _ruleIpNeeds, _notifyTestResult;
        // The microphone and camera page, and their two rules on the Notifications page.
        private CheckBox _micShow, _micCamera, _micAlways, _micClick, _micIgnoreAlways, _ruleMic, _ruleCam;
        private TextBox _micIgnore;
        // Settings on other PCs (Advanced): the sync folder's tick, the folder shown, and the folder itself.
        private CheckBox _syncOn;
        private TextBox _syncBox;
        private string _syncPath = "";
        // The data limit's rule (Notifications page), and its remark while there is no limit to watch.
        private CheckBox _ruleData;
        private Label _ruleDataNeeds;

        // Data usage (Network & IP page): the period, the limit, what counts and what the DATA section shows.
        private NumericUpDown _dataDay, _dataCap, _dataApps, _dataSize;
        private CheckBox _dataCapOn, _dataToday, _dataProjection, _dataLast;
        private ComboBox _dataCount;
        private int _ruleNumX;   // where every rule's number starts, so they stand in one column

        // Set by the overlay: shows a sample notification from its tray icon and says how it went (see
        // Notifier.ShowTest). Null in tests.
        internal Func<string> TestNotification { get; set; }

        // Set by the overlay: opens the outage log over the dialog (see OutageLogForm). Null in tests.
        internal Action<IWin32Window> ShowOutages { get; set; }

        // The "hot" thresholds, one row per kind of component, in the order they are shown.
        private static readonly SensorClass[] HotClasses =
        {
            SensorClass.Cpu, SensorClass.Gpu, SensorClass.Disk, SensorClass.Other
        };
        private static readonly string[] HotNames = { "CPU", "GPU", "Disks", "Chipset & others" };
        private static readonly string[] HotTips =
        {
            "Turn the CPU reading red from this temperature upwards.",
            "Turn the GPU reading red from this temperature upwards.",
            "Turn a disk reading red from this temperature upwards. Drives run cooler than chips and "
                + "mind heat more, so this belongs well below the CPU figure.",
            "Turn chipset and any other driver-provided reading red from this temperature upwards."
        };
        private readonly NumericUpDown[] _tempHot = new NumericUpDown[4];
        private readonly CheckBox[] _tempHotOn = new CheckBox[4];
        private readonly Label[] _tempHotEquiv = new Label[4];
        private readonly Button[] _gColor = new Button[6];
        private readonly NumericUpDown[] _gMax = new NumericUpDown[6];
        private readonly NumericUpDown[] _gAlert = new NumericUpDown[6];
        private readonly CheckBox[] _gAuto = new CheckBox[6];
        private readonly CheckBox[] _gAlertOn = new CheckBox[6];
        private CheckBox _cpuClock, _cpuLimitBadge;

        // The Power page.
        private CheckBox _powerCpu, _powerGpu, _powerBattery, _priceOn, _costHour, _costDay, _costMonth;
        private NumericUpDown _powerRest, _price;
        private TextBox _currency;

        // The History page.
        private CheckBox _historyOn, _historyClick;
        private ComboBox _historyDays;
        private CheckedListBox _historyItems;
        private Label _historyFile, _historyStatus;
        private Button _historyDelete;
        private int _historyDaysBefore;   // as the dialog opened: fewer on OK is asked about first

        // Set by the overlay: deletes the history, the part not written yet included (see
        // HistoryRecorder.Delete), and says whether it could. Null in tests that do not set it.
        internal Func<bool> HistoryDelete { get; set; }
        // Set by the overlay: what is wrong with the history right now, or null (HistoryRecorder.Status). Set
        // after the pages are built, so when there is something to say the pages are built again with it.
        internal Func<string> HistoryStatus
        {
            get { return _historyStatusSource; }
            set
            {
                _historyStatusSource = value;
                if (value != null && value() != null && _pages.Count > 0) RebuildPages();
            }
        }
        private Func<string> _historyStatusSource;
        // Asks a yes/no question; a message box unless the checks put their own answer in.
        internal Func<string, bool> Ask { get; set; }

        public Settings Result { get { return _working; } }

        public SettingsForm(Settings working, Action<Settings> preview)
            : this(working, preview, null) { }

        public SettingsForm(Settings working, Action<Settings> preview, Func<SensorReading[]> sensors)
            : this(working, preview, sensors, null) { }

        public SettingsForm(Settings working, Action<Settings> preview, Func<SensorReading[]> sensors,
            Func<string> meterStatus)
            : this(working, preview, sensors, meterStatus, null) { }

        public SettingsForm(Settings working, Action<Settings> preview, Func<SensorReading[]> sensors,
            Func<string> meterStatus, UpdateInfo update)
            : this(working, preview, sensors, meterStatus, update, null) { }

        public SettingsForm(Settings working, Action<Settings> preview, Func<SensorReading[]> sensors,
            Func<string> meterStatus, UpdateInfo update, Func<BatteryReading[]> batteries)
            : this(working, preview, sensors, meterStatus, update, batteries, null) { }

        public SettingsForm(Settings working, Action<Settings> preview, Func<SensorReading[]> sensors,
            Func<string> meterStatus, UpdateInfo update, Func<BatteryReading[]> batteries, Func<string> meterNotes)
        {
            _meterNotesSource = meterNotes;
            _batteryReadings = batteries;
            _working = working;
            _historyDaysBefore = working.HistoryDays;
            _preview = preview;
            _sensors = sensors;
            _meterStatus = meterStatus;
            _update = update;

            Text = Lang.T("LoadView Settings");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Bg;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font; // scale consistently on high-DPI displays
            // 600 rather than 560: the Temperatures page outgrew the shorter dialog once each kind of
            // component got its own threshold, and every page has room to spare at this height.
            ClientSize = new Size(660, 600);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 52;
            bottom.BackColor = Bg;
            Controls.Add(bottom);
            BuildButtons(bottom);

            _host = new Panel();
            _host.Dock = DockStyle.Fill;
            _host.BackColor = Bg;
            Controls.Add(_host);

            _nav = new ListBox();
            _nav.Dock = DockStyle.Left;
            _nav.Width = 150;
            _nav.BackColor = NavBg;
            _nav.ForeColor = Ink;
            _nav.BorderStyle = BorderStyle.None;
            _nav.IntegralHeight = false; // fill the docked height (don't collapse to whole items)
            _nav.DrawMode = DrawMode.OwnerDrawFixed;
            _nav.ItemHeight = 30;
            _nav.DrawItem += NavDrawItem;
            _nav.SelectedIndexChanged += delegate { ShowPage(_nav.SelectedIndex); };
            _nav.MouseDown += delegate { _navTouched = true; };
            _nav.KeyDown += delegate { _navTouched = true; };
            Controls.Add(_nav);
            _host.BringToFront(); // Fill must be front of z-order so it docks beside the nav, not under it

            _suspend = true;
            BuildAllPages();
            _suspend = false;

            _nav.SelectedIndex = 0;
        }

        // ---------- pages ----------

        // One page per subject. The old split had graph height under "Layout", the NET graph's colours
        // on a different page from its scale, and the IP section's options spread over three pages —
        // so each page here owns everything about one thing, and nothing else.
        private void BuildAllPages()
        {
            _sectionSwitches.Clear();
            if (_update != null) AddPage("New version", BuildUpdate);   // first, so it is what opens
            AddPage("Window", BuildWindow);
            AddPage("Taskbar", BuildTaskbar);
            AddPage("Sections", BuildSections);
            AddPage("Graphs", BuildGraphs);
            AddPage("Power", BuildPower);
            AddPage("History", BuildHistory);   // the past of what the two pages before it set up
            AddPage("Clock & date", BuildClockDate);
            AddPage("Microphone & camera", BuildMicrophone, true);   // its section sits under the clock
            AddPage("Drives & processes", BuildDrivesProcesses);
            AddPage("Network & IP", BuildNetwork);
            AddPage("Connection", BuildConnection);
            AddPage("Temperatures", BuildTemperatures);
            AddPage("Fans", BuildFans);
            AddPage("Batteries", BuildBatteries);
            AddPage("Notifications", BuildNotifications);   // after the pages whose readings it watches
            AddPage("Advanced", BuildAdvanced);
            // Rows that have nothing to say as the dialog opens take no room from the start (see Reflow):
            // each page only remembers where it put everything once it is built.
            Reflow();
        }

        private void AddPage(string name, Action build) { AddPage(name, build, false); }

        // shortName: the list on the left is narrow, and where a language's full name does not fit there,
        // "<name> (short)" has a shorter one (the full one is used everywhere else, and in English).
        private void AddPage(string name, Action build, bool shortName)
        {
            Panel p = new Panel();
            p.BackColor = Bg;
            p.Dock = DockStyle.Fill;
            p.AutoScroll = true;
            p.Visible = false;
            _host.Controls.Add(p);
            _panel = p;
            _y = 16;
            int rows = _flexRows.Count;
            build();
            // A page with a row that can fold away remembers where it put everything.
            if (_flexRows.Count > rows) foreach (Control c in p.Controls) _builtTop[c] = c.Top;
            _pages.Add(p);
            string label = Lang.T(name);
            if (shortName && Lang.Code != "en") label = Lang.T(name + " (short)");
            _nav.Items.Add(label);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < _pages.Count; i++) _pages[i].Visible = (i == index);
            if (index >= 0 && index < _pages.Count) _pages[index].BringToFront();
        }

        private void NavDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(sel ? Accent : NavBg))
                e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle t = new Rectangle(e.Bounds.X + 12, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, _nav.Items[e.Index].ToString(), _nav.Font, t,
                sel ? Color.White : Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        private void BuildWindow()
        {
            _theme = AddChoice("Theme", new string[] { "Follow system", "Dark", "Light" },
                _working.Theme == ThemeMode.Dark ? 1 : (_working.Theme == ThemeMode.Light ? 2 : 0),
                "Follow system tracks the Windows app theme, including when you switch it.");
            _theme.SelectedIndexChanged += delegate { RestyleForTheme(); };

            // Language names stay in their own language, so whoever is looking for theirs finds it
            // whatever the dialog is currently showing.
            _language = AddChoice("Language",
                new string[] { "Follow system", "English", "Čeština", "Español", "Deutsch", "Français", "Italiano" },
                (int)_working.Language,
                "Follow system uses the Windows display language when LoadView has it, and English otherwise.");
            _language.SelectedIndexChanged += delegate { BeginInvoke(new MethodInvoker(Relocalize)); };

            _width = AddNum("Window width (px)", Settings.MinWidth, Settings.MaxWidth, _working.Width,
                "Overall width of the overlay panel.");

            RowLabel("Opacity");
            _opacity = new TrackBar();
            _opacity.Minimum = 30; _opacity.Maximum = 100; _opacity.TickFrequency = 10;
            _opacity.Value = Clamp((int)Math.Round(_working.Opacity * 100), 30, 100);
            _opacity.SetBounds(CtrlX - 4, _y, 150, 40);
            _opacity.Scroll += delegate { _opacityVal.Text = _opacity.Value + "%"; OnChanged(); };
            Tip(_opacity, "How see-through the overlay is.");
            _panel.Controls.Add(_opacity);
            _opacityVal = new Label();
            _opacityVal.Text = _opacity.Value + "%";
            _opacityVal.ForeColor = Ink;
            _opacityVal.SetBounds(CtrlX + 150, _y + 8, 44, 20);
            _panel.Controls.Add(_opacityVal);
            _y += 46;

            _top = AddCheck("Always on top", _working.AlwaysOnTop,
                "Float above other windows. Unchecked = an ordinary window other apps can cover.");
            _lock = AddCheck("Lock position", _working.Locked,
                "Stop the overlay being dragged. \"Reset position\" in the menu still works.");
            _startup = AddCheck("Start with Windows", Startup.IsEnabled(),
                "Add a shortcut to your Startup folder.");

            // Spelled out here (and not only in the menu) so it is clear what the menu items do: what
            // each side looks like, what reserving adds, and that each monitor setup keeps its own.
            GroupHeader("Dock to edge");
            Hint("Holds the overlay against an edge of the monitor it is on. Left or right, it becomes a "
                + "full-height sidebar; top or bottom, its sections line up side by side in a band as tall "
                + "as a graph - at the bottom, right above the taskbar.");
            DockChoice dock = _working.DockFor(OverlayForm.CurrentSig());
            _dockSide = AddChoice("Side", new string[] { "Off", "Left", "Right", "Top", "Bottom" },
                (int)dock.Side, "The right-click menu has the same choice, under Dock to edge.");
            _dockReserve = AddCheck("Reserve the space", dock.Reserve,
                "Keep the strip for the overlay, the way the taskbar keeps its own: maximized windows "
                + "stop at its edge instead of covering it. Unticked, windows can still go underneath.");
            _dockAll = AddCheck("Use on every display setup", _working.DockEverywhere,
                "One setting for every monitor layout and resolution.");
            // Docked, the overlay does not move: Lock position has nothing to do (and keeps its tick
            // for when it floats again).
            _lock.Enabled = _dockSide.SelectedIndex == 0;
            _dockSide.SelectedIndexChanged += delegate { _lock.Enabled = _dockSide.SelectedIndex == 0; };
            Hint("Unticked, each monitor layout and resolution remembers its own choice, just as it "
                + "remembers its own window position.");
        }

        // A newer release: what it is, where to get it, and what changed. The notes come from GitHub
        // as written (in English) and are shown as plain text.
        private void BuildUpdate()
        {
            UpdateInfo u = _update;
            GroupHeader("New version available");
            if (_bigFont == null) _bigFont = new Font(Font.FontFamily, Font.Size + 2f, FontStyle.Bold);
            Label head = RawLabel(LabelX, _y, HintW, Lang.F("LoadView {0} is out - you have {1}.", u.Version, AppInfo.Version), Ink);
            head.Font = _bigFont;
            head.Height = TextRenderer.MeasureText(head.Text, _bigFont, new Size(HintW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 4;
            _y += head.Height + 6;
            if (u.Published != DateTime.MinValue)
                RawHint(Lang.F("Released {0}.", u.Published.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), 1);

            // Update now where the release allows it (an exe with a published checksum), and the
            // download page either way.
            int bx = LabelX;
            if (Updater.Usable(u))
            {
                Button now = new Button();
                now.Text = Lang.T("Update now");
                now.SetBounds(bx, _y, Math.Max(140, TextRenderer.MeasureText(now.Text, Font).Width + 24), 30);
                StyleButton(now);
                Tip(now, "Downloads the new LoadView.exe from GitHub, checks it, puts it in place of this one "
                    + "and restarts LoadView. Your settings stay.");
                UpdateInfo target = u;
                now.Click += delegate { StartUpdate(target); };
                _panel.Controls.Add(now);
                _updateNow = now;
                bx = now.Right + 10;
            }
            Button get = new Button();
            get.Text = Lang.T("Open the download page");
            get.SetBounds(bx, _y, Math.Max(200, TextRenderer.MeasureText(get.Text, Font).Width + 24), 30);
            StyleButton(get);
            Tip(get, "Opens the release on GitHub in your browser.");
            string url = u.Url;
            get.Click += delegate
            {
                try { System.Diagnostics.Process.Start(url); }
                catch (Exception ex) { Log.Write("open release page", ex); }
            };
            _panel.Controls.Add(get);
            _y += 36;
            if (_updateNow != null) _updateStatus = Hint("", 1);

            // The address itself as well, so it is plain where the button goes.
            LinkLabel link = new LinkLabel();
            link.Text = url;
            link.AutoSize = false;
            link.AutoEllipsis = true;
            link.UseMnemonic = false;
            link.LinkColor = Accent;
            link.ActiveLinkColor = Accent;
            link.VisitedLinkColor = Accent;
            link.SetBounds(LabelX, _y, HintW, 20);
            Tip(link, "Opens the release on GitHub in your browser.");
            link.LinkClicked += delegate
            {
                try { System.Diagnostics.Process.Start(url); }
                catch (Exception ex) { Log.Write("open release page", ex); }
            };
            _panel.Controls.Add(link);
            _y += 28;
            Hint(Updater.Usable(u)
                ? "Update now downloads the new LoadView.exe from GitHub, checks it against the checksum GitHub "
                  + "publishes for it, replaces this one and restarts LoadView. Your settings stay. With the "
                  + "sensor driver or TOP NET on, Windows asks for administrator permission once for the new version."
                : "Put the new LoadView.exe in place of this one; your settings stay. If you use the accurate "
                  + "CPU temperature, Windows asks for administrator permission once for the new version.", 3);

            GroupHeader("What's new");
            if (Lang.Code != "en") Hint("The release notes are in English.");
            TextBox notes = new TextBox();
            notes.Multiline = true;
            notes.ReadOnly = true;
            notes.WordWrap = true;
            notes.ScrollBars = ScrollBars.Vertical;
            notes.BorderStyle = BorderStyle.FixedSingle;
            notes.BackColor = FieldBg;
            notes.ForeColor = Ink;
            notes.Text = u.Notes ?? "";
            notes.SetBounds(LabelX, _y, HintW, Math.Max(140, ClientSize.Height - 52 - _y - 16));
            _panel.Controls.Add(notes);
            _y += notes.Height + 8;
        }

        private void StartUpdate(UpdateInfo u)
        {
            if (_updating) return;
            _updating = true;
            _updateNow.Enabled = false;
            SetUpdateStatus(Lang.F("Downloading... {0} %", 0), false);
            Updater.Prepare(u,
                delegate(int pct)
                {
                    PostUi(delegate
                    {
                        SetUpdateStatus(pct < 0 ? Lang.T("Checking the download...") : Lang.F("Downloading... {0} %", pct), false);
                    });
                },
                delegate(Updater.Result r)
                {
                    // Closed in the meantime: nothing is waiting for the file, so it goes.
                    if (IsDisposed && r.StagedPath != null)
                    {
                        try { System.IO.File.Delete(r.StagedPath); } catch { }
                        return;
                    }
                    PostUi(delegate { UpdateDone(r); });
                });
        }

        private void PostUi(MethodInvoker m)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(m); }
            catch (InvalidOperationException) { }   // the dialog is going away
        }

        private void UpdateDone(Updater.Result r)
        {
            _updating = false;
            if (r.StagedPath != null)
            {
                StagedUpdate = r.StagedPath;
                SetUpdateStatus(Lang.T("Restarting LoadView..."), false);
                // As OK: what was changed in the dialog is kept, then the overlay restarts.
                CommitToWorking();
                Startup.SetEnabled(_startup.Checked);
                DialogResult = DialogResult.OK;
                return;
            }
            if (_updateNow != null) _updateNow.Enabled = true;
            SetUpdateStatus(r.ErrorArg != null ? Lang.F(r.Error, r.ErrorArg) : Lang.T(r.Error), true);
        }

        private void SetUpdateStatus(string text, bool error)
        {
            if (_updateStatus == null || _updateStatus.IsDisposed) return;
            _updateStatus.Text = text;
            _updateStatus.ForeColor = error ? Theme.Alert : Ink;
            int h = TextRenderer.MeasureText(text, Font, new Size(HintW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            _updateStatus.Height = Math.Max(_updateStatus.Height, h + 2);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_updating && StagedUpdate == null) Updater.Cancel();
            base.OnFormClosing(e);
        }

        // A release that turns up while the dialog is already open (the check runs in the background):
        // the page is added in front, and opened unless the user has already gone to another page.
        public void ShowUpdate(UpdateInfo u)
        {
            if (u == null || _update != null || IsDisposed) return;
            CommitToWorking();   // the pages are rebuilt from _working: keep what was edited
            int sel = _nav.SelectedIndex;
            _update = u;
            RebuildPages();
            _nav.SelectedIndex = _navTouched ? Math.Min(sel + 1, _nav.Items.Count - 1) : 0;
        }

        private void BuildTaskbar()
        {
            GroupHeader("Taskbar meter");
            Hint("A compact readout on the taskbar, beside the notification icons. Click it to show or "
                + "hide the overlay; right-click it for the menu.");
            _meterOn = AddCheck("Show the taskbar meter", _working.MeterOn,
                "The same switch as Taskbar meter in the right-click menu.");
            _meterPlace = AddChoice("Where", new string[] { "In the taskbar (experimental)", "Strip above the taskbar" },
                (int)_working.MeterPlace,
                "In the taskbar puts it inside the taskbar itself. The strip reserves a thin band above "
                + "the taskbar, so maximized windows stop above it.");
            BuildMeterDisplay();
            _meterAvoid = AddCheck("Keep clear of the buttons", _working.MeterAvoid,
                "LoadView asks Windows where the taskbar buttons are (UI Automation, read only, when the taskbar "
                + "changes) and keeps the meter clear of them. Unticked, the meter sits beside the notification "
                + "area as it always did, whatever is underneath.");
            _meterPosition = AddChoice("Position",
                new string[] { "Automatic (avoid the buttons)", "Next to the notification area", "Start of the taskbar" },
                (int)_working.MeterPosition,
                "Automatic keeps the meter beside the notification area while the taskbar buttons leave room "
                + "there, and otherwise moves it to the free start of a centred taskbar (its left end; the top "
                + "of a vertical one). Short of room, it shows fewer readings. When a button appears where the "
                + "meter is, the meter moves out of its way - it may take a moment to react.");
            // Only for the meter in the taskbar (the strip has a band of its own), and Position only while
            // the buttons are kept clear of.
            MeterRowsEnabled();
            _meterPlace.SelectedIndexChanged += delegate { MeterRowsEnabled(); };
            _meterAvoid.CheckedChanged += delegate { MeterRowsEnabled(); };
            _meterStyle = AddChoice("Style", new string[] { "Text", "Graphical: pies and tiles" },
                (int)_working.MeterStyle,
                "Text: labels and values in two rows. Graphical: CPU, RAM, GPU, disk and drives as pies in "
                + "the graphs' colours, temperatures as tiles, speeds in pairs, all in one row.");
            // Says what actually happened, which is not always what was asked for: Windows can refuse
            // the inside spot, and then the meter is laid over the taskbar instead.
            _meterNow = Hint("", 1);
            // Under it, only when there is something to say (the chosen display missing, the buttons
            // leaving too little room, ...): it grows and shrinks, and what is below moves with it.
            _meterPage = _panel;
            _meterNotes = RawLabel(LabelX, _y, HintW, "", Dim);
            _meterNotes.Height = 0;
            UpdateMeterNow();
            if (_meterNotes.Height > 0) _y += _meterNotes.Height + 6;
            Hint("Windows no longer has an official way into the taskbar. LoadView uses one that works on "
                + "current Windows 10 and 11 but that an update could break; if Windows does not let the "
                + "meter in, it is laid over the taskbar instead. The strip is the documented way.");
            _meterSize = AddNum("Text size (pt)", (int)Settings.MinMeterPt, (int)Settings.MaxMeterPt,
                (int)_working.MeterTextSize, "Size of the meter's text. Too big for two rows, and it uses one.");
            _hideOverlay = AddCheck("Hide the overlay window", _working.HideOverlay,
                "Show only the taskbar meter. A click on the meter, or Show / Hide in the tray menu, "
                + "brings the overlay back.");
            Hint("Graphs above the taskbar: dock the overlay to the bottom, on the Window page.");

            GroupHeader("Readings");
            Hint("Check what to show.  ▲ ▼ sets the order: in text, two rows filled column by column; "
                + "graphical, one row.");
            _meterList = BuildMeterList();
        }

        private CheckedListBox BuildMeterList()
        {
            CheckedListBox box = new CheckedListBox();
            box.BackColor = FieldBg;
            box.ForeColor = Ink;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.IntegralHeight = false;
            box.CheckOnClick = true;
            _panel.Controls.Add(box);   // first, so ItemHeight below is measured in the page's font

            // Ticked ones in their saved order, then the rest in the usual order.
            List<string> order = new List<string>(_working.MeterItems);
            foreach (string k in TaskbarMeter.AllItems) if (!order.Contains(k)) order.Add(k);
            foreach (string k in order)
            {
                int idx = box.Items.Add(new MeterItem(k));
                box.SetItemChecked(idx, _working.MeterItems.Contains(k));
            }
            box.ItemCheck += delegate { BeginInvoke(new MethodInvoker(OnChanged)); };
            box.SetBounds(LabelX, _y, 300, box.Items.Count * box.ItemHeight + 6);   // all of them, no scrolling

            Button up = SmallButton("▲", box.Right + 10, _y);
            up.Click += delegate { MoveInList(box, -1); };
            Tip(up, "Move the selected reading up");
            _panel.Controls.Add(up);
            Button down = SmallButton("▼", box.Right + 10, _y + 36);
            down.Click += delegate { MoveInList(box, 1); };
            Tip(down, "Move the selected reading down");
            _panel.Controls.Add(down);
            _y += box.Height + 8;
            return box;
        }

        private void MeterRowsEnabled()
        {
            bool inside = _meterPlace.SelectedIndex == 0;
            _meterAvoid.Enabled = inside;
            _meterPosition.Enabled = inside && _meterAvoid.Checked;
        }

        // Lists the main taskbar, each other display that has a taskbar of its own, and all of them.
        // A chosen display that is not there now stays in the list, so that opening Settings does not
        // quietly forget it.
        private void BuildMeterDisplay()
        {
            List<TaskbarInfo> bars = Taskbars.Find();
            TaskbarInfo main = bars.Count > 0 ? bars[0] : null;
            List<string> names = new List<string>();
            _displayChoices.Clear();
            names.Add(Lang.T("Main display"));
            _displayChoices.Add(MeterDisplay.Main);
            for (int i = 1; i < bars.Count; i++)
            {
                // Two alike (same model, size and side): numbered, so they can still be told apart.
                string label = Taskbars.Label(bars[i], main);
                int same = 0;
                for (int j = 1; j < bars.Count; j++) if (Taskbars.Label(bars[j], main) == label) same++;
                if (same > 1) label += " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
                names.Add(label);
                _displayChoices.Add(MeterDisplay.Of(bars[i]));
            }
            MeterDisplay want = _working.MeterDisplay ?? MeterDisplay.Main;
            int sel = 0;
            if (want.IsOne)
            {
                TaskbarInfo t = want.Pick(bars);
                int at = t == null ? -1 : bars.IndexOf(t);
                if (at > 0) sel = at;
                else
                {
                    // On the display that has the main taskbar now, or on one that is not connected.
                    names.Add(at == 0 ? Taskbars.Label(bars[0], null)
                        : (want.Bounds.IsEmpty ? Lang.T("A display that is not connected")
                           : Lang.F("{0} display (not connected)", Taskbars.Resolution(want.Bounds))));
                    _displayChoices.Add(want);
                    sel = names.Count - 1;
                }
            }
            names.Add(Lang.T("Every display"));
            _displayChoices.Add(MeterDisplay.All);
            if (want.IsAll) sel = names.Count - 1;
            _meterDisplay = AddRawChoice("Which display", names.ToArray(), sel,
                "Which display's taskbar the meter goes on. Other displays have a taskbar of their own only "
                + "with \"Show my taskbar on all displays\" on, in the taskbar settings of Windows.");
            if (bars.Count <= 1 && Screen.AllScreens.Length > 1)
                Hint("Only the main display has a taskbar now. For the others, turn on \"Show my taskbar on all "
                    + "displays\" in the taskbar settings of Windows.");
        }

        private void UpdateMeterNow()
        {
            if (_meterNow == null || _meterStatus == null) return;
            _meterNow.Text = Lang.F("Now: {0}", Lang.T(_meterStatus()));
            if (_meterNotes != null && !_meterNotes.IsDisposed)
                SetMeterNotes(_meterNotesSource != null ? (_meterNotesSource() ?? "") : "");
        }

        // The meter moved on its own (a look at the taskbar's buttons finished, a display came or went).
        public void MeterMoved()
        {
            if (!IsDisposed) UpdateMeterNow();
        }

        private void SetMeterNotes(string t)
        {
            if (t == _meterNotes.Text) return;
            int h = t.Length == 0 ? 0 : TextRenderer.MeasureText(t, Font, new Size(HintW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 2;
            int was = _meterNotes.Height;
            int delta = (h > 0 ? h + 6 : 0) - (was > 0 ? was + 6 : 0);
            int top = _meterNotes.Top;
            _meterNotes.Text = t;
            if (delta == 0) return;
            _meterPage.SuspendLayout();
            foreach (Control c in _meterPage.Controls)
                if (c != _meterNotes && c.Top >= top) c.Top += delta;   // everything from its top down
            _meterNotes.Height = h;
            _meterPage.ResumeLayout();
        }

        private sealed class MeterItem
        {
            public readonly string Key;
            public MeterItem(string key) { Key = key; }
            public override string ToString() { return TaskbarMeter.DisplayName(Key); }
        }

        private void BuildSections()
        {
            Hint("Check = visible.  Select an item and use ▲ ▼ to reorder.");
            Hint("Each section's own options live on the matching page.");
            _order = new CheckedListBox();
            _order.BackColor = FieldBg;
            _order.ForeColor = Ink;
            _order.BorderStyle = BorderStyle.FixedSingle;
            _order.IntegralHeight = false;
            _order.CheckOnClick = true;
            _order.SetBounds(LabelX, _y, 300, Settings.AllSections.Length * 20 + 6);
            foreach (string key in _working.Order)
            {
                int idx = _order.Items.Add(new SecItem(key));
                _order.SetItemChecked(idx, _working.GetShow(key));
            }
            _order.ItemCheck += delegate { BeginInvoke(new MethodInvoker(OnChanged)); };
            _order.ItemCheck += delegate { BeginInvoke(new MethodInvoker(SectionsToSwitches)); };
            _panel.Controls.Add(_order);

            Button up = SmallButton("▲", _order.Right + 10, _y);
            up.Click += delegate { MoveItem(-1); };
            Tip(up, "Move the selected section up");
            _panel.Controls.Add(up);
            Button down = SmallButton("▼", _order.Right + 10, _y + 36);
            down.Click += delegate { MoveItem(1); };
            Tip(down, "Move the selected section down");
            _panel.Controls.Add(down);
            _y += _order.Height + 8;
        }

        private void BuildGraphs()
        {
            _graphH = AddNum("Graph height (px)", Settings.MinGraphH, Settings.MaxGraphH, _working.GraphHeight,
                "Height of every metric graph. (This used to sit under Layout, which is why it was hard to find.)");
            _y += 6;

            // "Auto" and "Alert" are checkboxes rather than the old magic zero: the number fields used
            // to mean "0 = auto" and "0 = off", which was only explained in a hint above the table.
            // Column x-positions are tight on purpose: the page is 660 - 150 (nav) wide and loses
            // another ~17 to the scrollbar, so the last field has to end before ~490.
            Label(100, _y, 60, "colour", Dim);
            Label(196, _y, 60, "scale", Dim);
            Label(344, _y, 60, "red alert", Dim);
            _y += 22;

            string[] names = { "CPU", "GPU", "MEM", "DISK", "NET", "POWER" };
            double[] maxes = { _working.CpuMax, _working.GpuMax, _working.MemMax, _working.DiskMax, _working.NetMax, _working.PowerMax };
            double[] alerts = { _working.CpuAlert, _working.GpuAlert, _working.MemAlert, _working.DiskAlert, _working.NetAlert, _working.PowerAlert };
            Color[] colors = { _working.CpuColor, _working.GpuColor, _working.MemColor, _working.DiskColor, Color.Empty, _working.PowerColor };

            for (int i = 0; i < names.Length; i++)
            {
                Label(LabelX, _y + 5, 80, names[i], Ink);   // up to the colour button: PUISSANCE is long

                if (i != 4)
                {
                    _gColor[i] = GraphColor(100, colors[i]);
                }
                else
                {
                    // The NET graph draws two series, so its two colours belong here with its scale
                    // rather than on the Network page, which is where they used to hide.
                    _netDownColor = GraphColor(100, _working.NetDownColor);
                    Tip(_netDownColor, "Download series colour.");
                    _netUpColor = GraphColor(142, _working.NetUpColor);
                    Tip(_netUpColor, "Upload series colour.");
                }

                bool autoScale = maxes[i] <= 0;
                _gAuto[i] = GraphToggle(196, "Auto", autoScale,
                    "Scale the graph to the highest recent value instead of a fixed maximum.");
                _gMax[i] = GraphNum(Math.Max(266, _gAuto[i].Right + 4), autoScale ? 0 : maxes[i]);
                _gMax[i].Enabled = !autoScale;
                Tip(_gMax[i], i == 4 ? "Fixed top of the scale, in the unit chosen on the Network page."
                    : (i == 5 ? "Fixed top of the scale, in watts." : "Fixed top of the scale (percent)."));

                bool alertOn = alerts[i] > 0;
                _gAlertOn[i] = GraphToggle(344, "At", alertOn, "Turn the graph red from this value upwards.");
                _gAlert[i] = GraphNum(Math.Max(396, _gAlertOn[i].Right + 4), alerts[i]);
                _gAlert[i].Enabled = alertOn;
                Tip(_gAlert[i], "The graph goes red at or above this value.");

                int idx = i;   // capture for the closures below
                _gAuto[i].CheckedChanged += delegate
                {
                    _gMax[idx].Enabled = !_gAuto[idx].Checked;
                    OnChanged();
                };
                _gAlertOn[i].CheckedChanged += delegate
                {
                    _gAlert[idx].Enabled = _gAlertOn[idx].Checked;
                    OnChanged();
                };
                _y += 34;
            }
            Hint("What POWER counts and what it costs is on the Power page.");

            // The CPU graph's header: what it shows besides the usage.
            GroupHeader("CPU graph");
            _cpuClock = AddCheck("Clock speed", _working.CpuClock,
                "The speed the processor actually runs at, turbo included, as Windows measures it while "
                + "the processor works - not the base clock printed on the box.");
            _cpuLimitBadge = AddCheck("Badge when held back", _working.CpuLimitBadge,
                "An orange \"limited\" badge while the processor is held below its full performance.");
            Hint("Orange when Windows or the firmware caps a busy processor below 90 % of its full performance "
                + "for a few seconds - for heat, a power limit, a power plan - or when its fastest cores run "
                + "under their base clock for half a minute at full load on mains. Grey when the cap is your "
                + "own choice: energy saver, or running on battery.", 3);
            Hint("A processor that slows itself down at its own power limit while staying above its base "
                + "clock shows no badge; the POWER graph lying flat at its limit shows that.", 2);
        }

        // POWER: what counts towards the total, and the running cost. The graph's colour, scale and alert
        // are on the Graphs page with the others.
        private void BuildPower()
        {
            GroupHeader("What counts");
            Hint("Watts as the hardware measures them, with no driver or administrator rights. The section "
                + "stays hidden when this PC has none of them.", 2);
            _powerCpu = AddCheck("Processor", _working.PowerCpu,
                "The processor package from its own energy meter, its integrated graphics included (shown "
                + "as GPU). Intel processors have it; AMD and ARM ones mostly do not show it to Windows.");
            _powerGpu = AddCheck("Graphics card", _working.PowerGpu,
                "What an NVIDIA or AMD graphics card reports through its driver: the whole card.");
            _powerBattery = AddCheck("Whole PC on battery", _working.PowerBattery,
                "While a laptop runs on battery, the battery's drain is the whole computer's draw - screen "
                + "included - and the total shows that instead.");

            // The estimate sits beside the price: it decides whether the cost is the whole PC's or only the
            // chips', and that is where the question comes up.
            GroupHeader("Running cost");
            bool on = _working.PowerCostOn;
            _priceOn = AddCheck("Show the running cost", on,
                "A line under the graph with what the power costs per hour, today and this month.");
            _price = AddDecimal("Price per kWh", _working.PowerPrice, 3, (double)Settings.MaxPowerPrice,
                "What a kilowatt-hour costs you, in the currency below.");
            _price.Enabled = on;
            _priceOn.CheckedChanged += delegate { _price.Enabled = _priceOn.Checked; };
            _powerRest = AddNum("Rest of the PC (W)", 0, Settings.MaxPowerRestW, _working.PowerRestW,
                "Your estimate for what no meter sees: board, memory, drives, fans, power supply losses, the "
                + "monitor. Added to the graph's total too, which then shows as approximate.");
            Hint("Typically 40-70\u00A0W for a desktop with its monitor, 5-10\u00A0W for a laptop. Without it "
                + "the graph and the cost are only what is measured, and say so: CPU 13 + GPU 8 = 21\u00A0W.", 2);
            string region = PowerText.RegionCurrency();
            _currency = AddText("Currency", string.IsNullOrEmpty(_working.PowerCurrency) ? region : _working.PowerCurrency,
                Settings.MaxCurrencyChars, "Shown with the amounts. Starts as the currency of your Windows region.");
            _costHour = AddCheck("Per hour", _working.PowerCostHour, "What an hour costs at the present draw.");
            _costDay = AddCheck("Today", _working.PowerCostDay, "Since midnight.");
            _costMonth = AddCheck("This month", _working.PowerCostMonth, "Since the 1st.");
            Hint("Counted only while LoadView runs with the cost switched on. With an estimate it is the whole "
                + "PC - measured on battery, estimated on mains; without one the processor and graphics, on "
                + "battery too. Charging is not counted. Kept in energy.ini next to the settings, so a restart "
                + "does not lose it.", 3);
        }

        // What the history keeps, how long, and where it is - with the one way to get rid of it.
        private void BuildHistory()
        {
            GroupHeader("History");
            Hint("LoadView keeps a log of what the graphs show - each minute's average and peak, and which apps were "
                + "busiest - so you can look back at what happened while you were not watching. Click a graph, or "
                + "choose History... in the right-click menu.", 3);
            _historyOn = AddCheck("Record history", _working.HistoryOn,
                "Keep a history of the readings while LoadView runs. Unticked, nothing more is added; what is "
                + "kept stays until you delete it.");
            string[] days = new string[Settings.HistoryDayChoices.Length];
            int sel = 0;
            for (int i = 0; i < days.Length; i++)
            {
                days[i] = Lang.F("{0} days", Settings.HistoryDayChoices[i]);
                if (Settings.HistoryDayChoices[i] == _working.HistoryDays) sel = i;
            }
            _historyDays = AddRawChoice("Keep", days, sel,
                "How far back the history reaches. The last week is kept minute by minute, the rest in quarter "
                + "hours. Shortening it deletes what is older, once you click OK.");
            _historyClick = AddCheck("Open with a click", _working.HistoryClick,
                "A click on a graph opens its history - also while the overlay is locked or docked, which only "
                + "keeps it from moving. History... in the right-click menu always does.");
            _historyOn.CheckedChanged += delegate { HistoryRowsEnabled(); };

            GroupHeader("What is recorded");
            _historyItems = new CheckedListBox();
            _historyItems.BackColor = FieldBg;
            _historyItems.ForeColor = Ink;
            _historyItems.BorderStyle = BorderStyle.FixedSingle;
            _historyItems.IntegralHeight = false;
            _historyItems.CheckOnClick = true;
            _panel.Controls.Add(_historyItems);   // first, so ItemHeight is measured in the page's font
            foreach (string k in HistoryCh.AllItems)
            {
                int idx = _historyItems.Items.Add(new HistoryItem(k));
                _historyItems.SetItemChecked(idx, _working.HistoryItems.Contains(k));
            }
            _historyItems.ItemCheck += delegate { BeginInvoke(new MethodInvoker(OnChanged)); };
            _historyItems.SetBounds(LabelX, _y, 300, _historyItems.Items.Count * _historyItems.ItemHeight + 6);
            Tip(_historyItems, "Only what is ticked is recorded from now on; what is already kept stays.");
            _y += _historyItems.Height + 8;
            Hint("Busiest apps: the name of the app that used the most CPU, memory and disk in each minute, kept as "
                + "long as the rest of the history. Stored only on this PC, in your Windows profile; administrators "
                + "of this PC can read it. Untick to keep only the numbers.", 3);
            Hint("POWER is recorded while it is shown, on the overlay or the taskbar meter: otherwise it is not read "
                + "at all.", 2);

            GroupHeader("Stored");
            _historyFile = RawHint(HistoryFileText(), 2);
            _historyFile.ForeColor = Ink;
            // Only when something is wrong: batches that keep failing, a clock set back.
            string status = HistoryStatus != null ? HistoryStatus() : null;
            if (status != null)
            {
                _historyStatus = RawHint(status, LinesFor(status));
                _historyStatus.ForeColor = Theme.Alert;
            }
            Hint("Only on this PC; nothing is sent anywhere. Written every minute and when LoadView closes. While "
                + "LoadView is closed or the PC is asleep there is nothing to record: the graph shows a gap.", 2);
            _historyDelete = new Button();
            _historyDelete.Text = Lang.T("Delete history");
            _historyDelete.SetBounds(LabelX, _y, Math.Max(160, TextRenderer.MeasureText(_historyDelete.Text, Font).Width + 24), 30);
            StyleButton(_historyDelete);
            Tip(_historyDelete, "Deletes everything recorded so far, at once (Cancel does not bring it back).");
            _historyDelete.Click += delegate { DeleteHistory(); };
            _panel.Controls.Add(_historyDelete);
            _y += 40;
            HistoryRowsEnabled();
        }

        private void HistoryRowsEnabled()
        {
            if (_historyOn == null) return;
            bool on = _historyOn.Checked;
            _historyDays.Enabled = on;
            _historyClick.Enabled = on;
            _historyItems.Enabled = on;
        }

        // Where the history is and how much room it takes, said without the user's name in it.
        private static string HistoryFileText()
        {
            string where = HistoryStore.DirOverride == null ? @"%LOCALAPPDATA%\LoadView\history.bin" : HistoryStore.DefaultPath();
            long size = 0;
            try { size = HistoryDisk.Current.Length(HistoryStore.DefaultPath()); }
            catch { }
            return size > 0
                ? Lang.F("{0} - {1:0.0} MB", where, size / (1024.0 * 1024.0))
                : Lang.F("{0} - not there yet: the first part is written a minute after Record history is switched on.", where);
        }

        // OK with fewer days kept than before: what is older goes at the next write, so it is asked about
        // first (with a history there to lose). No stays in the dialog.
        private bool ShorterHistoryAgreed()
        {
            int now = _working.HistoryDays;
            if (now >= _historyDaysBefore) return true;
            if (!HistoryDisk.Current.Exists(HistoryStore.DefaultPath())) return true;
            return AskYesNo(Lang.F("Keeping the history for {0} days instead of {1} deletes what is older than {0} days. Go ahead?",
                now, _historyDaysBefore));
        }

        // A yes/no question about losing something, No the default.
        private bool AskYesNo(string q)
        {
            if (Ask != null) return Ask(q);
            return MessageBox.Show(this, q, "LoadView", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void DeleteHistory()
        {
            if (HistoryDelete == null) return;
            if (!AskYesNo(Lang.T("Delete the whole history? This cannot be undone."))) return;
            bool ok = HistoryDelete();
            if (_historyFile != null && !_historyFile.IsDisposed)
            {
                _historyFile.Text = ok ? HistoryFileText() : Lang.T("The history could not be deleted: another program has the file open.");
                _historyFile.ForeColor = ok ? Ink : Theme.Alert;
            }
        }

        private sealed class HistoryItem
        {
            public readonly string Key;
            public HistoryItem(string key) { Key = key; }
            public override string ToString() { return HistoryCh.DisplayName(Key); }
        }

        private Button GraphColor(int x, Color c)
        {
            Button b = new Button();
            b.SetBounds(x, _y, 38, 26);
            b.BackColor = c;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.Click += delegate { if (PickColor(b)) OnChanged(); };
            _panel.Controls.Add(b);
            return b;
        }

        private CheckBox GraphToggle(int x, string text, bool val, string tip)
        {
            CheckBox c = new CheckBox();
            c.Text = Lang.T(text);
            c.Checked = val;
            c.ForeColor = Ink;
            c.FlatStyle = FlatStyle.Flat;
            // Measured, not guessed from the character count: "Dès" is three letters and still wider
            // than the box that "At" got. The box glyph and its gap take about 20 px.
            c.SetBounds(x, _y + 3, Math.Max(44, TextRenderer.MeasureText(c.Text, Font).Width + 20), 22);
            Tip(c, tip);
            _panel.Controls.Add(c);
            return c;
        }

        private void BuildClockDate()
        {
            GroupHeader("Clock");
            _seconds = AddCheck("Show seconds", _working.ShowSeconds, "Show HH:mm:ss instead of HH:mm.");
            _clockSize = AddNum("Size (pt)", (int)Settings.MinBigPt, (int)Settings.MaxBigPt, (int)_working.ClockSize,
                "Text size of the big clock.");
            _clockColor = AddColor("Colour", _working.ClockColor);

            GroupHeader("Date");
            _dateSize = AddNum("Size (pt)", (int)Settings.MinBigPt, (int)Settings.MaxBigPt, (int)_working.DateSize,
                "Text size of the date line.");
            _dateColor = AddColor("Colour", _working.DateColor);
            _dateBold = AddCheck("Bold", _working.DateBold, "Draw the date in bold.");

            GroupHeader("Weekday");
            _daySize = AddNum("Size (pt)", (int)Settings.MinBigPt, (int)Settings.MaxBigPt, (int)_working.DaySize,
                "Text size of the weekday line.");
            _dayColor = AddColor("Colour", _working.DayColor);
            _dayBold = AddCheck("Bold", _working.DayBold, "Draw the weekday in bold.");
            _dayLang = AddChoice("Language",
                new string[] { "Windows regional format", "Same as the interface", "English", "Čeština",
                               "Español", "Deutsch", "Français", "Italiano" },
                (int)_working.DayLanguage,
                "The language of the weekday name. The date itself is always shown as dd.MM.yyyy.");
        }

        private void BuildDrivesProcesses()
        {
            GroupHeader("Drives");
            _driveH = AddNum("Row height (px)", Settings.MinDriveRow, Settings.MaxDriveRow, _working.DriveRowHeight,
                "Height of each drive row, including its usage bar.");
            _driveLblSize = AddNum("Label size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt,
                (int)_working.DriveLabelSize, "Text size of the drive labels.");
            _driveLblBold = AddCheck("Label bold", _working.DriveLabelBold, "Draw the drive labels in bold.");
            _diskHealth = AddChoice("Drive health", new string[] { "Off", "Only when there is a problem", "Always" },
                (int)_working.DiskHealthLines,
                "A line under the drives for each drive that reports its health: wear, data written, hours in use. "
                + "Hover over it, or over the drive's temperature tile, for everything the drive says. Off: nothing is "
                + "read for the overlay.");
            Hint("Read from the drive itself, without administrator rights, at start and then every 15 minutes, for "
                + "the drives that have a temperature tile: NVMe drives, and SATA drives whose driver passes it on. "
                + "Wear is the maker's estimate of the rated endurance used; 100 % means that is reached, not that "
                + "the drive fails. Orange from 90 % wear; red when the drive reports a fault or its error count rose "
                + "in the last week.");
            RawHint(DiskHealthNowText(), 1);

            GroupHeader("Process lists");
            _topRows = AddNum("Processes shown", 1, ProcessSampler.MaxRows, _working.TopRows,
                "How many processes each list shows: TOP CPU, RAM, GPU, VRAM, disk and network.");
            _listSize = AddNum("Text size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt,
                (int)_working.ListSize, "Text size of the top-process lists.");
            _byApp = AddCheck("Group by app", _working.GroupByApp,
                "Count helper processes under the app that started them, and show apps by their own names.");
            _windowsAsOne = AddCheck("Windows as one line", _working.WindowsAsOne,
                "In TOP RAM and TOP VRAM, add up Windows' own background processes into one line.");
            Hint("Teams, Outlook, OneDrive and many other apps draw their windows with helpers all called "
                + "msedgewebview2; by app, each helper counts under its own app. Windows as one line is for the "
                + "memory lists only - in TOP CPU and TOP DISK it matters which part of Windows is busy - and "
                + "Explorer, Defender, Edge and any part of Windows grown large keep their own lines.");
            Hint("TOP DISK counts what each program reads and writes, files served from the cache included, "
                + "so it can run higher than the DISK graph.");
            Hint("TOP VRAM (under Sections) lists the apps holding the most graphics memory: the memory set "
                + "aside for the graphics (dedicated) or, where there is none, the part of the main memory they "
                + "use (shared).");
            _ramVerdict = AddCheck("Is the RAM enough?", _working.ShowRamVerdict,
                "Beside TOP RAM's heading: enough, or tight. Hover over the heading or the MEM graph for the reason.");
            Hint("Tight only when, in the last hour, Windows had to read memory back from disk in at least three "
                + "minutes, less than 5% of the memory was free for ten minutes, or programs claimed 90% of the "
                + "RAM and page file. Full memory alone is fine: Windows keeps spare memory busy as cache.");

            // The same switch as "Top network" under Sections, here with what it takes.
            GroupHeader("TOP NET");
            _topNet = SectionSwitch(Settings.SecTopNet, AddCheck("Show TOP NET", _working.ShowTopNet,
                "The programs using the network most, the way Resource Monitor shows it."));
            Hint("Windows tells which program uses the network only to programs with administrator rights. "
                + "So TOP NET asks for administrator permission once (and again after each update) to set up "
                + "a small helper that runs with system rights while LoadView is open. LoadView itself keeps "
                + "running without them.");
            Hint("The helper counts only the bytes each program sends and receives: no addresses, no content. "
                + "Off stops it.");
            if (_working.ShowTopNet) HelperTroubleRow();
        }

        // ---------- rows that fold away ----------
        //
        // A row that says something only some of the time - a remark that applies to one choice, the
        // answer to a test - should not leave a gap while it says nothing. Such a row is built at its
        // full height like any other, and Reflow then gives it the height of what it shows - none while
        // it shows nothing - moving everything built below it on its page up or down by the
        // difference. A page is built once per dialog (or language), so rows that change while it is
        // open cannot be left to the build.
        private sealed class FlexRow
        {
            public Label Label;
            public Panel Page;
            public int Top, Room;   // where it was built, and the room it was given there
            public bool Shown;
        }

        private void Foldable(Label l, int top)
        {
            FlexRow r = new FlexRow();
            r.Label = l; r.Page = _panel; r.Top = top; r.Room = _y - top;
            _flexRows.Add(r);
        }

        private void ShowRow(Label l, bool shown)
        {
            foreach (FlexRow r in _flexRows) if (r.Label == l) r.Shown = shown;
        }

        private void Reflow()
        {
            if (_flexRows.Count == 0) return;
            int line = TextRenderer.MeasureText("Ag", Font).Height;
            Dictionary<FlexRow, int> change = new Dictionary<FlexRow, int>();
            List<Panel> pages = new List<Panel>();
            foreach (FlexRow r in _flexRows)
            {
                if (r.Label.IsDisposed || r.Page.IsDisposed) continue;
                if (!pages.Contains(r.Page)) pages.Add(r.Page);
                int used = 0;
                if (r.Shown)
                {
                    // As Hint measures it: wrapped at the row's width, a line at least.
                    int h = Math.Max(line, TextRenderer.MeasureText(r.Label.Text, r.Label.Font,
                        new Size(r.Label.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
                    r.Label.Height = h + 2;
                    used = Math.Max(26, h + 8);
                }
                r.Label.Visible = r.Shown;
                change[r] = used - r.Room;
            }
            foreach (Panel page in pages)
            {
                page.SuspendLayout();
                // Scrolled down, a control's Top counts from what is in view, not from the page's top.
                int scroll = page.AutoScrollPosition.Y;
                foreach (Control c in page.Controls)
                {
                    int built;
                    if (!_builtTop.TryGetValue(c, out built)) continue;
                    int shift = 0;
                    foreach (KeyValuePair<FlexRow, int> d in change)
                        if (d.Key.Page == page && d.Key.Top < built) shift += d.Value;
                    if (c.Top != built + shift + scroll) c.Top = built + shift + scroll;
                }
                page.ResumeLayout(true);
            }
        }

        // Why the helper is not running, and Try again - while it is in trouble as the page is built.
        // (The overlay says the same live, under the temperature tiles, in TOP NET and in its menu.)
        private void HelperTroubleRow()
        {
            HelperTrouble t = HelperLink.Trouble;
            if (t == HelperTrouble.None) return;
            string text = HelperLink.Text(t, HelperLink.Detail);
            string advice = HelperLink.Advice(t);
            if (advice.Length > 0) text += " " + advice;
            Label note = RawHint(text, 1);
            note.ForeColor = Theme.Alert;
            Button again = new Button();
            again.Text = Lang.T("Try again");
            again.SetBounds(LabelX, _y, Math.Max(140, TextRenderer.MeasureText(again.Text, Font).Width + 24), 30);
            StyleButton(again);
            Tip(again, "Starts the helper once more. If it needs its setup again, LoadView offers it once Settings closes.");
            again.Click += delegate
            {
                HelperLink.SetupWaits = false;
                HelperLink.RequestTryAgain();
                again.Enabled = false;
                note.ForeColor = Dim;
                // Its setup cannot run with Settings open: said, rather than "starting" with nothing happening.
                if (HelperLink.SetupWaits)
                {
                    note.Text = Lang.T("The helper needs its setup again: it is offered as soon as Settings closes - click OK.");
                    note.ForeColor = Ink;
                    if (_ok != null) _ok.Focus();
                }
                else note.Text = Lang.T("Starting the helper again…");
            };
            _panel.Controls.Add(again);
            _y += 40;
        }

        // Which drives reported their health at the overlay's last reading, and what they said - so that the
        // figures are found here too without a line on the overlay, and so that a computer whose drives say
        // nothing answers "why is there no line?".
        internal static string DiskHealthNowText()
        {
            DiskHealthReading[] now = DiskHealth.Latest;
            if (now == null) return Lang.T("Not read yet: it is read while this or a drive health notification is on.");
            if (now.Length == 0) return Lang.T("None of the drives with a temperature tile reports its health to LoadView.");
            List<string> lines = new List<string>();
            lines.Add(Lang.T("Reporting their health now:"));
            foreach (DiskHealthReading r in now)
                lines.Add(Lang.F("{0}: {1}", DiskHealth.Name(r), DiskHealth.Summary(r, 0)));
            return string.Join("\n", lines.ToArray());
        }

        // A section's own switch on its page, kept in step with its row under Sections.
        private CheckBox SectionSwitch(string key, CheckBox box)
        {
            _sectionSwitches[key] = box;
            box.CheckedChanged += delegate { SwitchToSections(key, box); };
            return box;
        }

        private void SwitchToSections(string key, CheckBox box)
        {
            if (_syncingSections || _order == null) return;
            _syncingSections = true;
            try
            {
                for (int i = 0; i < _order.Items.Count; i++)
                    if (((SecItem)_order.Items[i]).Key == key && _order.GetItemChecked(i) != box.Checked)
                        _order.SetItemChecked(i, box.Checked);
            }
            finally { _syncingSections = false; }
        }

        // Runs after the list has applied the click (ItemCheck fires before it does).
        private void SectionsToSwitches()
        {
            if (_syncingSections || _order == null) return;
            for (int i = 0; i < _order.Items.Count; i++)
            {
                CheckBox box;
                if (!_sectionSwitches.TryGetValue(((SecItem)_order.Items[i]).Key, out box) || box.IsDisposed) continue;
                bool on = _order.GetItemChecked(i);
                if (box.Checked == on) continue;
                _syncingSections = true;
                try { box.Checked = on; }
                finally { _syncingSections = false; }
            }
        }

        private void BuildNetwork()
        {
            GroupHeader("Network");
            _netUnit = AddChoice("Units", new string[] { "MB/s  (bytes)", "Mbps  (bits)" },
                _working.NetUnitBytes ? 0 : 1,
                "Bytes is what file managers show; bits is what internet plans are sold in.");
            _netTotalsSize = AddNum("Totals text size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt,
                (int)_working.NetTotalsSize, "Text size of the session download/upload totals.");
            Hint("The NET graph's two colours are on the Graphs page, with its scale.");

            GroupHeader("IP addresses");
            _ipSize = AddNum("Text size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt,
                (int)_working.IpSize, "Text size of the LAN / WAN lines.");
            _ipLanSec = AddNum("LAN refresh (s)", 2, 3600, _working.IpLanRefreshSec,
                "How often the local IP is re-read. Cheap: no network traffic.");
            _extIp = AddCheck("Show public (WAN) IP", _working.ExternalIpEnabled,
                "Look up your public IP over HTTPS (api.ipify.org). Off = no IP lookups at all.");
            _ipWanSec = AddNum("WAN refresh (s)", 30, 86400, _working.IpWanRefreshSec,
                "How often the public IP is looked up. \"Refresh WAN now\" in the menu does it on demand.");
            _showWanCountry = AddCheck("Show country", _working.ShowWanCountry,
                "Show the country of your public IP beneath it (one extra online lookup, ipwho.is).");
            _showWanFlag = AddCheck("Show flag", _working.ShowWanFlag,
                "Show the country's flag next to it (downloads a small image from flagcdn.com once).");

            BuildDataUsage();
        }

        // The DATA section's options. Its notification is on the Notifications page, with the others.
        private void BuildDataUsage()
        {
            GroupHeader("Data usage");
            Hint("The DATA section (switch it on under Sections) shows how much data this computer has used in "
                + "the billing period, against your plan's limit if it has one, and which apps used it.", 2);
            _dataDay = AddNum("Period starts on day", DataPeriods.MinDay, DataPeriods.MaxDay, _working.DataStartDay,
                "The day of the month your plan's data starts again. Up to the 28th, which every month has; "
                + "1 is the calendar month.");

            // A tick and a number, like the graphs' red alert: unticked is no limit.
            string capTip = "Your plan's data for the period. The bar under the figure turns amber at 80% and red at the limit.";
            RowLabel("Data limit");
            bool capOn = _working.DataCapGb > 0;
            _dataCapOn = new CheckBox();
            _dataCapOn.Checked = capOn;
            _dataCapOn.ForeColor = Ink;
            _dataCapOn.FlatStyle = FlatStyle.Flat;
            _dataCapOn.SetBounds(CtrlX, _y + 1, 22, 22);
            Tip(_dataCapOn, capTip);
            _panel.Controls.Add(_dataCapOn);
            _dataCap = new NumericUpDown();
            _dataCap.DecimalPlaces = 1;
            _dataCap.Minimum = (decimal)Settings.MinDataCapGb;
            _dataCap.Maximum = (decimal)Settings.MaxDataCapGb;
            _dataCap.Increment = 1;
            _dataCap.Value = (decimal)Math.Max(Settings.MinDataCapGb, Math.Min(Settings.MaxDataCapGb, capOn ? _working.DataCapGb : 10.0));
            _dataCap.BackColor = FieldBg; _dataCap.ForeColor = Ink; _dataCap.BorderStyle = BorderStyle.FixedSingle;
            _dataCap.SetBounds(CtrlX + 26, _y, 90, 24);
            _dataCap.Enabled = capOn;
            _dataCap.ValueChanged += delegate { OnChanged(); };
            Tip(_dataCap, capTip);
            _panel.Controls.Add(_dataCap);
            RawLabel(_dataCap.Right + 6, _y + 3, TextRenderer.MeasureText("GB", Font).Width + 8, "GB", Dim);
            _dataCapOn.CheckedChanged += delegate
            {
                _dataCap.Enabled = _dataCapOn.Checked;
                UpdateDataNeeds();
                OnChanged();
            };
            _y += 30;

            _dataCount = AddChoice("Count", new string[] { "All connections", "Metered connections only" },
                _working.DataMeteredOnly ? 1 : 0,
                "Metered: the connections Windows treats as metered - a phone's hotspot, a mobile connection, or "
                + "any network you set as metered in the Windows settings for that network.");
            _dataApps = AddNum("Apps shown", 0, Settings.MaxDataApps, _working.DataApps,
                "How many of the apps that used the most data this period to list. 0 = none.");
            _dataToday = AddCheck("Show today", _working.DataToday, "The data used since midnight, under the period's.");
            _dataProjection = AddCheck("Show the projection", _working.DataProjection,
                "Where the period is heading if the rest of it goes like the days so far: \"on track for 560 GB\". "
                + "From the third day of the period; amber when that is over the limit.");
            _dataLast = AddCheck("Show the last period", _working.DataLast, "The whole of the period before this one.");
            _dataSize = AddNum("Text size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt, (int)_working.DataSize,
                "Text size of the DATA section.");
            Hint("Windows counts the data of every connection, also while LoadView is closed, and keeps about two "
                + "months of it. LoadView reads those figures - only reads them - when it starts, when the computer joins "
                + "a network, and otherwise every few hours, and counts the time in between itself. Where Windows has no "
                + "figures, LoadView's own count is all there is.", 3);
            Hint("A VPN's traffic also goes through the real network adapter, so it is counted once, there.", 1);
        }

        // Connection quality: what is pinged and how often, what counts as bad, what else the section
        // shows, and the outage log.
        private void BuildConnection()
        {
            GroupHeader("Connection quality");
            Hint("Is it you or your provider? LoadView pings your router and a server on the internet in turn and "
                + "compares them: when the router answers and the internet does not, the problem is at the provider; "
                + "when the router does not answer either, it is at home.", 3);
            SectionSwitch(Settings.SecConn, AddCheck("Show the section", _working.ShowConn,
                "The same switch as Connection under Sections. Off, nothing is pinged - unless the taskbar meter "
                + "shows the ping."));
            _connTarget = AddText("Internet target", _working.ConnTarget,
                "An IP address or a host name that answers pings. 1.1.1.1 is Cloudflare's public DNS server, made to "
                + "be reachable from everywhere. The router is found by itself.");
            _connInterval = AddNum("Ping every (s)", ConnectionMonitor.MinIntervalSec, ConnectionMonitor.MaxIntervalSec,
                _working.ConnIntervalSec, "How often the internet target is pinged. The router, on your own network, every "
                + "2 s (or as often as this, if that is shorter).");
            Hint("What is sent: Windows' own ping (32 bytes, as ping.exe sends) to the internet target every 5 s at the "
                + "default - about 2 MB a day of your connection - and to the router every 2 s, on your own network. On a "
                + "metered connection or with battery saver on, at most every 10 s; a target that never answers, once a "
                + "minute. No administrator rights; nothing at all while the section and the meter's PING are both off.", 4);
            _connSize = AddNum("Text size (pt)", (int)Settings.MinSmallPt, (int)Settings.MaxSmallPt, (int)_working.ConnSize,
                "Text size of the section's lines.");

            GroupHeader("Red when");
            _connRedMs = AddNum("Ping over (ms)", Settings.MinConnRedMs, Settings.MaxConnRedMs, _working.ConnRedMs,
                "The internet's latest ping turns red above this.");
            _connRedLoss = AddNum("Loss over (%)", Settings.MinConnLossPct, Settings.MaxConnLossPct, _working.ConnRedLossPct,
                "The share of the last 60 pings that got no reply.");
            Hint("100 ms and 2 % are where a video call or an online game starts to suffer. The router's ping is never "
                + "red for being slow: many routers answer pings to themselves last, after everything they pass on.", 2);

            GroupHeader("Also show");
            _connLink = AddCheck("Link details", _working.ConnLink,
                "The link to the router: the Wi-Fi standard, band, signal and speed, or the Ethernet speed. Asked of "
                + "Windows every 10 s.");
            // Only where it explains something missing: Windows refused part of the Wi-Fi details.
            if (ConnectionMonitor.WifiDenied)
                Hint("Windows tells the Wi-Fi standard and band only to apps allowed to use the location (Settings › "
                    + "Privacy & security › Location). LoadView shows what it can read without it, and never the "
                    + "network's name.", 2);
            _connVpn = AddCheck("VPN badge", _working.ConnVpn,
                "VPN beside the heading while the internet traffic goes through a VPN rather than straight to the router.");

            GroupHeader("Outages");
            _connLog = AddCheck("Keep an outage log", _working.ConnLog,
                "Each outage - when it began and ended, and whether the router or the provider failed - for the "
                + "last 90 days. Shows today's outages in the section.");
            Button show = new Button();
            show.Text = Lang.T("Show outage log...");
            show.SetBounds(LabelX, _y, Math.Max(180, TextRenderer.MeasureText(show.Text, Font).Width + 24), 30);
            StyleButton(show);
            Tip(show, "The outages of the last 90 days, with Copy to clipboard - for a message to your provider.");
            show.Click += delegate { if (ShowOutages != null) ShowOutages(this); };
            _panel.Controls.Add(show);
            _y += 40;
            Hint("Sleep, the first seconds after waking up and a change of network do not count as outages. The log "
                + "is outages.txt in %APPDATA%\\LoadView.", 2);
        }

        private void BuildTemperatures()
        {
            // The page is taller than the dialog, so the order decides what needs scrolling to reach:
            // what to show, in what unit, what counts as hot and whether the CPU can be read at all,
            // then the sizes — cosmetics, and the only part shared with the Fans page.
            GroupHeader("Tiles");
            Hint("Check the components to show as tiles.  ▲ ▼ sets their order.");
            BuildTileList();

            GroupHeader("Display");
            _tempUnit = AddChoice("Units", new string[] { "°C  Celsius", "°F  Fahrenheit" },
                _working.TempFahrenheit ? 1 : 0, "Unit used for every temperature LoadView shows.");

            Hint("Disks need no driver; GPU works where the graphics driver reports it.");

            // The driver switch comes before the thresholds because it decides whether there is a CPU
            // reading at all, while a threshold only changes the colour of one. The page is longer than
            // it is tall either way, so what ends up below the fold should be the refinement.
            GroupHeader("Accurate CPU temperature");
            _accurateDriver = AddCheck("Use the sensor driver", _working.AccurateCpuTempDriver,
                "Reads the true CPU core temperature. On first enable it installs the free, signed "
                + "PawnIO driver (one administrator prompt, and one again after each LoadView update) and "
                + "works even with Windows Memory Integrity on. Otherwise it starts silently. Off = no driver.");
            Hint("Without it the CPU temperature stays blank on most laptops.");
            if (_working.AccurateCpuTempDriver) HelperTroubleRow();

            // Here for the same reason: it decides whether a sleeping GPU has a reading at all. Only on
            // a machine with two graphics chips - with one, it is the one the screen runs on and it
            // never sleeps - or while it is switched on, so that it can always be switched off again.
            if (_working.ReadSleepingGpu || HasTwoGpus())
            {
                GroupHeader("Sleeping graphics card");
                _wakeGpu = AddCheck("Wake it to read it", _working.ReadSleepingGpu,
                    "Reads the graphics card every few seconds even while it is switched off. That switches it "
                    + "back on and keeps it on, which drains a laptop's battery several times faster. "
                    + "Off = leave it asleep.");
                Hint("Laptops with two graphics chips switch the faster one off while nothing needs it. "
                    + "LoadView leaves it asleep and reads it again when it wakes; meanwhile the GPU tile shows "
                    + "the other chip, or a moon when that one has no temperature.");
            }

            // One threshold per component kind, not one for everything: 70 °C is an ordinary CPU and a
            // worrying disk, so a single number was always wrong for something. The value is stored in
            // °C whatever the display unit, and the equivalent is shown live rather than converted back
            // and forth (which would drift a degree with every switch).
            GroupHeader("Highlight when hot");

            for (int i = 0; i < HotClasses.Length; i++)
            {
                SensorClass cls = HotClasses[i];
                double val = _working.HotFor(cls);
                bool on = val > 0;

                RowLabel(HotNames[i]);
                _tempHotOn[i] = GraphToggle(CtrlX, "At", on, HotTips[i]);
                // After the checkbox, however wide its translated label made it.
                _tempHot[i] = GraphNum(Math.Max(CtrlX + 48, _tempHotOn[i].Right + 4), on ? val : Settings.HotDefault(cls));
                _tempHot[i].Minimum = (decimal)Settings.MinHotC;
                _tempHot[i].Maximum = (decimal)Settings.MaxHotC;
                _tempHot[i].Enabled = on;
                Tip(_tempHot[i], "Degrees Celsius, whichever unit is displayed.");
                _tempHotEquiv[i] = Label(_tempHot[i].Right + 10, _y + 3, 80, "", Dim);

                int idx = i;   // capture for the closures
                _tempHotOn[i].CheckedChanged += delegate
                {
                    _tempHot[idx].Enabled = _tempHotOn[idx].Checked;
                    OnChanged();
                };
                _tempHot[i].ValueChanged += delegate { UpdateHotEquivalent(); };
                _y += 30;
            }
            _tempUnit.SelectedIndexChanged += delegate { UpdateHotEquivalent(); };
            UpdateHotEquivalent();

            GroupHeader("Tile appearance");
            Hint("Shared with the Fans and Batteries pages, so the sections match.");
            _tileH = AddNum("Tile size (px)", Settings.MinTilePx, Settings.MaxTilePx, _working.TileHeight,
                "Height of each tile; the width follows so they stay roughly square. Shared with Fans and Batteries.");
            _tileCols = AddNum("Tiles per row", 0, Settings.MaxTileColumns, _working.TileColumns,
                "0 = fit as many as the window width allows. Shared with Fans.");
            _tileLabel = AddNum("Label size (pt)", (int)Settings.MinTileLabelPt, (int)Settings.MaxTileLabelPt, (int)_working.TileLabelSize,
                "Text size of the tile labels. Shared with Fans and Batteries.");
            _tileValue = AddNum("Reading size (pt)", (int)Settings.MinTileValuePt, (int)Settings.MaxTileValuePt, (int)_working.TileValueSize,
                "Text size of the readings. Shared with Fans and Batteries.");
            _tilesFill = AddCheck("Fill the row", _working.TilesFill,
                "Stretch the tiles across the whole row instead of keeping them square. Shared with Fans.");
        }

        // Tests set this to see the sleeping-GPU group on a machine with one graphics chip.
        internal static bool? TwoGpusForTest;

        private static bool HasTwoGpus()
        {
            if (TwoGpusForTest.HasValue) return TwoGpusForTest.Value;
            try { return GpuDevices.CountWorking() >= 2; }
            catch (Exception ex) { Log.Write("GPU count", ex); return false; }
        }

        // The sensor set is only known at runtime, so the list is built from what is readable now,
        // with each entry showing its current value — that is the only way to tell two disks apart.
        // A sensor that is saved but not present right now stays listed and marked, so unplugging a
        // drive does not quietly discard the choice.
        private void BuildTileList()
        {
            if (_tilesNewBase)
            {
                _tilesNewBase = false;
                _tilesChosen = new List<string>(_working.TempTiles);
                _tilesShowAll = _tilesChosen.Count == 0;
                _tilesEdited = false;
            }
            _tiles = BuildSensorList(_working.TempTiles, SensorKind.Temperature, out _tilesEmptyHint);
        }

        // The temperature tiles the list says, as ListFrom reads it - all ticked is "everything" - with two
        // exceptions, both for a list that may have been made before every sensor could be listed (see
        // SensorsChanged). One nobody has changed gives back the choice it was made from, exactly. And while it
        // still waits for sensors (SensorsPending), all ticked means "everything" only if the choice was that
        // already: a sensor not listed yet was never ticked, and must not become chosen by it.
        private List<string> TileChoice()
        {
            if (_tiles == null || _tiles.IsDisposed || !_tilesEdited) return new List<string>(_tilesChosen);
            List<string> ids = ListFrom(_tiles);
            if (ids.Count == 0 && !_tilesShowAll && SensorsPending)
                for (int i = 0; i < _tiles.Items.Count; i++) ids.Add(((TileItem)_tiles.Items[i]).Id);
            return ids;
        }

        // The overlay was not reading some of the temperatures when the dialog opened, and now has them (see
        // OverlayForm.SensorsRead): the list is made again as it would have been, keeping the order and the
        // ticks it has. A sensor found only now goes at the end - ticked only when the choice the list was made
        // from is "everything" (empty), as BuildSensorList ticks it, and never because the others happen to be
        // - so the list says what it would have said had every sensor been there when the dialog opened.
        internal void SensorsChanged()
        {
            CheckedListBox box = _tiles;
            if (IsDisposed || box == null || box.IsDisposed || _sensors == null) return;
            SensorReading[] found = _sensors();
            List<string> ids = new List<string>();
            List<bool> ticks = new List<bool>();
            for (int i = 0; i < box.Items.Count; i++)
            {
                ids.Add(((TileItem)box.Items[i]).Id);
                ticks.Add(box.GetItemChecked(i));
            }
            for (int i = 0; i < found.Length; i++)
                if (found[i].Kind == SensorKind.Temperature && !ids.Contains(found[i].Id))
                {
                    ids.Add(found[i].Id);
                    ticks.Add(_tilesShowAll);
                }
            int sel = box.SelectedIndex, top = box.TopIndex;
            _listQuiet = true;
            box.BeginUpdate();
            try
            {
                box.Items.Clear();
                for (int k = 0; k < ids.Count; k++)
                {
                    SensorReading? match = null;
                    for (int i = 0; i < found.Length; i++) if (found[i].Id == ids[k]) { match = found[i]; break; }
                    box.Items.Add(new TileItem(ids[k], match), ticks[k]);
                }
                if (sel >= 0 && sel < box.Items.Count) box.SelectedIndex = sel;
                if (top >= 0 && top < box.Items.Count) box.TopIndex = top;
            }
            finally
            {
                box.EndUpdate();
                _listQuiet = false;
            }
            SensorsPending = false;
            // "Nothing readable" goes once something is, and takes its room with it (see Reflow).
            if (_tilesEmptyHint != null && !_tilesEmptyHint.IsDisposed)
            {
                ShowRow(_tilesEmptyHint, box.Items.Count == 0);
                Reflow();
            }
        }

        private CheckedListBox BuildSensorList(List<string> chosen, SensorKind kind, out Label emptyHint)
        {
            CheckedListBox box = new CheckedListBox();
            box.BackColor = FieldBg;
            box.ForeColor = Ink;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.IntegralHeight = false;
            box.CheckOnClick = true;
            box.SetBounds(LabelX, _y, 300, 108);

            SensorReading[] found = _sensors != null ? _sensors() : new SensorReading[0];
            List<string> order = new List<string>(chosen);
            // Anything discovered but not in the saved order goes on the end, so new hardware shows
            // up rather than staying invisible.
            for (int i = 0; i < found.Length; i++)
                if (found[i].Kind == kind && !order.Contains(found[i].Id))
                    order.Add(found[i].Id);

            bool showAll = chosen.Count == 0;
            foreach (string id in order)
            {
                SensorReading? match = null;
                for (int i = 0; i < found.Length; i++) if (found[i].Id == id) { match = found[i]; break; }
                int idx = box.Items.Add(new TileItem(id, match));
                box.SetItemChecked(idx, showAll || chosen.Contains(id));
            }
            box.ItemCheck += delegate
            {
                if (_listQuiet) return;
                if (box == _tiles) _tilesEdited = true;
                BeginInvoke(new MethodInvoker(OnChanged));
            };
            _panel.Controls.Add(box);

            Button up = SmallButton("▲", box.Right + 10, _y);
            up.Click += delegate { MoveInList(box, -1); };
            Tip(up, "Move the selected tile left");
            _panel.Controls.Add(up);
            Button down = SmallButton("▼", box.Right + 10, _y + 36);
            down.Click += delegate { MoveInList(box, 1); };
            Tip(down, "Move the selected tile right");
            _panel.Controls.Add(down);
            _y += box.Height + 4;

            // Say why the list is empty instead of showing a blank box.
            emptyHint = null;
            if (box.Items.Count == 0)
            {
                int top = _y;
                emptyHint = Hint(kind == SensorKind.Fan
                    ? "No fan speeds are readable right now."
                    : "No temperature sensors are readable right now.");
                // The temperature list can fill in while the dialog is open (see SensorsChanged), and then
                // this line folds away rather than leave a gap.
                if (kind == SensorKind.Temperature) { Foldable(emptyHint, top); ShowRow(emptyHint, true); }
            }
            _y += 4;
            return box;
        }

        private void MoveInList(CheckedListBox box, int delta)
        {
            int i = box.SelectedIndex;
            if (i < 0) return;
            int j = i + delta;
            if (j < 0 || j >= box.Items.Count) return;
            if (box == _tiles) _tilesEdited = true;
            object item = box.Items[i];
            bool chk = box.GetItemChecked(i);
            box.Items.RemoveAt(i);
            box.Items.Insert(j, item);
            box.SetItemChecked(j, chk);
            box.SelectedIndex = j;
            OnChanged();
        }

        // Read a checked list back into an ID list; all-ticked becomes empty, i.e. "show whatever is
        // there", so hardware added later appears by itself.
        private static List<string> ListFrom(CheckedListBox box)
        {
            List<string> ids = new List<string>();
            bool all = true;
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (box.GetItemChecked(i)) ids.Add(((TileItem)box.Items[i]).Id);
                else all = false;
            }
            return all ? new List<string>() : ids;
        }

        private sealed class TileItem
        {
            public readonly string Id;
            private readonly string _text;

            public TileItem(string id, string text) { Id = id; _text = text; }

            public TileItem(string id, SensorReading? found)
            {
                Id = id;
                if (found.HasValue)
                {
                    SensorReading r = found.Value;
                    _text = r.Label + "   " + (r.IsAsleep ? Lang.T("asleep")
                            : r.Value.ToString("0", CultureInfo.InvariantCulture) + (r.Kind == SensorKind.Fan ? " rpm" : " °C"))
                        + (string.IsNullOrEmpty(r.Detail) ? "" : "   (" + r.Detail + ")");
                }
                else _text = id + "   " + Lang.T("(not present)");
            }

            public override string ToString() { return _text; }
        }

        // Unticked stores 0, which is what "never highlight this" has always been written as, so the
        // number left in the box is remembered by the dialog and forgotten by the file.
        private double HotValue(int i)
        {
            if (_tempHotOn[i] == null || !_tempHotOn[i].Checked) return 0.0;
            return (double)_tempHot[i].Value;
        }

        private void UpdateHotEquivalent()
        {
            if (_tempUnit == null) return;
            for (int i = 0; i < _tempHotEquiv.Length; i++)
            {
                if (_tempHotEquiv[i] == null) continue;
                if (_tempUnit.SelectedIndex == 1)
                {
                    double f = (double)_tempHot[i].Value * 9.0 / 5.0 + 32.0;
                    _tempHotEquiv[i].Text = "= " + f.ToString("0") + " °F";
                }
                else _tempHotEquiv[i].Text = "";
            }
        }

        private void BuildBatteries()
        {
            GroupHeader("Tiles");
            Hint("Check the batteries to show.  ▲ ▼ sets their order.");
            _batteryList = BuildBatteryList(_working.BatteryTiles);
            _batteryLow = AddNum("Red at or below (%)", 0, Settings.MaxBatteryLow, _working.BatteryLowPct,
                "A battery turns red at this charge or below, unless it is on charge. 0 = never.");
            Hint("Tile and text sizes are shared with the Temperatures page. The taskbar meter can show "
                + "the same batteries as pies (Taskbar page).");

            GroupHeader("Where the readings come from");
            Hint("The computer's battery from Windows; Bluetooth headphones and other devices as Windows "
                + "shows them in Settings; Xbox controllers; and devices that report their battery the "
                + "standard USB or Bluetooth way. None of it needs administrator rights.", 3);
            _batteryLogi = AddCheck("Ask Logitech devices", _working.BatteryLogitech,
                "Logitech mice, keyboards and headsets - on a Unifying, Bolt or Lightspeed receiver, a "
                + "cable or Bluetooth - only report their battery when asked, in Logitech's own protocol "
                + "(HID++). LoadView asks every two minutes and only ever reads. Turn it off if it gets in "
                + "the way of Logitech's own software.");
            Hint("A ~ before the number: the device reports only a rough level (Xbox controllers, some "
                + "Logitech mice), shown as an approximate percentage.", 2);

            GroupHeader("Other makers (experimental)");
            Hint("Receivers and cables of Razer, SteelSeries, Corsair, HyperX, ASUS ROG and dozens of smaller "
                + "makers, PlayStation, Switch, 8BitDo and GameSir controllers, Sony, Samsung Galaxy Buds and "
                + "Nothing earbuds (each bud and the case), Apple's AirPods and Beats (their own switch below), and "
                + "an Android phone through Phone Link. Each speaks its own way; LoadView knows them from public "
                + "descriptions and has tried few on real hardware, so a reading may be missing or wrong.", 6);
            _batteryVendors = AddCheck("Ask these devices", _working.BatteryVendors,
                "Asks only devices LoadView recognises by their IDs, and only what their makers' apps ask to "
                + "show the battery - never anything that changes a setting or a mode. At most every two minutes "
                + "(earbuds every five). Turn it off if it gets in the way of a maker's own app.");
            // Apple's earbuds are not asked anything: they announce their battery to iPhones nearby, and
            // LoadView only listens - which is worth saying before anyone wonders. Off by default while it
            // has not been tried on real AirPods.
            _batteryApple = AddCheck("AirPods and Beats", _working.BatteryApple,
                "Experimental. Apple's earbuds tell their battery only to iPhones nearby, in a Bluetooth broadcast. "
                + "LoadView listens for it passively - nothing is sent, nothing connects - a few seconds a minute, "
                + "only while yours are connected to this PC and their tile is shown.");
            Hint("Experimental. Each bud and the case in steps of 10 %, from what AirPods and Beats broadcast for "
                + "iPhones, listened for passively a few seconds a minute while yours are connected. LoadView tries "
                + "to leave out other people's earbuds; with several pairs of the same model nearby it may show "
                + "nothing.", 3);
            Hint("Missing or wrong? Report a device shows what LoadView sees of it, for you to check and "
                + "send to the author by e-mail. Thank you!", 2);
            Button report = new Button();
            report.Text = Lang.T("Report a device...");
            report.SetBounds(LabelX, _y, Math.Max(180, TextRenderer.MeasureText(report.Text, Font).Width + 24), 30);
            StyleButton(report);
            Tip(report, "Opens a window with what LoadView sees of the device you pick. Nothing is sent until you send it.");
            report.Click += delegate
            {
                BatteryReading[] now = _batteryReadings != null ? _batteryReadings() : new BatteryReading[0];
                using (DeviceReportForm f = new DeviceReportForm(now)) f.ShowDialog(this);
            };
            _panel.Controls.Add(report);
            _y += 40;
        }

        // Who uses the microphone and the camera (see MicWatch). Off by default, and switched on here: the
        // same switch as the section's tick under Sections, which follow each other. The options read as
        // sentences, so they are ticks with their own words rather than a label and a box.
        private void BuildMicrophone()
        {
            GroupHeader("Microphone & camera");
            Hint("LoadView can show which app is using the microphone or the camera, and whether the microphone is "
                + "muted: MIC in red while it can be heard, CAM in red while the camera is on. The line is there only "
                + "while one of them is in use.", 3);
            // The same switch as the section's tick under Sections: they follow each other (see SectionSwitch).
            _micShow = SectionSwitch(Settings.SecMic, WideCheck("Show who is using the microphone and the camera", _working.ShowMic,
                "The section right under the clock. Off, LoadView does not look at either of them, unless the taskbar "
                + "meter or a notification asks it to. The same switch as Microphone & camera under Sections."));
            _micCamera = WideCheck("The camera too", _working.MicCamera,
                "Also show the apps using the camera, not only the microphone.");
            _micAlways = WideCheck("Always show whether the microphone is muted", _working.MicAlways,
                "Show the microphone's line even while no app uses it: muted or not muted. Off, it is only there "
                + "while an app listens.");
            _micClick = WideCheck("Click the microphone's line to mute or unmute it", _working.MicClickMute,
                "A click on the microphone's line mutes the microphone in Windows; another click unmutes it. Off, "
                + "a click on the overlay does what it always did.");
            Hint("Muted means muted in Windows. The mute button in Teams, Zoom and other apps is the app's own: the "
                + "app keeps taking the sound and only throws it away, so LoadView still shows it listening.", 3);

            GroupHeader("Apps that always listen");
            _micIgnoreAlways = WideCheck("Ignore apps that always listen (NVIDIA Broadcast, Krisp, ...)", _working.MicIgnoreAlways,
                "Apps that take the microphone (and some the camera) for as long as they run, to clean up or mix the "
                + "sound and pass it on: NVIDIA Broadcast, Krisp, Voicemeeter, SteelSeries Sonar, Elgato Wave Link, "
                + "Voicemod. The app that listens through them still shows.");
            RowLabel("Also ignore");
            _micIgnore = new TextBox();
            _micIgnore.BackColor = FieldBg;
            _micIgnore.ForeColor = Ink;
            _micIgnore.BorderStyle = BorderStyle.FixedSingle;
            _micIgnore.Text = _working.MicIgnore ?? "";
            _micIgnore.SetBounds(CtrlX, _y, 270, 24);
            _micIgnore.TextChanged += delegate { OnChanged(); };
            Tip(_micIgnore, "Their use of the microphone and the camera is neither shown nor told.");
            _panel.Controls.Add(_micIgnore);
            _y += 30;
            Hint("Exe names, separated by commas, as Task Manager's Details tab shows them: discord, obs64.", 2);

            GroupHeader("Where it comes from");
            Hint("Windows' audio engine tells LoadView which apps take the sound of a microphone, and whether it is "
                + "muted; Windows' camera service tells which apps stream from a camera. Where Windows still keeps its "
                + "record of who uses them - the one its own microphone icon by the clock comes from - LoadView reads "
                + "that too. Nothing is recorded, and nothing goes online.", 4);
            Hint("Show, hide or move the section under Sections. The taskbar meter can show the same (Taskbar page), "
                + "and the Notifications page can tell when an app starts using it.", 2);
        }

        // A tick with its own words, the width of the page.
        private CheckBox WideCheck(string text, bool val, string tip)
        {
            CheckBox c = new CheckBox();
            c.Text = Lang.T(text);
            c.Checked = val;
            c.ForeColor = Ink;
            c.FlatStyle = FlatStyle.Flat;
            c.UseMnemonic = false;
            c.SetBounds(LabelX, _y + 1, HintW, 22);
            c.CheckedChanged += delegate { OnChanged(); };
            Tip(c, tip);
            _panel.Controls.Add(c);
            _y += 28;
            return c;
        }

        // Like the temperature list, from the batteries found right now plus any saved but absent.
        private CheckedListBox BuildBatteryList(List<string> chosen)
        {
            CheckedListBox box = new CheckedListBox();
            box.BackColor = FieldBg;
            box.ForeColor = Ink;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.IntegralHeight = false;
            box.CheckOnClick = true;
            box.SetBounds(LabelX, _y, 300, 108);

            BatteryReading[] found = _batteryReadings != null ? _batteryReadings() : new BatteryReading[0];
            List<string> order = new List<string>(chosen);
            for (int i = 0; i < found.Length; i++)
                if (!order.Contains(found[i].Id)) order.Add(found[i].Id);

            bool showAll = chosen.Count == 0;
            foreach (string id in order)
            {
                string text = id + "   " + Lang.T("(not present)");
                for (int i = 0; i < found.Length; i++)
                {
                    if (found[i].Id != id) continue;
                    text = BatteryPanel.DisplayName(found[i]) + "   " + BatteryPanel.ValueText(found[i])
                        + "   (" + Lang.T(found[i].Source ?? "") + ")";
                    break;
                }
                int idx = box.Items.Add(new TileItem(id, text));
                box.SetItemChecked(idx, showAll || chosen.Contains(id));
            }
            box.ItemCheck += delegate { BeginInvoke(new MethodInvoker(OnChanged)); };
            _panel.Controls.Add(box);

            Button up = SmallButton("▲", box.Right + 10, _y);
            up.Click += delegate { MoveInList(box, -1); };
            Tip(up, "Move the selected tile left");
            _panel.Controls.Add(up);
            Button down = SmallButton("▼", box.Right + 10, _y + 36);
            down.Click += delegate { MoveInList(box, 1); };
            Tip(down, "Move the selected tile right");
            _panel.Controls.Add(down);
            _y += box.Height + 4;
            if (box.Items.Count == 0) Hint("No battery is readable right now.");
            _y += 4;
            return box;
        }

        private void BuildFans()
        {
            GroupHeader("Tiles");
            Hint("Check the fans to show.  ▲ ▼ sets their order.");
            _fans = BuildSensorList(_working.FanTiles, SensorKind.Fan, out _fansEmptyHint);
            Hint("Tile and text sizes are shared with the Temperatures page.");

            GroupHeader("Where fan speeds come from");
            Hint("Fan speeds live on the motherboard's controller chip, so they need the sensor driver "
                + "plus the switch below. Many laptops expose none even then; the section stays hidden "
                + "when there is nothing to show.");
            _wideSensors = AddCheck("Read chipset + fan sensors", _working.WideSensors,
                "Lets the reader probe the motherboard and its controller chip, which is what exposes "
                + "fan speeds and chipset temperatures. Needs the sensor driver from the Temperatures "
                + "page. Separate switch because this probes more of your hardware than a CPU "
                + "temperature does.");

            // Ticking this alone does nothing, because without the driver there is no privileged
            // reader to do the probing — and "I turned it on and still see no fans" is exactly the
            // confusion that deserves an answer in the window rather than in the README.
            _fansNeedDriver = Hint("", 2);
            UpdateFanHint();
            _wideSensors.CheckedChanged += delegate { UpdateFanHint(); };
            if (_accurateDriver != null) _accurateDriver.CheckedChanged += delegate { UpdateFanHint(); };
        }

        private void UpdateFanHint()
        {
            if (_fansNeedDriver == null || _wideSensors == null || _accurateDriver == null) return;
            bool blocked = _wideSensors.Checked && !_accurateDriver.Checked;
            _fansNeedDriver.Text = blocked
                ? Lang.T("Turn on the sensor driver under Temperatures, or this has nothing to read.")
                : "";
            _fansNeedDriver.ForeColor = blocked ? Theme.Alert : Dim;
        }

        // Each rule watches a reading another page already has. Its switch and its number live here, its
        // threshold where it always was: a temperature is too hot at its Highlight when hot value, so the
        // tile turning red and the notification never disagree.
        private void BuildNotifications()
        {
            // One column for the numbers, after the widest of the words that lead into them (as wide as
            // GraphToggle makes its tick), rather than each number right after its own word.
            _ruleNumX = CtrlX + 48;
            foreach (string lead in new string[] { "Below", "At", "For" })
                _ruleNumX = Math.Max(_ruleNumX,
                    CtrlX + Math.Max(44, TextRenderer.MeasureText(Lang.T(lead), Font).Width + 20) + 4);

            GroupHeader("Notifications");
            Hint("A Windows notification when something needs your attention. Each thing is told once, not "
                + "over and over, and none appears during a full-screen game or a presentation.", 2);
            _notifyOn = AddCheck("Show notifications", _working.NotifyOn,
                "Off: LoadView shows no notifications at all. The rules below keep their settings.");
            _notifyOn.CheckedChanged += delegate { UpdateRuleControls(); };

            Button test = new Button();
            test.Text = Lang.T("Send a test notification");
            test.SetBounds(LabelX, _y, Math.Max(200, TextRenderer.MeasureText(test.Text, Font).Width + 24), 30);
            StyleButton(test);
            Tip(test, "Shows one now: what they look like, and whether Windows lets them through.");
            test.Click += delegate
            {
                if (TestNotification == null) return;
                string result = TestNotification();
                if (_notifyTestResult == null || _notifyTestResult.IsDisposed) return;
                _notifyTestResult.Text = result ?? "";
                // Room for it only now that it says something, as much as it needs (see Reflow).
                ShowRow(_notifyTestResult, _notifyTestResult.Text.Length > 0);
                Reflow();
            };
            _panel.Controls.Add(test);
            _y += 36;
            // What the test says once clicked: built with room for the longest of it, then folded away
            // until there is something to say, so the page has no empty band under the button.
            int lines = 1;
            foreach (int state in new int[] { Notifier.QunsAcceptsNotifications, Notifier.QunsNotPresent,
                                              Notifier.QunsD3dFullScreen, Notifier.QunsPresentationMode })
                lines = Math.Max(lines, LinesFor(Notifier.TestResult(state)));
            int resultTop = _y;
            _notifyTestResult = RawHint("", lines);
            _notifyTestResult.ForeColor = Ink;
            Foldable(_notifyTestResult, resultTop);
            Hint("Nothing appears? Notifications may be off for LoadView in Windows Settings (System › "
                + "Notifications; on Windows 10, System › Notifications & actions), or Do not disturb (Focus "
                + "assist on Windows 10) is on.", 3);

            GroupHeader("Batteries");
            _ruleDevice = RuleRow("Wireless devices", "Below", _working.NotifyDeviceBattery,
                _working.NotifyDeviceBatteryPct, Settings.MinNotifyLowPct, Settings.MaxNotifyLowPct, "%",
                "A mouse, keyboard, headset, controller, earbuds or a phone from the Batteries page runs low. "
                + "Told once per charge.", out _ruleDevicePct);
            _ruleLaptopFull = RuleRow("Laptop charged", "At", _working.NotifyLaptopFull,
                _working.NotifyLaptopFullPct, Settings.MinNotifyFullPct, Settings.MaxNotifyFullPct, "%",
                "Charged to this level on the charger: time to unplug it, which is easier on the battery. Not "
                + "needed if the laptop stops charging at a limit of its own.", out _ruleLaptopFullPct);
            _ruleLaptopLow = RuleRow("Laptop battery low", "Below", _working.NotifyLaptopLow,
                _working.NotifyLaptopLowPct, Settings.MinNotifyLowPct, Settings.MaxNotifyLowPct, "%",
                "Windows warns about a low battery itself, only later.", out _ruleLaptopLowPct);
            Hint("Wireless devices are watched while the BATTERIES section or the taskbar meter shows them, and "
                + "only those ticked on the Batteries page. The laptop rules read just the computer's own battery.", 2);

            GroupHeader("Temperatures");
            _ruleHot = RuleRow("Too hot", "For", _working.NotifyHot, _working.NotifyHotSec,
                Settings.MinNotifySec, Settings.MaxNotifySec, "s",
                "The CPU, the GPU or a disk stays at or above its \"Highlight when hot\" temperature this long.", out _ruleHotSec);
            // Room for the longest text it can show, so a change on the Temperatures page never runs it
            // into the row below.
            _ruleHotNow = RawHint(HotWatchText(false), Math.Max(LinesFor(HotWatchText(false)), LinesFor(HotWatchText(true))));
            for (int i = 0; i < 3; i++)
            {
                if (_tempHotOn[i] != null) _tempHotOn[i].CheckedChanged += delegate { UpdateHotWatch(); };
                if (_tempHot[i] != null) _tempHot[i].ValueChanged += delegate { UpdateHotWatch(); };
            }
            if (_tempUnit != null) _tempUnit.SelectedIndexChanged += delegate { UpdateHotWatch(); };
            // Only while the overlay is fed the reading (see Notifier.CpuThrottle): a machine that cannot
            // tell has no such row, rather than a switch that does nothing.
            if (Notifier.ThrottleReadingSeen)
                _ruleThrottle = RuleRow("CPU throttled", "For", _working.NotifyThrottle, _working.NotifyThrottleSec,
                    Settings.MinNotifySec, Settings.MaxNotifySec, "s",
                    "The CPU runs slower than it can, held back by heat or a power limit, this long.",
                    out _ruleThrottleSec);

            GroupHeader("Drives & network");
            string driveTip = "A fixed drive - external USB disks, which Windows counts as fixed, included - has less "
                + "free space than both numbers. USB sticks, memory cards and network drives are left out.";
            _ruleDrive = RuleRow("Drive almost full", "Below", _working.NotifyDriveFull, _working.NotifyDriveFreePct,
                Settings.MinNotifyLowPct, Settings.MaxNotifyLowPct, "%", driveTip, out _ruleDrivePct);
            // ...and short of an amount as well: 10 % of a 2 TB disk is still 200 GB.
            _ruleDriveGb = RuleSubRow("and", _working.NotifyDriveFreeGb, Settings.MinNotifyFreeGb,
                Settings.MaxNotifyFreeGb, Lang.T("GB free"), driveTip);
            _ruleDiskHealth = AddCheck("Drive health", _working.NotifyDiskHealth,
                "A drive reports a problem itself - a critical warning, too few spare blocks, a predicted failure - "
                + "or has used 90 % of its rated endurance, at two readings in a row. Each problem is told once, "
                + "restarts included.");
            _ruleDiskErrors = AddCheck("New drive errors", _working.NotifyDiskErrors,
                "A drive counts more media or uncorrectable errors than when LoadView last looked: data it could not "
                + "read back.");
            _ruleIp = AddCheck("Public IP changed", _working.NotifyIpChange,
                "Your public IP is a different one now: a VPN connected or dropped, say. Compared at each lookup "
                + "of the IP section.");
            // Only while there is something to say: with the lookups on, the next rule follows at once rather
            // than after an empty line (see Reflow).
            int ipTop = _y;
            _ruleIpNeeds = RawHint(IpNeedsText(), 1);
            Foldable(_ruleIpNeeds, ipTop);
            UpdateIpNeeds();
            if (_extIp != null) _extIp.CheckedChanged += delegate { UpdateIpNeeds(); };
            _ruleData = AddCheck("Data limit", _working.NotifyDataCap,
                "When the data used this period reaches 80% of the limit set on the Network & IP page, and when it "
                + "reaches the limit: each once per period.");
            _ruleData.CheckedChanged += delegate { UpdateRuleControls(); };
            // Only while there is no limit for it to watch (see Reflow).
            int dataTop = _y;
            _ruleDataNeeds = RawHint(DataNeedsText(), 1);
            Foldable(_ruleDataNeeds, dataTop);
            UpdateDataNeeds();

            GroupHeader("Connection");
            _ruleConnLost = RuleRow("Connection lost", "For", _working.NotifyConnLost, _working.NotifyConnLostSec,
                Settings.MinNotifySec, Settings.MaxNotifySec, "s",
                "The internet does not answer for this long - with where it fails: at home or at the provider. When "
                + "it is back, that is told too, with how long it was down.", out _ruleConnLostSec);
            _ruleHighPing = RuleRow("High ping", "For", _working.NotifyHighPing, _working.NotifyHighPingSec,
                Settings.MinNotifySec, Settings.MaxNotifySec, "s",
                "The ping to the internet stays over the red line set on the Connection page this long.", out _ruleHighPingSec);
            Hint("Watched while the CONNECTION section or the taskbar meter's PING is on.");
            GroupHeader("Microphone & camera");
            _ruleMic = AddCheck("Microphone in use", _working.NotifyMic,
                "An app starts using the microphone: which one. Told once it has kept it for a few seconds, and "
                + "about the same app at most every ten minutes.");
            _ruleCam = AddCheck("Camera in use", _working.NotifyCam,
                "An app starts using the camera: which one. Told once it has kept it for a few seconds, and about "
                + "the same app at most every ten minutes.");
            UpdateRuleControls();
        }

        // One rule: its name, then a tick with the word that leads into the number ("Below", "For"), the
        // number and its unit (already in the user's language) - the shape of the Highlight when hot rows.
        private CheckBox RuleRow(string label, string lead, bool on, int value, int min, int max, string unit,
            string tip, out NumericUpDown number)
        {
            RowLabel(label);
            CheckBox c = GraphToggle(CtrlX, lead, on, tip);
            NumericUpDown n = GraphNum(Math.Max(_ruleNumX, c.Right + 4), value);
            n.Minimum = min;
            n.Maximum = max;
            n.Value = Clamp(value, min, max);
            Tip(n, tip);
            RawLabel(n.Right + 6, _y + 3, TextRenderer.MeasureText(unit, Font).Width + 8, unit, Dim);
            c.CheckedChanged += delegate { UpdateRuleControls(); OnChanged(); };
            _y += 30;
            number = n;
            return c;
        }

        // A second number for the rule above, under its first: the word that joins them where the tick's
        // text starts, the number in the same column.
        private NumericUpDown RuleSubRow(string join, int value, int min, int max, string unit, string tip)
        {
            Label(CtrlX + 18, _y + 3, Math.Max(10, _ruleNumX - CtrlX - 22), join, Ink);
            NumericUpDown n = GraphNum(_ruleNumX, value);
            n.Minimum = min;
            n.Maximum = max;
            n.Value = Clamp(value, min, max);
            Tip(n, tip);
            RawLabel(n.Right + 6, _y + 3, TextRenderer.MeasureText(unit, Font).Width + 8, unit, Dim);
            _y += 30;
            return n;
        }

        // The master switch greys out every rule; a rule switched off greys out its number(s).
        private void UpdateRuleControls()
        {
            if (_notifyOn == null) return;
            bool on = _notifyOn.Checked;
            RuleEnabled(_ruleDevice, _ruleDevicePct, on);
            RuleEnabled(_ruleLaptopFull, _ruleLaptopFullPct, on);
            RuleEnabled(_ruleLaptopLow, _ruleLaptopLowPct, on);
            RuleEnabled(_ruleHot, _ruleHotSec, on);
            RuleEnabled(_ruleThrottle, _ruleThrottleSec, on);
            RuleEnabled(_ruleDrive, _ruleDrivePct, on);
            if (_ruleDriveGb != null && _ruleDrive != null) _ruleDriveGb.Enabled = on && _ruleDrive.Checked;
            RuleEnabled(_ruleDiskHealth, null, on);
            RuleEnabled(_ruleDiskErrors, null, on);
            RuleEnabled(_ruleIp, null, on);
            RuleEnabled(_ruleConnLost, _ruleConnLostSec, on);
            RuleEnabled(_ruleHighPing, _ruleHighPingSec, on);
            RuleEnabled(_ruleMic, null, on);
            RuleEnabled(_ruleCam, null, on);
            RuleEnabled(_ruleData, null, on);
        }

        private static void RuleEnabled(CheckBox rule, NumericUpDown number, bool master)
        {
            if (rule == null) return;
            rule.Enabled = master;
            if (number != null) number.Enabled = master && rule.Checked;
        }

        // Which temperatures Too hot watches, from the Temperatures page as it stands right now (or, with
        // longest, as long as the text can get: all three set, in the widest unit).
        private string HotWatchText(bool longest)
        {
            bool f = longest || (_tempUnit != null ? _tempUnit.SelectedIndex == 1 : _working.TempFahrenheit);
            List<string> parts = new List<string>();
            for (int i = 0; i < 3; i++)   // CPU, GPU, disks: the rule leaves chipset sensors out
            {
                double c = longest ? Settings.MaxHotC
                    : (_tempHotOn[i] != null ? HotValue(i) : _working.HotFor(HotClasses[i]));
                if (c > 0) parts.Add(Lang.T(HotNames[i]) + "\u00A0" + Notifier.Degrees(c, f));   // never split
            }
            string where = Lang.T("Highlight when hot"), page = Lang.T("Temperatures");
            return parts.Count > 0
                ? Lang.F("Watched at the temperatures set under \"{0}\" on the {1} page: {2}.", where, page,
                    string.Join(", ", parts.ToArray()))
                : Lang.F("Nothing to watch yet: set a temperature under \"{0}\" on the {1} page.", where, page);
        }

        private void UpdateHotWatch()
        {
            if (_ruleHotNow != null && !_ruleHotNow.IsDisposed) _ruleHotNow.Text = HotWatchText(false);
        }

        // The IP rule compares the IP section's lookups; with those off it has nothing to compare.
        private static string IpNeedsText()
        {
            return Lang.F("Needs \"{0}\" on the {1} page.", Lang.T("Show public (WAN) IP"), Lang.T("Network & IP"));
        }

        private void UpdateIpNeeds()
        {
            if (_ruleIpNeeds == null || _ruleIpNeeds.IsDisposed || _extIp == null) return;
            bool off = !_extIp.Checked;
            _ruleIpNeeds.Text = off ? IpNeedsText() : "";
            _ruleIpNeeds.ForeColor = off ? Theme.Alert : Dim;
            ShowRow(_ruleIpNeeds, off);
            Reflow();
        }

        // The data limit's rule has nothing to watch without a limit.
        private static string DataNeedsText()
        {
            return Lang.F("Needs a data limit, under \"{0}\" on the {1} page.", Lang.T("Data usage"), Lang.T("Network & IP"));
        }

        // A remark, not a warning: having no limit is the usual case, and the rule simply waits for one.
        private void UpdateDataNeeds()
        {
            if (_ruleDataNeeds == null || _ruleDataNeeds.IsDisposed || _dataCapOn == null) return;
            _ruleDataNeeds.Text = _dataCapOn.Checked ? "" : DataNeedsText();
            _ruleDataNeeds.ForeColor = Dim;
            ShowRow(_ruleDataNeeds, !_dataCapOn.Checked);
            Reflow();
        }

        // How many lines a hint of this text takes.
        private int LinesFor(string text)
        {
            int line = TextRenderer.MeasureText("Ag", Font).Height;
            int h = TextRenderer.MeasureText(text, Font, new Size(HintW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            return Math.Max(1, (h + line - 1) / line);
        }

        private void BuildAdvanced()
        {
            GroupHeader("Refresh rate");
            _refreshMs = AddNum("Metrics refresh (ms)", Settings.MinRefreshMs, Settings.MaxRefreshMs,
                _working.RefreshMs, "How often every graph and readout updates. Lower costs more CPU.");
            _refreshMs.Increment = 100;

            GroupHeader("New versions");
            _checkUpdates = AddCheck("Check for new versions", _working.CheckUpdates,
                "Asks GitHub (api.github.com) for LoadView's latest release a little after start, twice a "
                + "day and when Settings opens. Nothing else is sent. A newer version shows up here, on a "
                + "page of its own, and is only downloaded when you click Update now there.");

            GroupHeader("Diagnostics");
            _debugLog = AddCheck("Write debug log", _working.DebugLog,
                "Log to %APPDATA%\\LoadView\\loadview.log. Off by default; the file self-truncates.");

            BuildTransfer();

            GroupHeader("Defaults");
            Hint("Keep the current configuration as your own defaults, or go back to them.");

            Button save = new Button();
            save.Text = Lang.T("Save current as defaults");
            save.SetBounds(LabelX, _y, Math.Max(200, TextRenderer.MeasureText(save.Text, Font).Width + 24), 30);
            StyleButton(save);
            Tip(save, "Writes defaults.ini, which \"Reset to defaults\" and a fresh start use.");
            save.Click += delegate { SaveAsDefaults(); };
            _panel.Controls.Add(save);

            Button reset = new Button();
            reset.Text = Lang.T("Reset to defaults");
            reset.SetBounds(save.Right + 10, _y, Math.Max(160, TextRenderer.MeasureText(reset.Text, Font).Width + 24), 30);
            StyleButton(reset);
            Tip(reset, "Loads your saved defaults, or the built-in ones if you never saved any.");
            reset.Click += delegate { ResetToDefaults(); };
            _panel.Controls.Add(reset);
            _y += 40;
        }

        // ---------- settings on other PCs ----------

        // Export / Import (a file to carry over), and the sync folder (a folder a cloud drive or a NAS keeps
        // the same on the user's PCs; see SettingsSync). Either way only the portable part goes: never where
        // the window sits, nor what belongs to this PC's hardware (Settings.PerPcKeys).
        private void BuildTransfer()
        {
            GroupHeader("Settings on other PCs");
            Hint("Your settings, for another PC: everything but where the window sits, which internet connections "
                + "LoadView may make there, and what belongs to each PC's hardware - which tiles show, the accurate CPU "
                + "temperature.", 3);

            Button export = new Button();
            export.Text = Lang.T("Export settings...");
            export.SetBounds(LabelX, _y, Math.Max(170, TextRenderer.MeasureText(export.Text, Font).Width + 24), 30);
            StyleButton(export);
            Tip(export, "Saves them to a file, LoadView-settings.ini, to open on the other PC with Import settings.");
            export.Click += delegate { ExportSettings(); };
            _panel.Controls.Add(export);

            Button import = new Button();
            import.Text = Lang.T("Import settings...");
            import.SetBounds(export.Right + 10, _y, Math.Max(170, TextRenderer.MeasureText(import.Text, Font).Width + 24), 30);
            StyleButton(import);
            Tip(import, "Takes in a file made with Export settings, or another PC's settings.ini. OK keeps them, Cancel "
                + "goes back to the ones before.");
            import.Click += delegate { ImportSettings(); };
            _panel.Controls.Add(import);
            _y += 40;

            _syncPath = _working.SyncFolder ?? "";
            _syncOn = WideCheck("Keep in sync through a folder", _working.SyncOn && _syncPath.Length > 0,
                "LoadView only reads and writes one file in the folder; moving it between your PCs is up to your cloud "
                + "drive or NAS. Off, nothing is read or written there.");
            _syncOn.CheckedChanged += delegate
            {
                if (_suspend || !_syncOn.Checked) return;
                bool ok = _syncPath.Length == 0 ? ChooseSyncFolder() : UseSyncFolder(_syncPath);
                if (!ok) SetSyncTick(false);
            };

            _syncBox = new TextBox();
            _syncBox.ReadOnly = true;
            _syncBox.BackColor = FieldBg;
            _syncBox.ForeColor = Ink;
            _syncBox.BorderStyle = BorderStyle.FixedSingle;
            _syncBox.Text = _syncPath;
            Button choose = new Button();
            choose.Text = Lang.T("Choose folder...");
            int chooseW = Math.Max(140, TextRenderer.MeasureText(choose.Text, Font).Width + 24);
            _syncBox.SetBounds(LabelX, _y, Math.Max(160, HintW - chooseW - 10), 24);   // the pair as wide as the hints
            _panel.Controls.Add(_syncBox);
            choose.SetBounds(_syncBox.Right + 10, _y - 3, chooseW, 30);
            StyleButton(choose);
            choose.Click += delegate { ChooseSyncFolder(); };
            _panel.Controls.Add(choose);
            _y += 36;
            Hint("A folder that OneDrive, Google Drive, Dropbox or a NAS keeps the same on your PCs. LoadView keeps one "
                + "file there, LoadView-settings.ini, and takes in what your other PCs change - the last change wins. "
                + "The folder is remembered on this PC only, so it can be on a different drive on each.", 3);
            // In the options' own words, as the pages name them (see Settings.PerPcKeys).
            Hint("Stays on each PC, either way: where the window sits and its docks (Use on every display setup); which "
                + "temperature, fan and battery tiles show; Accurate CPU temperature, Read chipset + fan sensors and Wake it to "
                + "read it; Show TOP NET; Ask Logitech devices and Ask these devices; AirPods and Beats; Rest of the PC (W); "
                + "Period starts on day, Data limit and Count under Data usage; whether BATTERIES is on, and the taskbar meter's "
                + "Which display, Ping to the internet and Batteries; Show public (WAN) IP, WAN refresh (s), Show country, Show "
                + "flag and Check for new versions; whether CONNECTION is on, its Internet target and Ping every (s); on the "
                + "History page Record history, Keep and What is recorded - and the history itself; and the sync folder itself.", 8);
        }

        private void SetSyncTick(bool on)
        {
            bool was = _suspend;
            _suspend = true;
            _syncOn.Checked = on;
            _suspend = was;
            OnChanged();
        }

        // Picks the folder, then as UseSyncFolder. False if nothing was chosen.
        private bool ChooseSyncFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = Lang.T("The folder for LoadView's settings: one your cloud drive or NAS keeps the same on your PCs.");
                d.ShowNewFolderButton = true;
                // Not a network path: one that is away would keep the dialog (and the overlay) waiting.
                if (_syncPath.Length > 0 && !_syncPath.StartsWith(@"\\")) d.SelectedPath = _syncPath;
                if (d.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(d.SelectedPath)) return false;
                return UseSyncFolder(d.SelectedPath);
            }
        }

        // Syncs through this folder from OK on. If it already holds settings (another PC's), whose go on is
        // asked: theirs - taken in here and now, as an import is - or this PC's, which then replace them.
        // False if that was cancelled.
        private bool UseSyncFolder(string folder)
        {
            CommitToWorking();
            string seen = "", pending = "";
            SyncStart start = SyncStart.None;
            string text, why, saved;
            Dictionary<string, string> kv;
            bool there = FolderFile(folder, out text);
            if (there && text != null && SettingsFile.TryParse(text, true, out kv, out saved, out why))
            {
                // A question Yes and No answer, in whatever language Windows words its buttons.
                DialogResult r = MessageBox.Show(this, Lang.F("This folder already has LoadView's settings, saved {0}. "
                    + "Use them on this PC?\n\nIts window position and hardware choices stay as they are. If not, "
                    + "this PC's settings take their place.", When(saved)),
                    "LoadView", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return false;
                if (r == DialogResult.Yes)
                {
                    Settings m = Settings.Merge(_working, kv);
                    m.SyncOn = true;
                    m.SyncFolder = folder;
                    m.SyncSeen = saved;
                    m.SyncPending = "";
                    m.SyncStart = SyncStart.Folder;
                    m.SyncBase = SettingsFile.Normal(m);   // a change after this, before OK, is this PC's own
                    // Not from inside the handler of a control the rebuild disposes.
                    BeginInvoke(new MethodInvoker(delegate { TakeIn(m); }));
                    return true;
                }
                pending = SyncRules.Now();
                start = SyncStart.Mine;
            }
            else if (there)
            {
                // There, but not to be read now (a cloud drive still bringing it, another PC writing it, a
                // network folder away): asked all the same, and done once it can be read.
                DialogResult q = MessageBox.Show(this, Lang.T("This folder seems to have LoadView's settings already, but "
                    + "they cannot be read right now. Use them on this PC once they can be?\n\nIts window position and "
                    + "hardware choices stay as they are. If not, this PC's settings take their place."),
                    "LoadView", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (q == DialogResult.Cancel) return false;
                start = q == DialogResult.Yes ? SyncStart.Folder : SyncStart.Mine;
                if (start == SyncStart.Mine) pending = SyncRules.Now();
            }
            _syncPath = folder;
            _working.SyncFolder = folder;
            _working.SyncSeen = seen;
            _working.SyncPending = pending;
            _working.SyncStart = start;
            _working.SyncBase = null;
            if (_syncBox != null) _syncBox.Text = folder;
            SetSyncTick(true);
            return true;
        }

        // Whether the folder has the sync file - and its text, or null when it cannot be read - told within a
        // few seconds: read on a worker, so the dialog (and the overlay, on the same thread) waits that long at
        // most. A folder that does not answer in time counts as having one that cannot be read.
        private static bool FolderFile(string folder, out string text)
        {
            string got = null;
            bool there = false;
            ManualResetEvent done = new ManualResetEvent(false);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string path = Path.Combine(folder, SettingsFile.FileName);
                    string why;
                    // A folder that is away (a drive not connected) may well have one: not known, so asked.
                    if (!Directory.Exists(folder)) there = true;
                    else if (File.Exists(path)) { there = true; got = SettingsFile.Read(path, out why); }
                }
                catch (Exception) { }
                finally { try { done.Set(); } catch (ObjectDisposedException) { } }
            });
            bool inTime = done.WaitOne(3000);
            if (inTime) done.Close();   // else the worker sets it later; left to the finalizer
            text = inTime ? got : null;
            return inTime ? there : true;
        }

        // A stamp for people: local time, in the Windows regional format.
        private static string When(string stamp)
        {
            DateTime t = SyncRules.Time(stamp);
            if (t == DateTime.MinValue) return "?";
            return t.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        }

        private string FileFilter()
        {
            return Lang.T("LoadView settings") + " (*.ini)|*.ini|" + Lang.T("All files") + " (*.*)|*.*";
        }

        private void ExportSettings()
        {
            CommitToWorking();
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.FileName = SettingsFile.FileName;
                d.Filter = FileFilter();
                d.DefaultExt = "ini";
                d.AddExtension = true;
                d.OverwritePrompt = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SettingsFile.Write(d.FileName, SettingsFile.Text(_working, SyncRules.Now()));
                    MessageBox.Show(this, Lang.T("Saved. On the other PC: Settings > Advanced > Import settings."), "LoadView",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, Lang.F("The settings could not be saved: {0}", ex.Message), "LoadView",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ImportSettings()
        {
            string path;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = FileFilter();
                d.CheckFileExists = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = d.FileName;
            }
            string why, saved;
            Dictionary<string, string> kv;
            string text = SettingsFile.Read(path, out why);
            if (text == null || !SettingsFile.TryParse(text, false, out kv, out saved, out why))
            {
                MessageBox.Show(this, Lang.T(why ?? "The file could not be read."), "LoadView", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            CommitToWorking();
            Settings m = Settings.Merge(_working, kv);
            BeginInvoke(new MethodInvoker(delegate
            {
                TakeIn(m);
                MessageBox.Show(this, Lang.T("Imported. OK keeps these settings, Cancel goes back to the ones before."), "LoadView",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));
        }

        // Settings from elsewhere, shown in the dialog and previewed live - kept on OK, as any change is.
        // The preview goes first: the overlay applies a new language itself, menus and all, which it would not
        // see as new if the dialog had applied it already.
        private void TakeIn(Settings s)
        {
            if (IsDisposed) return;
            bool asked = _working.NetworkAsked;   // answered on this PC
            if (s.SyncStart == SyncStart.None)
            {
                // A folder chosen earlier in this dialog stays chosen, as it was (an import does not undo it).
                s.SyncStart = _working.SyncStart;
                s.SyncBase = _working.SyncBase;
            }
            _working = s;
            _working.NetworkAsked = asked;
            _tilesNewBase = true;   // another choice of temperature tiles altogether
            if (_preview != null) _preview(_working.Clone());
            Lang.Apply(_working.Language);
            RebuildPages();
            Text = Lang.T("LoadView Settings");
            if (_ok != null) _ok.Text = Lang.T("OK");
            if (_cancel != null) _cancel.Text = Lang.T("Cancel");
            if (_liveHint != null) _liveHint.Text = Lang.T("Changes apply live.  Cancel reverts them.");
            LayoutBottom();
            UpdateMeterNow();
        }

        // ---------- buttons / commit ----------

        private const int BtnW = 90, BtnH = 32, BtnGap = 10;
        private Button _ok, _cancel;
        private Label _liveHint;
        private Panel _bottom;

        // Positioned from the panel's real width instead of anchors, and re-run on resize.
        //
        // The panel is docked Bottom but sits beside the 150 px nav, so it is 510 wide, not the form's
        // 660 — and right-anchored buttons only reach their true position once layout runs. Trusting
        // either the form width or a pre-layout Left is what put the footer text underneath OK.
        private void LayoutBottom()
        {
            if (_bottom == null || _ok == null) return;
            int right = _bottom.ClientSize.Width - 16;
            _ok.SetBounds(right - BtnW * 2 - BtnGap, 10, BtnW, BtnH);
            _cancel.SetBounds(right - BtnW, 10, BtnW, BtnH);
            if (_liveHint != null)
            {
                int w = _ok.Left - _liveHint.Left - 12;
                _liveHint.Width = w > 60 ? w : 60;
            }
        }

        private void BuildButtons(Panel bottom)
        {
            _bottom = bottom;
            bottom.Resize += delegate { LayoutBottom(); };

            Button ok = new Button();
            ok.Text = Lang.T("OK");
            ok.SetBounds(0, 10, BtnW, BtnH);
            StyleButton(ok);
            ok.Click += delegate
            {
                CommitToWorking();
                if (!ShorterHistoryAgreed()) return;
                Startup.SetEnabled(_startup.Checked);
                DialogResult = DialogResult.OK;
            };
            bottom.Controls.Add(ok);
            _ok = ok;

            Button cancel = new Button();
            cancel.Text = Lang.T("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(0, 10, BtnW, BtnH);
            StyleButton(cancel);
            bottom.Controls.Add(cancel);
            _cancel = cancel;

            // Nothing in the dialog said that edits land on the overlay straight away, so people
            // hunted for an Apply button that was deliberately removed.
            //
            // The width has to be worked out *after* layout, not at construction time. This panel is
            // docked Bottom but sits beside the 150 px nav, so it is 510 wide rather than the form's
            // 660 — and the right-anchored buttons only move to their real position when the panel is
            // laid out. Sizing the label against ok.Left here in the constructor used the pre-layout
            // 454 instead of the actual 304, which is how the text ended up running under the button.
            Label live = new Label();
            // 246 px measured against the 276 the panel leaves before OK — chosen so it reads as a
            // whole sentence rather than being ellipsised.
            live.Text = Lang.T("Changes apply live.  Cancel reverts them.");
            live.ForeColor = Dim;
            live.AutoSize = false;
            live.AutoEllipsis = true;   // a longer wording ellipsises rather than sliding under OK
            live.SetBounds(16, 18, 200, 20);
            bottom.Controls.Add(live);
            _liveHint = live;

            LayoutBottom();   // and again from Resize once docking gives the panel its real width

            AcceptButton = ok;
            CancelButton = cancel;
        }

        // Repaint the dialog in the newly chosen theme. OnChanged has already pushed the setting to
        // the overlay, which resolved Theme — this walks the controls we styled at build time and
        // gives them the new colours, so the preview is honest rather than "the overlay is light and
        // the window telling you so is still dark".
        private void RestyleForTheme()
        {
            BackColor = Bg;
            ForeColor = Ink;
            if (_nav != null) { _nav.BackColor = NavBg; _nav.ForeColor = Ink; _nav.Invalidate(); }
            if (_host != null) _host.BackColor = Bg;
            foreach (Control c in Controls) Restyle(c);
            UpdateIpNeeds();   // a remark in red, which Restyle cannot tell from body text
            Invalidate(true);
        }

        private void Restyle(Control c)
        {
            if (c is Panel) c.BackColor = Bg;
            else if (c is Label)
            {
                // Group headers and hints are dim/accent; body labels are ink. Distinguish by the
                // colour they were given, since that is the only thing that marks them apart.
                Color f = c.ForeColor;
                if (SameRgb(f, Theme.Accent) || IsAccentish(f)) c.ForeColor = Theme.Accent;
                else if (IsDimish(f)) c.ForeColor = Dim;
                else c.ForeColor = Ink;
            }
            else if (c is NumericUpDown || c is ComboBox || c is CheckedListBox || c is ListBox || c is TextBox)
            { c.BackColor = FieldBg; c.ForeColor = Ink; }
            else if (c is CheckBox) c.ForeColor = Ink;
            else if (c is Button)
            {
                // Colour swatches keep their colour; only chrome buttons are restyled.
                Button b = (Button)c;
                if (b.Text.Length > 0) StyleButton(b);
                else b.FlatAppearance.BorderColor = Theme.Border;
            }
            foreach (Control k in c.Controls) Restyle(k);
        }

        private static bool SameRgb(Color a, Color b) { return a.R == b.R && a.G == b.G && a.B == b.B; }
        private static bool IsAccentish(Color c) { return c.B > c.R + 40 && c.B > 120; }
        private static bool IsDimish(Color c)
        {
            int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
            return max - min < 24 && max > 90 && max < 190;   // a grey, neither ink nor black
        }

        // Push the live edit to the overlay (no disk write).
        private void OnChanged()
        {
            if (_suspend) return;
            CommitToWorking();
            if (_preview != null) _preview(_working.Clone());
            UpdateMeterNow();   // the preview has just moved the meter, if anything changed for it
        }

        private void SaveAsDefaults()
        {
            CommitToWorking();
            _working.SaveAsDefaults();
            MessageBox.Show(this, Lang.T("Saved the current settings as the defaults."), "LoadView",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ResetToDefaults()
        {
            BeginInvoke(new MethodInvoker(delegate
            {
                bool asked = _working.NetworkAsked;   // answered on this PC; defaults cannot un-ask it
                Settings was = _working;
                _working = Settings.LoadDefaults();
                _working.NetworkAsked = asked;
                // The sync folder is this PC's own too, and defaults.ini has none.
                _working.SyncOn = was.SyncOn;
                _working.SyncFolder = was.SyncFolder;
                _working.SyncSeen = was.SyncSeen;
                _working.SyncPending = was.SyncPending;
                _working.SyncStart = was.SyncStart;
                _working.SyncBase = was.SyncBase;
                _tilesNewBase = true;   // another choice of temperature tiles altogether
                // The preview first: the overlay applies a new language itself, menus and all (see TakeIn).
                if (_preview != null) _preview(_working.Clone());
                Lang.Apply(_working.Language);
                RebuildPages();
            }));
        }

        // Every label is created in the language that was active when its page was built, so a
        // language change rebuilds the pages - the same path "Reset to defaults" already takes -
        // and relabels the parts of the dialog that are not on a page.
        private void Relocalize()
        {
            if (_suspend) return;
            CommitToWorking();
            Lang.Apply(_working.Language);   // the preview has usually done this already; harmless
            RebuildPages();
            Text = Lang.T("LoadView Settings");
            if (_ok != null) _ok.Text = Lang.T("OK");
            if (_cancel != null) _cancel.Text = Lang.T("Cancel");
            if (_liveHint != null) _liveHint.Text = Lang.T("Changes apply live.  Cancel reverts them.");
            LayoutBottom();
        }

        private void RebuildPages()
        {
            int sel = _nav.SelectedIndex;
            _suspend = true;
            // Controls.Clear only detaches; disposing releases the old pages' window handles, which a
            // few language switches in one session would otherwise pile up.
            List<Panel> old = new List<Panel>(_pages);
            _host.Controls.Clear();
            foreach (Panel p in old) p.Dispose();
            _pages.Clear();
            _nav.Items.Clear();
            _flexRows.Clear();
            _builtTop.Clear();
            BuildAllPages();
            _suspend = false;
            _nav.SelectedIndex = (sel >= 0 && sel < _nav.Items.Count) ? sel : 0;
        }

        private void MoveItem(int delta)
        {
            int i = _order.SelectedIndex;
            if (i < 0) return;
            int j = i + delta;
            if (j < 0 || j >= _order.Items.Count) return;
            object item = _order.Items[i];
            bool chk = _order.GetItemChecked(i);
            _order.Items.RemoveAt(i);
            _order.Items.Insert(j, item);
            _order.SetItemChecked(j, chk);
            _order.SelectedIndex = j;
            OnChanged();
        }

        private void CommitToWorking()
        {
            _working.Width = (int)_width.Value;
            _working.GraphHeight = (int)_graphH.Value;
            _working.DriveRowHeight = (int)_driveH.Value;
            _working.RefreshMs = (int)_refreshMs.Value;

            List<string> order = new List<string>();
            for (int i = 0; i < _order.Items.Count; i++)
            {
                string key = ((SecItem)_order.Items[i]).Key;
                order.Add(key);
                _working.SetShow(key, _order.GetItemChecked(i));
            }
            _working.Order = order;

            // Auto/off is still stored as 0, so the file format is unchanged — the checkboxes only
            // replace the user having to know that.
            _working.CpuColor = _gColor[0].BackColor; _working.CpuMax = GMax(0); _working.CpuAlert = GAlert(0);
            _working.GpuColor = _gColor[1].BackColor; _working.GpuMax = GMax(1); _working.GpuAlert = GAlert(1);
            _working.MemColor = _gColor[2].BackColor; _working.MemMax = GMax(2); _working.MemAlert = GAlert(2);
            _working.DiskColor = _gColor[3].BackColor; _working.DiskMax = GMax(3); _working.DiskAlert = GAlert(3);
            _working.NetMax = GMax(4); _working.NetAlert = GAlert(4);
            _working.PowerColor = _gColor[5].BackColor; _working.PowerMax = GMax(5); _working.PowerAlert = GAlert(5);
            _working.CpuClock = _cpuClock.Checked;
            _working.CpuLimitBadge = _cpuLimitBadge.Checked;

            _working.PowerCpu = _powerCpu.Checked;
            _working.PowerGpu = _powerGpu.Checked;
            _working.PowerBattery = _powerBattery.Checked;
            _working.PowerRestW = (int)_powerRest.Value;
            // The switch and the price are kept apart, so both are remembered whatever the other is.
            _working.PowerCostOn = _priceOn.Checked;
            _working.PowerPrice = (double)_price.Value;
            // The region's own symbol is stored as "follow the region", so a PC moved to another region
            // follows it.
            string cur = _currency.Text.Trim();
            _working.PowerCurrency = cur == PowerText.RegionCurrency() ? "" : cur;
            _working.PowerCostHour = _costHour.Checked;
            _working.PowerCostDay = _costDay.Checked;
            _working.PowerCostMonth = _costMonth.Checked;

            _working.HistoryOn = _historyOn.Checked;
            _working.HistoryDays = Settings.HistoryDayChoices[Math.Max(0, _historyDays.SelectedIndex)];
            _working.HistoryClick = _historyClick.Checked;
            List<string> kept = new List<string>();
            for (int i = 0; i < _historyItems.Items.Count; i++)
                if (_historyItems.GetItemChecked(i)) kept.Add(((HistoryItem)_historyItems.Items[i]).Key);
            _working.HistoryItems = kept;

            _working.NetUnitBytes = (_netUnit.SelectedIndex == 0);
            _working.NetDownColor = _netDownColor.BackColor;
            _working.NetUpColor = _netUpColor.BackColor;
            _working.NetTotalsSize = (float)_netTotalsSize.Value;
            _working.IpLanRefreshSec = (int)_ipLanSec.Value;
            _working.IpWanRefreshSec = (int)_ipWanSec.Value;
            _working.ShowWanCountry = _showWanCountry.Checked;
            _working.ShowWanFlag = _showWanFlag.Checked;
            _working.DataStartDay = (int)_dataDay.Value;
            _working.DataCapGb = _dataCapOn.Checked ? (double)_dataCap.Value : 0;
            _working.DataMeteredOnly = _dataCount.SelectedIndex == 1;
            _working.DataApps = (int)_dataApps.Value;
            _working.DataToday = _dataToday.Checked;
            _working.DataProjection = _dataProjection.Checked;
            _working.DataLast = _dataLast.Checked;
            _working.DataSize = (float)_dataSize.Value;

            _working.ShowSeconds = _seconds.Checked;
            _working.ClockSize = (float)_clockSize.Value;
            _working.ClockColor = _clockColor.BackColor;
            _working.DateSize = (float)_dateSize.Value;
            _working.DateColor = _dateColor.BackColor;
            _working.DateBold = _dateBold.Checked;
            _working.DaySize = (float)_daySize.Value;
            _working.DayColor = _dayColor.BackColor;
            _working.DayBold = _dayBold.Checked;

            _working.DriveLabelSize = (float)_driveLblSize.Value;
            _working.DriveLabelBold = _driveLblBold.Checked;
            _working.DiskHealthLines = (DiskHealthShow)Math.Max(0, _diskHealth.SelectedIndex);
            _working.ListSize = (float)_listSize.Value;
            _working.TopRows = (int)_topRows.Value;
            _working.GroupByApp = _byApp.Checked;
            _working.WindowsAsOne = _windowsAsOne.Checked;
            _working.ShowRamVerdict = _ramVerdict.Checked;
            _working.IpSize = (float)_ipSize.Value;

            _working.TempTiles = TileChoice();
            _working.FanTiles = ListFrom(_fans);
            _working.BatteryTiles = ListFrom(_batteryList);
            _working.BatteryLowPct = (int)_batteryLow.Value;
            _working.BatteryLogitech = _batteryLogi.Checked;
            _working.BatteryVendors = _batteryVendors.Checked;
            _working.BatteryApple = _batteryApple.Checked;
            _working.WideSensors = _wideSensors.Checked;
            _working.TileHeight = (int)_tileH.Value;
            _working.TileColumns = (int)_tileCols.Value;
            _working.TileLabelSize = (float)_tileLabel.Value;
            _working.TileValueSize = (float)_tileValue.Value;
            _working.TilesFill = _tilesFill.Checked;

            _working.TempFahrenheit = (_tempUnit.SelectedIndex == 1);
            _working.TempHotCpuC = HotValue(0);
            _working.TempHotGpuC = HotValue(1);
            _working.TempHotDiskC = HotValue(2);
            _working.TempHotOtherC = HotValue(3);
            _working.AccurateCpuTempDriver = _accurateDriver.Checked;
            if (_wakeGpu != null) _working.ReadSleepingGpu = _wakeGpu.Checked;

            _working.NotifyOn = _notifyOn.Checked;
            _working.NotifyDeviceBattery = _ruleDevice.Checked;
            _working.NotifyDeviceBatteryPct = (int)_ruleDevicePct.Value;
            _working.NotifyLaptopFull = _ruleLaptopFull.Checked;
            _working.NotifyLaptopFullPct = (int)_ruleLaptopFullPct.Value;
            _working.NotifyLaptopLow = _ruleLaptopLow.Checked;
            _working.NotifyLaptopLowPct = (int)_ruleLaptopLowPct.Value;
            _working.NotifyHot = _ruleHot.Checked;
            _working.NotifyHotSec = (int)_ruleHotSec.Value;
            if (_ruleThrottle != null)   // no row while nothing feeds the reading: the setting stays as it was
            {
                _working.NotifyThrottle = _ruleThrottle.Checked;
                _working.NotifyThrottleSec = (int)_ruleThrottleSec.Value;
            }
            _working.NotifyDriveFull = _ruleDrive.Checked;
            _working.NotifyDriveFreePct = (int)_ruleDrivePct.Value;
            _working.NotifyDriveFreeGb = (int)_ruleDriveGb.Value;
            _working.NotifyDiskHealth = _ruleDiskHealth.Checked;
            _working.NotifyDiskErrors = _ruleDiskErrors.Checked;
            _working.NotifyIpChange = _ruleIp.Checked;
            _working.NotifyConnLost = _ruleConnLost.Checked;
            _working.NotifyConnLostSec = (int)_ruleConnLostSec.Value;
            _working.NotifyHighPing = _ruleHighPing.Checked;
            _working.NotifyHighPingSec = (int)_ruleHighPingSec.Value;

            _working.ConnTarget = ConnectionMonitor.CleanTarget(_connTarget.Text);
            _working.ConnIntervalSec = (int)_connInterval.Value;
            _working.ConnRedMs = (int)_connRedMs.Value;
            _working.ConnRedLossPct = (int)_connRedLoss.Value;
            _working.ConnLink = _connLink.Checked;
            _working.ConnVpn = _connVpn.Checked;
            _working.ConnLog = _connLog.Checked;
            _working.ConnSize = (float)_connSize.Value;
            _working.NotifyMic = _ruleMic.Checked;
            _working.NotifyCam = _ruleCam.Checked;
            _working.MicCamera = _micCamera.Checked;
            _working.MicAlways = _micAlways.Checked;
            _working.MicClickMute = _micClick.Checked;
            _working.MicIgnoreAlways = _micIgnoreAlways.Checked;
            _working.MicIgnore = Settings.CleanList(_micIgnore.Text);
            _working.NotifyDataCap = _ruleData.Checked;

            _working.Theme = _theme.SelectedIndex == 1 ? ThemeMode.Dark
                : (_theme.SelectedIndex == 2 ? ThemeMode.Light : ThemeMode.System);
            _working.Opacity = _opacity.Value / 100.0;
            _working.AlwaysOnTop = _top.Checked;
            _working.Locked = _lock.Checked;
            _working.ExternalIpEnabled = _extIp.Checked;
            _working.DebugLog = _debugLog.Checked;
            _working.CheckUpdates = _checkUpdates.Checked;
            _working.SyncFolder = _syncPath ?? "";
            _working.SyncOn = _syncOn.Checked && _working.SyncFolder.Length > 0;

            _working.MeterOn = _meterOn.Checked;
            _working.MeterPlace = _meterPlace.SelectedIndex == 1 ? MeterPlace.Strip : MeterPlace.InTaskbar;
            _working.MeterTextSize = (float)_meterSize.Value;
            _working.MeterStyle = _meterStyle.SelectedIndex == 1 ? MeterStyle.Graphic : MeterStyle.Text;
            int d = _meterDisplay.SelectedIndex;
            _working.MeterDisplay = d >= 0 && d < _displayChoices.Count ? _displayChoices[d] : MeterDisplay.Main;
            _working.MeterAvoid = _meterAvoid.Checked;
            _working.MeterPosition = (MeterPosition)Math.Max(0, _meterPosition.SelectedIndex);
            _working.HideOverlay = _hideOverlay.Checked;
            List<string> items = new List<string>();
            for (int i = 0; i < _meterList.Items.Count; i++)
                if (_meterList.GetItemChecked(i)) items.Add(((MeterItem)_meterList.Items[i]).Key);
            _working.MeterItems = items;

            _working.Language = (UiLanguage)_language.SelectedIndex;
            _working.DayLanguage = (DayLanguage)_dayLang.SelectedIndex;

            // Order matters: SetDock writes to the per-setup map or to the global value depending on
            // DockEverywhere, so the mode is settled first.
            _working.DockEverywhere = _dockAll.Checked;
            _working.SetDock(OverlayForm.CurrentSig(),
                new DockChoice((DockSide)_dockSide.SelectedIndex, _dockReserve.Checked));
        }

        // 0 keeps its stored meaning: auto-scale, and no alert.
        private double GMax(int i) { return _gAuto[i].Checked ? 0.0 : (double)_gMax[i].Value; }
        private double GAlert(int i) { return _gAlertOn[i].Checked ? (double)_gAlert[i].Value : 0.0; }

        // ---------- row builders (right-aligned label + control) ----------

        // Wraps instead of running off the page: a translated hint is often longer than the English,
        // and German routinely by a third. minLines reserves room for text set later.
        private const int HintW = 470;

        private Label Hint(string text) { return Hint(text, 1); }

        private Label Hint(string text, int minLines) { return RawHint(Lang.T(text), minLines); }

        // For text that is already in the right language (built with Lang.F, say).
        private Label RawHint(string t, int minLines)
        {
            Label l = RawLabel(LabelX, _y, HintW, t, Dim);
            int line = TextRenderer.MeasureText("Ag", Font).Height;
            int h = t.Length == 0 ? 0 : TextRenderer.MeasureText(t, Font, new Size(HintW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            h = Math.Max(h, line * minLines);
            l.Height = h + 2;
            _y += Math.Max(26, h + 8);
            return l;
        }

        private void Tip(Control c, string english)
        {
            if (english != null) _tips.SetToolTip(c, Lang.T(english));
        }

        private Label Label(int x, int y, int w, string text, Color color)
        {
            return RawLabel(x, y, w, Lang.T(text), color);
        }

        private Label RawLabel(int x, int y, int w, string text, Color color)
        {
            Label l = new Label();
            l.UseMnemonic = false;   // otherwise "&" is swallowed as an accelerator, not drawn
            l.Text = text;
            l.ForeColor = color;
            l.SetBounds(x, y, w, 20);
            _panel.Controls.Add(l);
            return l;
        }

        private Label RowLabel(string text)
        {
            Label l = new Label();
            l.UseMnemonic = false;
            l.Text = Lang.T(text);
            l.ForeColor = Ink;
            l.TextAlign = ContentAlignment.MiddleRight;
            l.SetBounds(LabelX, _y, LabelW, 24);
            _panel.Controls.Add(l);
            return l;
        }

        private NumericUpDown AddNum(string label, int min, int max, int val, string tip)
        {
            RowLabel(label);
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.DecimalPlaces = 0;
            n.Value = Clamp(val, min, max);
            n.BackColor = FieldBg; n.ForeColor = Ink; n.BorderStyle = BorderStyle.FixedSingle;
            n.SetBounds(CtrlX, _y, 90, 24);
            n.ValueChanged += delegate { OnChanged(); };
            if (tip != null) Tip(n, tip);
            _panel.Controls.Add(n);
            _y += 30;
            return n;
        }

        // The internet target. Taken when the box is left (Enter is OK, which takes it too), and shown back
        // as it was understood: an address in its usual form, and the default for anything that is neither
        // an address nor a host name.
        private TextBox AddText(string label, string val, string tip)
        {
            RowLabel(label);
            TextBox t = new TextBox();
            t.Text = val ?? "";
            t.BackColor = FieldBg; t.ForeColor = Ink; t.BorderStyle = BorderStyle.FixedSingle;
            t.SetBounds(CtrlX, _y, 200, 24);
            t.Leave += delegate { TargetTaken(t); };
            if (tip != null) Tip(t, tip);
            _panel.Controls.Add(t);
            _y += 30;
            return t;
        }

        private void TargetTaken(TextBox t)
        {
            string clean = ConnectionMonitor.CleanTarget(t.Text);
            if (t.Text != clean) t.Text = clean;
            OnChanged();
        }

        private NumericUpDown GraphNum(int x, double val)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = 0; n.Maximum = (decimal)Settings.MaxGraphScale; n.DecimalPlaces = 0;
            n.Value = (decimal)Clamp((int)val, 0, (int)Settings.MaxGraphScale);
            n.BackColor = FieldBg; n.ForeColor = Ink; n.BorderStyle = BorderStyle.FixedSingle;
            n.SetBounds(x, _y, 66, 24);
            n.ValueChanged += delegate { OnChanged(); };
            _panel.Controls.Add(n);
            return n;
        }

        // A number with decimals (a price): AddNum's box with decimal places and a step to match.
        private NumericUpDown AddDecimal(string label, double val, int decimals, double max, string tip)
        {
            RowLabel(label);
            NumericUpDown n = new NumericUpDown();
            n.DecimalPlaces = decimals;
            n.Minimum = 0; n.Maximum = (decimal)max;
            n.Increment = 0.1m;
            n.Value = (decimal)Math.Max(0, Math.Min(max, val));
            n.BackColor = FieldBg; n.ForeColor = Ink; n.BorderStyle = BorderStyle.FixedSingle;
            n.SetBounds(CtrlX, _y, 90, 24);
            n.ValueChanged += delegate { OnChanged(); };
            if (tip != null) Tip(n, tip);
            _panel.Controls.Add(n);
            _y += 30;
            return n;
        }

        private TextBox AddText(string label, string val, int maxLength, string tip)
        {
            RowLabel(label);
            TextBox t = new TextBox();
            t.MaxLength = maxLength;
            t.Text = val ?? "";
            t.BackColor = FieldBg; t.ForeColor = Ink; t.BorderStyle = BorderStyle.FixedSingle;
            t.SetBounds(CtrlX, _y, 90, 24);
            t.TextChanged += delegate { OnChanged(); };
            if (tip != null) Tip(t, tip);
            _panel.Controls.Add(t);
            _y += 30;
            return t;
        }

        private Button AddColor(string label, Color c)
        {
            RowLabel(label);
            Button b = new Button();
            b.SetBounds(CtrlX, _y, 90, 24);
            b.BackColor = c;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Theme.Border;
            Label hex = new Label();
            hex.SetBounds(CtrlX + 100, _y + 3, 70, 20);
            hex.ForeColor = Dim;
            hex.Text = Hex(c);
            b.Click += delegate { if (PickColor(b)) { hex.Text = Hex(b.BackColor); OnChanged(); } };
            _panel.Controls.Add(b);
            _panel.Controls.Add(hex);
            _y += 30;
            return b;
        }

        // A two-or-more-way choice. Used where a checkbox hid what the unchecked state meant:
        // "Network in bytes" and "Show in °F" never said what you got by leaving them off.
        private ComboBox AddChoice(string label, string[] items, int index, string tip)
        {
            string[] shown = new string[items.Length];
            for (int i = 0; i < items.Length; i++) shown[i] = Lang.T(items[i]);
            return AddRawChoice(label, shown, index, tip);
        }

        // For entries that are already in the right language (built with Lang.F, say).
        private ComboBox AddRawChoice(string label, string[] items, int index, string tip)
        {
            RowLabel(label);
            ComboBox c = new ComboBox();
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.Flat;
            c.BackColor = FieldBg; c.ForeColor = Ink;
            int widest = 0;
            for (int i = 0; i < items.Length; i++)
            {
                string t = items[i];
                c.Items.Add(t);
                widest = Math.Max(widest, TextRenderer.MeasureText(t, Font).Width);
            }
            c.SelectedIndex = (index >= 0 && index < items.Length) ? index : 0;
            // As wide as the longest choice needs (plus the arrow), so a translation is not cut off.
            c.SetBounds(CtrlX, _y, Math.Min(280, Math.Max(170, widest + 34)), 24);
            c.SelectedIndexChanged += delegate { OnChanged(); };
            if (tip != null) Tip(c, tip);
            _panel.Controls.Add(c);
            _y += 30;
            return c;
        }

        // Group heading inside a page, so a long list of rows reads as sections rather than a wall.
        private Font _headerFont;

        private void GroupHeader(string text)
        {
            if (_headerFont == null) _headerFont = new Font(Font.FontFamily, Font.Size - 0.5f, FontStyle.Bold);
            _y += 6;
            Label l = RawLabel(LabelX, _y, 300, Lang.T(text).ToUpperInvariant(), Accent);
            l.Font = _headerFont;   // one font for every header, not one per header
            _y += 24;
        }

        private CheckBox AddCheck(string label, bool val, string tip)
        {
            RowLabel(label);
            CheckBox c = new CheckBox();
            c.Checked = val;
            c.ForeColor = Ink;
            c.FlatStyle = FlatStyle.Flat;
            c.SetBounds(CtrlX, _y + 1, 22, 22);
            c.CheckedChanged += delegate { OnChanged(); };
            if (tip != null) Tip(c, tip);
            _panel.Controls.Add(c);
            _y += 30;
            return c;
        }

        private bool PickColor(Button b)
        {
            using (ColorDialog cd = new ColorDialog())
            {
                cd.Color = b.BackColor;
                cd.FullOpen = true;
                if (cd.ShowDialog(this) == DialogResult.OK) { b.BackColor = cd.Color; return true; }
            }
            return false;
        }

        private Button SmallButton(string text, int x, int y)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, 32, 32);
            StyleButton(b);
            return b;
        }

        private static void StyleButton(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Theme.ButtonBack;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.BorderColor = Theme.Border;
        }

        private static string Hex(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        private static int Clamp(int v, int lo, int hi) { if (v < lo) return lo; if (v > hi) return hi; return v; }

        private sealed class SecItem
        {
            public readonly string Key;
            public SecItem(string key) { Key = key; }
            public override string ToString() { return Settings.DisplayName(Key); }
        }
    }
}
