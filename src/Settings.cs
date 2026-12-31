using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace LoadView
{
    // All persisted configuration, stored as a tiny INI in %APPDATA%\LoadView\settings.ini.
    // Missing/corrupt values fall back to defaults. Sizes are base pixels at 96 dpi (scaled
    // at layout); font sizes are in points; colors are hex RRGGBB.
    internal sealed class Settings
    {
        // ---- section keys (also the canonical/default order) ----
        public const string SecClock = "clock";
        public const string SecCpu = "cpu";
        public const string SecGpu = "gpu";
        public const string SecMem = "mem";
        public const string SecDisk = "disk";
        public const string SecNet = "net";
        public const string SecNetTotals = "nettotals";
        public const string SecData = "data";
        public const string SecTopCpu = "topcpu";
        public const string SecTopRam = "topram";
        public const string SecTopGpu = "topgpu";
        public const string SecTopVram = "topvram";
        public const string SecTopDisk = "topdisk";
        public const string SecTopNet = "topnet";
        public const string SecDrives = "drives";
        public const string SecIp = "ip";
        public const string SecFooter = "footer";
        public const string SecTemps = "temps";
        public const string SecFans = "fans";
        public const string SecBattery = "battery";
        public const string SecPower = "power";
        public const string SecConn = "conn";
        public const string SecMic = "mic";

        public static readonly string[] AllSections = new string[]
        {
            SecClock, SecMic, SecTemps, SecFans, SecBattery, SecCpu, SecGpu, SecMem, SecDisk, SecNet, SecPower,
            SecNetTotals, SecData, SecTopCpu, SecTopRam, SecTopGpu, SecTopVram, SecTopDisk, SecTopNet, SecDrives, SecIp, SecConn, SecFooter
        };

        // Sections added after a release: an existing settings.ini has an order= line without them,
        // and appending would bury them at the bottom. These go in right after the clock instead,
        // which is where they belong by default.
        // BATTERIES (4.0.0) follows them the same way. The microphone and camera (4.2.0) go first, right
        // under the clock: a line that is only there while something listens, and worth seeing then.
        private static readonly string[] AfterClock = new string[] { SecMic, SecTemps, SecFans, SecBattery };
        // Likewise the 3.3.0 process lists go in after TOP RAM, with the other two, and TOP NET (3.5.0)
        // after them. TOP VRAM (4.2.0) goes in after TOP GPU.
        private static readonly string[] AfterTopRam = new string[] { SecTopGpu, SecTopVram, SecTopDisk, SecTopNet };
        // POWER (after 4.1.2) goes in right after NET, wherever the user has put that, rather than at the
        // bottom. An existing settings.ini also gets it switched off (see LoadFrom).
        private static readonly string[] AfterNet = new string[] { SecPower };
        // CONNECTION (4.2.0) goes in after the IP addresses, the other section about the network itself.
        private static readonly string[] AfterIp = new string[] { SecConn };
        // DATA (4.4.0) goes in right after NET totals, with the other figures of what the network moved.
        private static readonly string[] AfterNetTotals = new string[] { SecData };

        // window / position
        public bool HasPosition;
        public int X;
        public int Y;
        public double Opacity = 0.9;

        // appearance
        public ThemeMode Theme = ThemeMode.System;
        public UiLanguage Language = UiLanguage.System;
        public DayLanguage DayLanguage = DayLanguage.System;

        // layout
        public int Width = 250;
        public int GraphHeight = 120;
        public int DriveRowHeight = 50;
        public List<string> Order = new List<string>(AllSections);

        // Remembered window position per display signature (resolution/layout) -> {x,y}.
        public Dictionary<string, int[]> Positions = new Dictionary<string, int[]>();

        // Docking (side + whether the strip is reserved), remembered per display signature exactly like
        // the position: a laptop on its own screen and the same laptop docked to a monitor are
        // different setups. DockEverywhere replaces the per-setup choice with one for all of them.
        public Dictionary<string, DockChoice> Docks = new Dictionary<string, DockChoice>();
        public bool DockEverywhere = false;
        public DockChoice DockAll = DockChoice.None;

        // Taskbar meter (see TaskbarMeter). MeterItems is the readings to show, in order; an empty
        // list is a real choice (nothing ticked), so a missing key and an empty one load differently.
        // HideOverlay only counts while the meter is on - the overlay never disappears with nothing
        // left on screen to bring it back from but the tray icon.
        public bool MeterOn = false;
        public MeterPlace MeterPlace = MeterPlace.InTaskbar;
        public List<string> MeterItems = new List<string>(TaskbarMeter.DefaultItems);
        public float MeterTextSize = 9f;
        public MeterStyle MeterStyle = MeterStyle.Text;
        // Which taskbar (the main one by default, as before there was a choice) and where along it.
        // Keeping clear of the buttons is on by default: it is the old place beside the notification
        // area for as long as the buttons leave room there, and it stops the meter covering them when
        // they do not. Off, the meter goes exactly where 4.1 put it and nothing looks at the buttons.
        // Position only counts while it is on.
        public MeterDisplay MeterDisplay = MeterDisplay.Main;
        public bool MeterAvoid = true;
        public MeterPosition MeterPosition = MeterPosition.Auto;
        public bool HideOverlay = false;

        // clock / date / weekday
        public bool ShowSeconds = false;
        public float ClockSize = 50f;
        public float DateSize = 20f;
        public float DaySize = 25f;
        public bool DateBold = true;
        public bool DayBold = true;
        public Color ClockColor = Color.FromArgb(255, 255, 255);
        public Color DateColor = Color.FromArgb(232, 232, 237);
        public Color DayColor = Color.FromArgb(255, 255, 128);

        // temperature tiles. TempTiles empty = show every sensor found, which is what makes the
        // section useful with no configuration at all; the moment the user unticks one, the explicit
        // list takes over. Stored as sensor IDs, never indexes.
        public List<string> TempTiles = new List<string>();
        public List<string> FanTiles = new List<string>();
        // Chipset temperatures and fan speeds need the driver AND this second, separate opt-in,
        // because reading them means letting the library probe the SuperIO / embedded controller.
        public bool WideSensors = false;
        public int TileHeight = 46;
        public int TileColumns = 0;          // 0 = fit as many as the width allows
        public float TileLabelSize = 8f;
        public float TileValueSize = 13f;
        public bool TilesFill = false;       // stretch the tiles to fill the row instead of squares

        // Batteries (see BatteryProvider). BatteryTiles works like TempTiles: empty = every battery
        // found. BatteryLowPct is where a tile turns red (0 = never); BatteryLogitech lets the reader
        // talk HID++ to Logitech receivers, which is the one source that sends anything to a device.
        public List<string> BatteryTiles = new List<string>();
        public int BatteryLowPct = 20;
        public bool BatteryLogitech = true;
        // The other makers' own protocols (Razer, SteelSeries, ...): experimental, see VendorBattery.
        public bool BatteryVendors = true;
        // AirPods and Beats, from the broadcast they send for iPhones (see AppleBattery). Off for now: it
        // is experimental, not yet tried on real AirPods, and it has the PC listen for Bluetooth
        // advertisements, which is for the user to choose.
        public bool BatteryApple = false;

        // Sections folded to a single row (see Fold), by section key: graphs and process lists.
        public List<string> Collapsed = new List<string>();
        public static readonly string[] GraphSections = { SecCpu, SecGpu, SecMem, SecDisk, SecNet, SecPower };
        public static readonly string[] FoldableSections =
            { SecCpu, SecGpu, SecMem, SecDisk, SecNet, SecPower, SecTopCpu, SecTopRam, SecTopGpu, SecTopVram, SecTopDisk, SecTopNet };

        // drives
        public float DriveLabelSize = 9f;
        public bool DriveLabelBold = false;
        // The health line of each drive that reports one, under DRIVES (see DiskHealth). Only when a drive
        // reports a problem by default: a healthy drive costs no room on the overlay - its figures are in
        // the hover text of its temperature tile and on the Drives & processes page - while a drive in
        // trouble, or worn, cannot go unnoticed. Always is a line for every such drive; Off reads nothing
        // for the overlay (a notification rule still can).
        public DiskHealthShow DiskHealthLines = DiskHealthShow.Problems;

        // process lists / IP / net-totals text size
        public float ListSize = 11f;
        public int TopRows = 5;                // rows in each top-process list
        // Who really uses the memory (see AppGroups). On by default: they make the lists answer the
        // question people actually ask - which app - and both off is the lists exactly as before.
        public bool GroupByApp = true;         // helpers under the app that started them, apps' own names
        public bool WindowsAsOne = true;       // Windows' own processes as one line in TOP RAM and TOP VRAM
        // "enough" / "tight" beside TOP RAM's heading (see RamVerdict). On by default: it is one dim
        // word, and it only turns orange when Windows has really been short of memory.
        public bool ShowRamVerdict = true;
        public float IpSize = 11f;
        public float NetTotalsSize = 12f;

        // Data used this billing period (see DataUsage), shown by the DATA section, which is off by
        // default (see ShowData). The period starts on this day of the month, 1 to 28 so that every month
        // has it; 1 is a calendar month, which is what a plan without a stated day means. No limit by
        // default (0): most connections have none, and with none the section just counts. Every
        // connection counts by default; metered only is for a phone's hotspot or a mobile plan beside an
        // ordinary home connection. Today and the projection are on - two short figures on one line;
        // the last period is off, being history rather than something to act on.
        public int DataStartDay = 1;
        public double DataCapGb = 0;
        public bool DataMeteredOnly = false;
        public int DataApps = 3;
        public bool DataToday = true;
        public bool DataProjection = true;
        public bool DataLast = false;
        public float DataSize = 11f;

        // network
        public bool NetUnitBytes = true;       // true: MB/s & kB/s ; false: Mbps & Kbps
        public bool ExternalIpEnabled = true;
        public int IpLanRefreshSec = 10;
        public int IpWanRefreshSec = 600;      // how often this PC asks for it: its own (see PerPcKeys)
        public bool ShowWanCountry = false;    // show the country of the WAN IP under WAN
        public bool ShowWanFlag = false;       // show the country flag next to it

        // Connection quality (see ConnectionMonitor): what is pinged, how often, and what counts as bad.
        // The internet target every 5 s: a third party's server, and data on a metered line (about 2 MB
        // a day), so not more often than it takes to see an outage well inside the half minute before
        // "connection lost" is told; the router, local and free, every 2 s regardless. 100 ms and 2 %
        // are where a call or a game starts to suffer; the router's own ping is never judged by its
        // time (routers answer pings to themselves last). The extras are cheap - the link details are a
        // look at the network every 10 s, the badge comes with it - so they are on; the log writes a
        // line only when an outage ends. The target and how often it is pinged are each PC's own, like
        // whether it pings at all (see PerPcKeys).
        public string ConnTarget = ConnectionMonitor.DefaultTarget;
        public int ConnIntervalSec = 5;
        public int ConnRedMs = 100;
        public int ConnRedLossPct = 2;
        public bool ConnLink = true;
        public bool ConnVpn = true;
        public bool ConnLog = true;
        public float ConnSize = 10f;

        // temperatures
        public bool TempFahrenheit = false;        // false: show °C, true: show °F
        // (ShowCpuTemp / ShowGpuTemp are gone: temperatures had been appended to the CPU and GPU graph
        // headers, which duplicated the tile section that now owns them.)
        // A reading at or above its threshold shows in red; 0 = no highlight for that component.
        // One threshold per kind of component, because they do not share a normal range: a CPU at
        // 70 °C is unremarkable, a hard disk at 70 °C is not. Suggested starting points, used to
        // pre-fill the dialog, are in HotDefaults below.
        public double TempHotCpuC = 0;
        public double TempHotGpuC = 0;
        public double TempHotDiskC = 0;
        public double TempHotOtherC = 0;
        public bool AccurateCpuTempDriver = false; // opt-in: kernel-driver CPU temp (downloaded on enable)
        // A laptop's discrete GPU switches off while nothing uses it, and asking it for its temperature
        // is reported to switch it back on (see GpuDevices). Off by default: LoadView leaves it asleep and its tile
        // shows a moon. On reads it anyway, as LoadView did up to 4.1, which keeps it awake and
        // shortens the battery - for someone on mains power who wants the number regardless.
        public bool ReadSleepingGpu = false;

        // What each component is offered as a starting threshold. CPU and GPU sit near where the chip
        // itself starts throttling; disks are far lower because they run cooler and mind it more (an
        // NVMe drive typically declares its own warning at ~83 °C, so 55 means "worth a look", not
        // "failing"); Other covers chipset and board sensors.
        public static double HotDefault(SensorClass c)
        {
            if (c == SensorClass.Cpu) return 90;
            if (c == SensorClass.Gpu) return 85;
            if (c == SensorClass.Disk) return 55;
            return 80;
        }

        public double HotFor(SensorClass c)
        {
            if (c == SensorClass.Cpu) return TempHotCpuC;
            if (c == SensorClass.Gpu) return TempHotGpuC;
            if (c == SensorClass.Disk) return TempHotDiskC;
            return TempHotOtherC;
        }

        // per-graph accent colors
        public Color CpuColor = Color.FromArgb(0x4F, 0x8C, 0xFF);
        public Color GpuColor = Color.FromArgb(0x36, 0xC7, 0x9B);
        public Color MemColor = Color.FromArgb(0xB0, 0x7C, 0xFF);
        public Color DiskColor = Color.FromArgb(0x6F, 0xD0, 0x57);
        public Color NetDownColor = Color.FromArgb(0x57, 0xD0, 0x6F); // download = green
        public Color NetUpColor = Color.FromArgb(0xE0, 0x5A, 0x5A);   // upload = red
        public Color PowerColor = Color.FromArgb(0xF2, 0xB1, 0x34);   // amber, unlike any other graph

        // per-graph ceiling (0 = auto / 100 for % graphs) and red-alert threshold (0 = off)
        // POWER is in watts, which differ by an order of magnitude between a laptop and a gaming desktop,
        // so it scales itself and has no alert until one is chosen.
        public double CpuMax = 100, GpuMax = 100, MemMax = 100, DiskMax = 100, NetMax = 0, PowerMax = 0;
        public double CpuAlert = 90, GpuAlert = 90, MemAlert = 90, DiskAlert = 90, NetAlert = 0, PowerAlert = 0;

        // The CPU graph's header: the real clock speed beside the usage, and an orange badge while
        // Windows holds the processor below its nominal performance (see CpuThrottleTracker). Both on:
        // they cost one more counter in a query that is read anyway, and the badge only appears when it
        // has something to say.
        public bool CpuClock = true;
        public bool CpuLimitBadge = true;

        // POWER (see PowerMath): what counts towards the total, an estimate for the rest of the PC (0 =
        // none, and the total says it is only the parts it lists), and the running cost - its own switch,
        // so it is remembered whatever the price, and the price of a kWh (no line without one).
        // PowerCurrency empty = the symbol of the Windows region.
        public bool PowerCpu = true;
        public bool PowerGpu = true;
        public bool PowerBattery = true;
        public int PowerRestW = 0;
        public bool PowerCostOn = false;
        public double PowerPrice = 0;
        public string PowerCurrency = "";
        public bool PowerCostHour = true;
        public bool PowerCostDay = true;
        public bool PowerCostMonth = true;

        // behavior
        public bool AlwaysOnTop = true;
        public bool Locked;
        public int RefreshMs = 1000;
        public bool DebugLog = false;
        public bool CheckUpdates = true;   // ask GitHub for a newer release (see UpdateCheck)
        // The internet connections have been put to the user once (see NetworkPrompt). Per machine,
        // like the position: a defaults.ini carried to another PC does not answer for its user.
        public bool NetworkAsked = false;
        // The LoadView version whose helper the antivirus would not let start ("" = none): that version
        // starts it - and offers its setup - no more by itself until Try again (see OverlayForm.
        // RememberBlocked). Per machine for the same reason as NetworkAsked, so it stays out of
        // defaults.ini; the overlay alone writes it.
        public string HelperBlocked = "";

        // The sync folder (Settings > Advanced; see SettingsSync): a folder a cloud drive or a NAS keeps the
        // same on the user's PCs, where the portable part of the settings is kept in one file. All four are
        // this PC's own - the folder can be on another drive on each PC - so they never go into that file,
        // an export or defaults.ini. Seen: when the file this PC last took in or wrote was saved; Pending:
        // when this PC's own change was made that the folder has not had yet ("" = none). Both UTC, "o".
        public bool SyncOn = false;
        public string SyncFolder = "";
        public string SyncSeen = "";
        public string SyncPending = "";
        // Not saved: Settings has just chosen the sync folder (again), and whose settings go on - the folder's
        // (Seen: their time; Base: their portable part as taken in, so that a change made after it in the
        // same dialog still counts as this PC's own) or this PC's. The sync starts afresh from that, once
        // (see SettingsSync.Update).
        public SyncStart SyncStart = SyncStart.None;
        public string SyncBase;

        // Notifications (see Notifier): a master switch, then a switch per rule with its number.
        // On by default are the ones Windows itself never tells: a wireless device running flat, a
        // drive filling up, a temperature tile that stays red. None of them reads anything LoadView
        // does not read already. The laptop rules are off because the charge limit is a habit only
        // some people want and Windows already warns about a low battery; a changed public IP is news
        // only to someone who watches it (a VPN user). CPU throttling is on, but its rule only exists
        // while something feeds it the reading. The drive health rules are on: a drive about to fail is
        // the one warning nobody wants to have missed, and each problem is told once, restarts included.
        public bool NotifyOn = true;
        public bool NotifyDeviceBattery = true;
        public int NotifyDeviceBatteryPct = 15;      // told below this
        public bool NotifyLaptopFull = false;
        public int NotifyLaptopFullPct = 80;         // told at this or above, on the charger
        public bool NotifyLaptopLow = false;
        public int NotifyLaptopLowPct = 20;          // told below this, on battery
        public bool NotifyHot = true;                // at the Highlight when hot temperatures...
        public int NotifyHotSec = 30;                // ...for this long
        public bool NotifyDriveFull = true;
        public int NotifyDriveFreePct = 10;          // told below this much free space...
        public int NotifyDriveFreeGb = 20;           // ...and below this much: 10 % of 2 TB is plenty
        public bool NotifyIpChange = false;
        public bool NotifyThrottle = true;
        public int NotifyThrottleSec = 60;
        public bool NotifyDiskHealth = true;         // a drive reports a problem itself, or 90 % wear
        public bool NotifyDiskErrors = true;         // a drive counts more media / uncorrectable errors
        // The connection rules watch the CONNECTION section's pings, so they have nothing to watch until
        // it (or the meter's PING) is switched on. Lost is on: it is the one Windows only shows as a
        // changed tray icon. High ping is off: a slow evening is something to see, not to be told.
        public bool NotifyConnLost = true;
        public int NotifyConnLostSec = 30;
        public bool NotifyHighPing = false;
        public int NotifyHighPingSec = 60;
        // An app starting to use the microphone or the camera. Off: the section already shows it, and
        // during a day of calls a notice for every one would be noise; on, for someone who wants to know
        // whenever anything starts listening.
        public bool NotifyMic = false;
        public bool NotifyCam = false;
        // At 80 % and at 100 % of the data limit, once per period each. On: it only has something to
        // watch once a limit is set, which is a request to be told.
        public bool NotifyDataCap = true;

        // The microphone and camera section (see MicWatch, MicPanel), and the meter's reading of it. The
        // camera too by default: a call is both. The mute state always, even with nothing listening, is
        // for someone who mutes with a button and wants to see it - off, the section is only there while
        // something listens or films. A click muting it is off so that a click on the overlay keeps doing
        // what it always did. The apps that listen all the time to process the sound (NVIDIA Broadcast,
        // Krisp, ...) are left out by default, or the line would never go away; MicIgnore is the user's own
        // list of exe names, comma-separated.
        public bool MicCamera = true;
        public bool MicAlways = false;
        public bool MicClickMute = false;
        public bool MicIgnoreAlways = true;
        public string MicIgnore = "";

        // History (see HistoryRecorder): what the graphs showed, kept on this PC so a click on a graph can
        // show what happened while nobody was looking. Off by default (the owner's choice for 4.4.0): it
        // keeps the busiest apps' names in a file on the PC, and nobody should find a PC - a work PC, say -
        // recording that without having switched it on. Switched on, it reads nothing new, costs a few
        // microseconds a tick and a small write every minute, and stays in a file of about a megabyte in
        // %LOCALAPPDATA%. 30 days answer "since when?"; the busiest apps are part of
        // it ("procs") and can be left out on their own. HistoryItems works like MeterItems: an empty
        // list is a real choice. HistoryClick: a click on a graph opens it (the menu always can). All but
        // HistoryClick stay on each PC when settings go to another (see PerPcKeys).
        public const int DefaultHistoryDays = 30;
        public static readonly int[] HistoryDayChoices = { 7, 30, 90 };
        public bool HistoryOn = false;
        public int HistoryDays = DefaultHistoryDays;
        public List<string> HistoryItems = new List<string>(HistoryCh.AllItems);
        public bool HistoryClick = true;

        // section visibility
        public bool ShowClock = true;
        public bool ShowCpu = true;
        public bool ShowGpu = true;
        public bool ShowMem = true;
        public bool ShowDisk = true;
        public bool ShowNet = true;
        public bool ShowNetTotals = true;
        public bool ShowTopCpu = true;
        public bool ShowTopRam = true;
        public bool ShowTopGpu = true;
        // Off by default: a specialist's list, and on most laptops (graphics in the processor) it shows
        // a share of the same main memory TOP RAM already covers. A new section showing up uninvited
        // would also make everyone's overlay taller after the update.
        public bool ShowTopVram = false;
        public bool ShowTopDisk = true;
        // Off by default: a new section showing up uninvited would make everyone's overlay taller after
        // the update, and the figure matters most to people on a metered plan, who will look for it.
        public bool ShowData = false;
        // Off by default: it needs the helper that runs with system rights, so it is switched on
        // knowingly, and switching it on is what asks for the one-time setup. Off also stops the trace. Each
        // PC's own: another PC's settings never switch it on (see PerPcKeys).
        public bool ShowTopNet = false;
        public bool ShowDrives = true;
        public bool ShowIp = true;
        public bool ShowFooter = true;
        // On by default: the panel reports zero height when no sensor is readable, so a machine with
        // nothing to show simply never displays the section rather than an empty frame.
        public bool ShowTemps = true;
        public bool ShowFans = true;
        // On by default for the same reason: no battery, no section. Each PC's own (see PerPcKeys): shown, it
        // has the PC ask its devices for their batteries.
        public bool ShowBattery = true;
        // And again: with no energy meter, graphics driver or battery to read, there is no section. Most
        // Intel PCs and every NVIDIA card have one, and a reading that has to be found in Settings first
        // is one hardly anybody sees. On for a fresh start only, though: an existing settings.ini without
        // the key gets it off (see LoadFrom), so an update does not grow someone's arranged overlay by a
        // whole graph unasked.
        public bool ShowPower = true;
        // Off by default: it is the one section that sends something on the network by itself all the
        // time - pings to the router and to the internet target - so it is switched on knowingly, and
        // switching it off stops the pings.
        public bool ShowConn = false;
        // Off by default: switched on knowingly, on the Microphone & camera page. Off, LoadView does not
        // look at the microphone or the camera at all (unless the meter or a notification asks for it).
        public bool ShowMic = false;

        public Settings Clone()
        {
            Settings s = (Settings)MemberwiseClone();
            s.Order = new List<string>(Order);          // deep-copy the mutable lists
            s.TempTiles = new List<string>(TempTiles);
            s.FanTiles = new List<string>(FanTiles);
            s.BatteryTiles = new List<string>(BatteryTiles);
            s.Positions = new Dictionary<string, int[]>();
            foreach (KeyValuePair<string, int[]> e in Positions)
                s.Positions[e.Key] = new int[] { e.Value[0], e.Value[1] };
            s.Docks = new Dictionary<string, DockChoice>(Docks);
            s.MeterItems = new List<string>(MeterItems);
            s.Collapsed = new List<string>(Collapsed);
            s.HistoryItems = new List<string>(HistoryItems);
            return s;
        }

        public DockChoice DockFor(string sig)
        {
            if (DockEverywhere) return DockAll;
            DockChoice c;
            return (sig != null && Docks.TryGetValue(sig, out c)) ? c : DockChoice.None;
        }

        public void SetDock(string sig, DockChoice c)
        {
            if (DockEverywhere) { DockAll = c; return; }
            if (string.IsNullOrEmpty(sig)) return;
            if (c.Side == DockSide.Off) Docks.Remove(sig);
            else Docks[sig] = c;
        }

        public bool TryGetPos(string sig, out int x, out int y)
        {
            int[] v;
            if (sig != null && Positions.TryGetValue(sig, out v) && v != null && v.Length == 2)
            { x = v[0]; y = v[1]; return true; }
            x = 0; y = 0; return false;
        }

        public void SetPos(string sig, int x, int y)
        {
            if (!string.IsNullOrEmpty(sig)) Positions[sig] = new int[] { x, y };
        }

        public bool GetShow(string key)
        {
            switch (key)
            {
                case SecClock: return ShowClock;
                case SecCpu: return ShowCpu;
                case SecGpu: return ShowGpu;
                case SecMem: return ShowMem;
                case SecDisk: return ShowDisk;
                case SecNet: return ShowNet;
                case SecNetTotals: return ShowNetTotals;
                case SecData: return ShowData;
                case SecTopCpu: return ShowTopCpu;
                case SecTopRam: return ShowTopRam;
                case SecTopGpu: return ShowTopGpu;
                case SecTopVram: return ShowTopVram;
                case SecTopDisk: return ShowTopDisk;
                case SecTopNet: return ShowTopNet;
                case SecDrives: return ShowDrives;
                case SecIp: return ShowIp;
                case SecFooter: return ShowFooter;
                case SecTemps: return ShowTemps;
                case SecFans: return ShowFans;
                case SecBattery: return ShowBattery;
                case SecPower: return ShowPower;
                case SecConn: return ShowConn;
                case SecMic: return ShowMic;
            }
            return false;
        }

        public void SetShow(string key, bool v)
        {
            switch (key)
            {
                case SecClock: ShowClock = v; break;
                case SecCpu: ShowCpu = v; break;
                case SecGpu: ShowGpu = v; break;
                case SecMem: ShowMem = v; break;
                case SecDisk: ShowDisk = v; break;
                case SecNet: ShowNet = v; break;
                case SecNetTotals: ShowNetTotals = v; break;
                case SecData: ShowData = v; break;
                case SecTopCpu: ShowTopCpu = v; break;
                case SecTopRam: ShowTopRam = v; break;
                case SecTopGpu: ShowTopGpu = v; break;
                case SecTopVram: ShowTopVram = v; break;
                case SecTopDisk: ShowTopDisk = v; break;
                case SecTopNet: ShowTopNet = v; break;
                case SecDrives: ShowDrives = v; break;
                case SecIp: ShowIp = v; break;
                case SecFooter: ShowFooter = v; break;
                case SecTemps: ShowTemps = v; break;
                case SecFans: ShowFans = v; break;
                case SecBattery: ShowBattery = v; break;
                case SecPower: ShowPower = v; break;
                case SecConn: ShowConn = v; break;
                case SecMic: ShowMic = v; break;
            }
        }

        public static string DisplayName(string key)
        {
            return Lang.T(EnglishName(key));
        }

        private static string EnglishName(string key)
        {
            switch (key)
            {
                case SecClock: return "Clock";
                case SecCpu: return "CPU graph";
                case SecGpu: return "GPU graph";
                case SecMem: return "MEM graph";
                case SecDisk: return "DISK graph";
                case SecNet: return "NET graph";
                case SecNetTotals: return "Net totals";
                case SecData: return "Data usage";
                case SecTopCpu: return "Top CPU";
                case SecTopRam: return "Top RAM";
                case SecTopGpu: return "Top GPU";
                case SecTopVram: return "Top VRAM";
                case SecTopDisk: return "Top disk";
                case SecTopNet: return "Top network";
                case SecDrives: return "Drives";
                case SecIp: return "IP addresses";
                case SecFooter: return "Date / weekday";
                case SecTemps: return "Temperatures";
                case SecFans: return "Fans";
                case SecBattery: return "Batteries";
                case SecPower: return "POWER graph";
                case SecConn: return "Connection";
                case SecMic: return "Microphone & camera";
            }
            return key;
        }

        private static string Dir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LoadView");
        }

        private static string FilePath() { return Path.Combine(Dir(), "settings.ini"); }
        private static string DefaultsPath() { return Path.Combine(Dir(), "defaults.ini"); }

        // Active settings -> defaults.ini fallback (lets you carry a preferred config across
        // machines and "reset to defaults" return to it) -> built-in defaults.
        public static Settings Load()
        {
            string p = FilePath();
            return File.Exists(p) ? LoadFrom(p) : LoadDefaults();
        }

        public static Settings LoadDefaults()
        {
            string p = DefaultsPath();
            return File.Exists(p) ? LoadFrom(p) : new Settings();
        }

        private static Settings LoadFrom(string path)
        {
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch { return new Settings(); }
            return FromKv(ReadKv(lines));
        }

        // "key=value" lines, keys lower case; comment lines (";" or "#") and lines without a key skipped.
        internal static Dictionary<string, string> ReadKv(IEnumerable<string> lines)
        {
            Dictionary<string, string> kv = new Dictionary<string, string>();
            foreach (string line in lines)
            {
                if (line == null) continue;
                string t = line.TrimStart();
                if (t.StartsWith(";") || t.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();
                if (key.Length > 0) kv[key] = val;
            }
            return kv;
        }

        // The settings a file's keys make, every value checked and clamped as it is read: a key that is
        // missing keeps its default, an unknown one is ignored.
        internal static Settings FromKv(Dictionary<string, string> kv)
        {
            Settings s = new Settings();
            bool hx = false, hy = false;
            s.X = GetInt(kv, "x", s.X, ref hx);
            s.Y = GetInt(kv, "y", s.Y, ref hy);
            s.HasPosition = hx && hy;
            s.Opacity = GetDouble(kv, "opacity", s.Opacity);

            s.Theme = ParseTheme(GetString(kv, "theme", "system"));
            s.Language = Lang.ParseUi(GetString(kv, "language", "system"));
            s.DayLanguage = Lang.ParseDay(GetString(kv, "daylanguage", "system"));
            // 3.1.0 could only reserve, and only left or right: "reserveall=right" is a dock that
            // reserves. The newer keys win where both exist.
            DockSide legacyAll = ParseSide(GetString(kv, "reserveall", "off"));
            s.DockEverywhere = GetBool(kv, "dockeverywhere", GetBool(kv, "reserveeverywhere", s.DockEverywhere));
            s.DockAll = kv.ContainsKey("dockall") ? ParseDock(kv["dockall"]) : new DockChoice(legacyAll, true);
            s.MeterOn = GetBool(kv, "meteron", s.MeterOn);
            s.MeterPlace = GetString(kv, "meterplace", "taskbar").Trim().ToLowerInvariant() == "strip"
                ? MeterPlace.Strip : MeterPlace.InTaskbar;
            s.MeterItems = MeterList(GetString(kv, "meteritems", null));
            s.MeterTextSize = GetFloat(kv, "metertextsize", s.MeterTextSize);
            s.MeterStyle = GetString(kv, "meterstyle", "text").Trim().ToLowerInvariant() == "graphic"
                ? MeterStyle.Graphic : MeterStyle.Text;
            s.MeterDisplay = MeterDisplay.Parse(GetString(kv, "meterdisplay", "main"));
            s.MeterAvoid = GetBool(kv, "meteravoid", s.MeterAvoid);
            s.MeterPosition = ParsePosition(GetString(kv, "meterposition", "auto"));
            s.HideOverlay = GetBool(kv, "hideoverlay", s.HideOverlay);
            s.Width = GetInt(kv, "width", s.Width);
            s.GraphHeight = GetInt(kv, "graphheight", s.GraphHeight);
            s.DriveRowHeight = GetInt(kv, "driverowheight", s.DriveRowHeight);
            s.Order = NormalizeOrder(GetString(kv, "order", null));

            s.ShowSeconds = GetBool(kv, "showseconds", s.ShowSeconds);
            s.ClockSize = GetFloat(kv, "clocksize", s.ClockSize);
            s.DateSize = GetFloat(kv, "datesize", s.DateSize);
            s.DaySize = GetFloat(kv, "daysize", s.DaySize);
            s.DateBold = GetBool(kv, "datebold", s.DateBold);
            s.DayBold = GetBool(kv, "daybold", s.DayBold);
            s.ClockColor = GetColor(kv, "clockcolor", s.ClockColor);
            s.DateColor = GetColor(kv, "datecolor", s.DateColor);
            s.DayColor = GetColor(kv, "daycolor", s.DayColor);

            s.TempTiles = SplitList(GetString(kv, "temptiles", ""));
            s.FanTiles = SplitList(GetString(kv, "fantiles", ""));
            s.WideSensors = GetBool(kv, "widesensors", s.WideSensors);
            s.BatteryTiles = SplitList(GetString(kv, "batterytiles", ""));
            s.BatteryLowPct = GetInt(kv, "batterylow", s.BatteryLowPct);
            s.BatteryLogitech = GetBool(kv, "batterylogitech", s.BatteryLogitech);
            s.BatteryVendors = GetBool(kv, "batteryvendors", s.BatteryVendors);
            s.BatteryApple = GetBool(kv, "batteryapple", s.BatteryApple);
            s.TileHeight = GetInt(kv, "tileheight", s.TileHeight);
            s.TileColumns = GetInt(kv, "tilecolumns", s.TileColumns);
            s.TileLabelSize = GetFloat(kv, "tilelabelsize", s.TileLabelSize);
            s.TileValueSize = GetFloat(kv, "tilevaluesize", s.TileValueSize);
            s.TilesFill = GetBool(kv, "tilesfill", s.TilesFill);
            foreach (string k in SplitList(GetString(kv, "collapsed", "")))
                if (Array.IndexOf(FoldableSections, k.ToLowerInvariant()) >= 0 && !s.Collapsed.Contains(k.ToLowerInvariant()))
                    s.Collapsed.Add(k.ToLowerInvariant());

            s.DriveLabelSize = GetFloat(kv, "drivelabelsize", s.DriveLabelSize);
            s.DriveLabelBold = GetBool(kv, "drivelabelbold", s.DriveLabelBold);
            s.DiskHealthLines = ParseDiskHealth(GetString(kv, "diskhealth", null), s.DiskHealthLines);
            s.ListSize = GetFloat(kv, "listsize", s.ListSize);
            s.TopRows = GetInt(kv, "toprows", s.TopRows);
            s.GroupByApp = GetBool(kv, "groupbyapp", s.GroupByApp);
            s.WindowsAsOne = GetBool(kv, "windowsasone", s.WindowsAsOne);
            s.ShowRamVerdict = GetBool(kv, "ramverdict", s.ShowRamVerdict);
            s.IpSize = GetFloat(kv, "ipsize", s.IpSize);
            s.NetTotalsSize = GetFloat(kv, "nettotalssize", s.NetTotalsSize);
            s.DataStartDay = GetInt(kv, "datastartday", s.DataStartDay);
            s.DataCapGb = GetDouble(kv, "datacapgb", s.DataCapGb);
            s.DataMeteredOnly = GetBool(kv, "datameteredonly", s.DataMeteredOnly);
            s.DataApps = GetInt(kv, "dataapps", s.DataApps);
            s.DataToday = GetBool(kv, "datatoday", s.DataToday);
            s.DataProjection = GetBool(kv, "dataprojection", s.DataProjection);
            s.DataLast = GetBool(kv, "datalast", s.DataLast);
            s.DataSize = GetFloat(kv, "datasize", s.DataSize);

            s.NetUnitBytes = GetBool(kv, "netunitbytes", s.NetUnitBytes);
            s.ExternalIpEnabled = GetBool(kv, "externalip", s.ExternalIpEnabled);

            s.TempFahrenheit = GetBool(kv, "tempfahrenheit", s.TempFahrenheit);

            // Up to 3.0.5 one "temphotc" covered every component. A file that still has it, with the
            // highlight actually switched on, gets that value on all four -- the same behaviour as
            // before rather than a silent change to defaults the user never chose.
            double legacyHot = GetDouble(kv, "temphotc", 0);
            if (legacyHot > 0)
                s.TempHotCpuC = s.TempHotGpuC = s.TempHotDiskC = s.TempHotOtherC = legacyHot;
            s.TempHotCpuC = GetDouble(kv, "temphotcpuc", s.TempHotCpuC);
            s.TempHotGpuC = GetDouble(kv, "temphotgpuc", s.TempHotGpuC);
            s.TempHotDiskC = GetDouble(kv, "temphotdiskc", s.TempHotDiskC);
            s.TempHotOtherC = GetDouble(kv, "temphototherc", s.TempHotOtherC);
            s.AccurateCpuTempDriver = GetBool(kv, "accuratecputempdriver", s.AccurateCpuTempDriver);
            s.ReadSleepingGpu = GetBool(kv, "readsleepinggpu", s.ReadSleepingGpu);

            s.CpuColor = GetColor(kv, "cpucolor", s.CpuColor);
            s.GpuColor = GetColor(kv, "gpucolor", s.GpuColor);
            s.MemColor = GetColor(kv, "memcolor", s.MemColor);
            s.DiskColor = GetColor(kv, "diskcolor", s.DiskColor);
            s.NetDownColor = GetColor(kv, "netdowncolor", s.NetDownColor);
            s.NetUpColor = GetColor(kv, "netupcolor", s.NetUpColor);
            s.PowerColor = GetColor(kv, "powercolor", s.PowerColor);

            s.CpuMax = GetDouble(kv, "cpumax", s.CpuMax);
            s.GpuMax = GetDouble(kv, "gpumax", s.GpuMax);
            s.MemMax = GetDouble(kv, "memmax", s.MemMax);
            s.DiskMax = GetDouble(kv, "diskmax", s.DiskMax);
            s.NetMax = GetDouble(kv, "netmax", s.NetMax);
            s.PowerMax = GetDouble(kv, "powermax", s.PowerMax);

            s.CpuAlert = GetDouble(kv, "cpualert", s.CpuAlert);
            s.GpuAlert = GetDouble(kv, "gpualert", s.GpuAlert);
            s.MemAlert = GetDouble(kv, "memalert", s.MemAlert);
            s.DiskAlert = GetDouble(kv, "diskalert", s.DiskAlert);
            s.NetAlert = GetDouble(kv, "netalert", s.NetAlert);
            s.PowerAlert = GetDouble(kv, "poweralert", s.PowerAlert);

            s.CpuClock = GetBool(kv, "cpuclock", s.CpuClock);
            s.CpuLimitBadge = GetBool(kv, "cpulimitbadge", s.CpuLimitBadge);
            s.PowerCpu = GetBool(kv, "powercpu", s.PowerCpu);
            s.PowerGpu = GetBool(kv, "powergpu", s.PowerGpu);
            s.PowerBattery = GetBool(kv, "powerbattery", s.PowerBattery);
            s.PowerRestW = GetInt(kv, "powerrestw", s.PowerRestW);
            s.PowerPrice = GetDouble(kv, "powerprice", s.PowerPrice);
            s.PowerCostOn = GetBool(kv, "powercost", s.PowerPrice > 0);
            s.PowerCurrency = GetString(kv, "powercurrency", s.PowerCurrency).Trim();
            s.PowerCostHour = GetBool(kv, "powercosthour", s.PowerCostHour);
            s.PowerCostDay = GetBool(kv, "powercostday", s.PowerCostDay);
            s.PowerCostMonth = GetBool(kv, "powercostmonth", s.PowerCostMonth);

            s.AlwaysOnTop = GetBool(kv, "alwaysontop", s.AlwaysOnTop);
            s.Locked = GetBool(kv, "locked", s.Locked);
            s.RefreshMs = GetInt(kv, "refreshms", s.RefreshMs);
            s.DebugLog = GetBool(kv, "debuglog", s.DebugLog);
            s.CheckUpdates = GetBool(kv, "checkupdates", s.CheckUpdates);
            s.NetworkAsked = GetBool(kv, "networkasked", s.NetworkAsked);
            s.HelperBlocked = GetString(kv, "helperblocked", s.HelperBlocked).Trim();
            s.SyncOn = GetBool(kv, "syncon", s.SyncOn);
            s.SyncFolder = GetString(kv, "syncfolder", "");
            s.SyncSeen = Stamp(GetString(kv, "syncseen", ""));
            s.SyncPending = Stamp(GetString(kv, "syncpending", ""));
            s.IpLanRefreshSec = GetInt(kv, "iplanrefreshsec", s.IpLanRefreshSec);
            s.IpWanRefreshSec = GetInt(kv, "ipwanrefreshsec", s.IpWanRefreshSec);
            s.ShowWanCountry = GetBool(kv, "showwancountry", s.ShowWanCountry);
            s.ShowWanFlag = GetBool(kv, "showwanflag", s.ShowWanFlag);
            s.ConnTarget = ConnectionMonitor.CleanTarget(GetString(kv, "conntarget", s.ConnTarget));
            s.ConnIntervalSec = GetInt(kv, "conninterval", s.ConnIntervalSec);
            s.ConnRedMs = GetInt(kv, "connredms", s.ConnRedMs);
            s.ConnRedLossPct = GetInt(kv, "connredloss", s.ConnRedLossPct);
            s.ConnLink = GetBool(kv, "connlink", s.ConnLink);
            s.ConnVpn = GetBool(kv, "connvpn", s.ConnVpn);
            s.ConnLog = GetBool(kv, "connlog", s.ConnLog);
            s.ConnSize = GetFloat(kv, "connsize", s.ConnSize);

            s.NotifyOn = GetBool(kv, "notify", s.NotifyOn);
            s.NotifyDeviceBattery = GetBool(kv, "notifydevicebattery", s.NotifyDeviceBattery);
            s.NotifyDeviceBatteryPct = GetInt(kv, "notifydevicebatterypct", s.NotifyDeviceBatteryPct);
            s.NotifyLaptopFull = GetBool(kv, "notifylaptopfull", s.NotifyLaptopFull);
            s.NotifyLaptopFullPct = GetInt(kv, "notifylaptopfullpct", s.NotifyLaptopFullPct);
            s.NotifyLaptopLow = GetBool(kv, "notifylaptoplow", s.NotifyLaptopLow);
            s.NotifyLaptopLowPct = GetInt(kv, "notifylaptoplowpct", s.NotifyLaptopLowPct);
            s.NotifyHot = GetBool(kv, "notifyhot", s.NotifyHot);
            s.NotifyHotSec = GetInt(kv, "notifyhotsec", s.NotifyHotSec);
            s.NotifyDriveFull = GetBool(kv, "notifydrivefull", s.NotifyDriveFull);
            s.NotifyDriveFreePct = GetInt(kv, "notifydrivefreepct", s.NotifyDriveFreePct);
            s.NotifyDriveFreeGb = GetInt(kv, "notifydrivefreegb", s.NotifyDriveFreeGb);
            s.NotifyIpChange = GetBool(kv, "notifyipchange", s.NotifyIpChange);
            s.NotifyThrottle = GetBool(kv, "notifythrottle", s.NotifyThrottle);
            s.NotifyThrottleSec = GetInt(kv, "notifythrottlesec", s.NotifyThrottleSec);
            s.NotifyDiskHealth = GetBool(kv, "notifydiskhealth", s.NotifyDiskHealth);
            s.NotifyDiskErrors = GetBool(kv, "notifydiskerrors", s.NotifyDiskErrors);
            s.NotifyConnLost = GetBool(kv, "notifyconnlost", s.NotifyConnLost);
            s.NotifyConnLostSec = GetInt(kv, "notifyconnlostsec", s.NotifyConnLostSec);
            s.NotifyHighPing = GetBool(kv, "notifyhighping", s.NotifyHighPing);
            s.NotifyHighPingSec = GetInt(kv, "notifyhighpingsec", s.NotifyHighPingSec);
            s.NotifyMic = GetBool(kv, "notifymic", s.NotifyMic);
            s.NotifyCam = GetBool(kv, "notifycam", s.NotifyCam);
            s.NotifyDataCap = GetBool(kv, "notifydatacap", s.NotifyDataCap);
            s.MicCamera = GetBool(kv, "miccamera", s.MicCamera);
            s.MicAlways = GetBool(kv, "micalways", s.MicAlways);
            s.MicClickMute = GetBool(kv, "micclickmute", s.MicClickMute);
            s.MicIgnoreAlways = GetBool(kv, "micignorealways", s.MicIgnoreAlways);
            s.MicIgnore = CleanList(GetString(kv, "micignore", s.MicIgnore));

            s.HistoryOn = GetBool(kv, "history", s.HistoryOn);
            s.HistoryDays = HistoryDaysFor(GetInt(kv, "historydays", s.HistoryDays));
            s.HistoryItems = HistoryList(GetString(kv, "historyitems", null));
            s.HistoryClick = GetBool(kv, "historyclick", s.HistoryClick);

            foreach (string key in AllSections)
                s.SetShow(key, GetBool(kv, "show_" + key, s.GetShow(key)));
            // A file written before POWER existed: the overlay was arranged without it (see ShowPower).
            if (!kv.ContainsKey("show_" + SecPower)) s.ShowPower = false;

            // Docks: "dock.<sig>=bottom" or "dock.<sig>=right,reserve"; before that, 3.1.0's reserved
            // strips "reserve.<sig>=left". The old ones are read first so a newer entry overrides.
            foreach (KeyValuePair<string, string> e in kv)
            {
                if (!e.Key.StartsWith("reserve.")) continue;
                DockSide side = ParseSide(e.Value);
                if (side == DockSide.Left || side == DockSide.Right)
                    s.Docks[e.Key.Substring(8)] = new DockChoice(side, true);
            }
            foreach (KeyValuePair<string, string> e in kv)
            {
                if (!e.Key.StartsWith("dock.")) continue;
                DockChoice c = ParseDock(e.Value);
                if (c.Side == DockSide.Off) s.Docks.Remove(e.Key.Substring(5));
                else s.Docks[e.Key.Substring(5)] = c;
            }

            // Remembered positions: keys like "pos.<sig>=x,y"
            foreach (KeyValuePair<string, string> e in kv)
            {
                if (!e.Key.StartsWith("pos.")) continue;
                string sig = e.Key.Substring(4);
                string[] xy = e.Value.Split(',');
                int px, py;
                if (xy.Length == 2 &&
                    int.TryParse(xy[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out px) &&
                    int.TryParse(xy[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out py))
                    s.Positions[sig] = new int[] { px, py };
            }

            s.ClampAll();
            return s;
        }

        // settings.ini is a plain text file that invites hand-editing, and an out-of-range value is
        // not merely ugly: a font size of 0 makes the Font constructor throw *inside OnPaint*, so
        // the overlay would die on every launch until the file was deleted by hand, and a width of
        // 999999 produces a window nobody can reach.
        //
        // These bounds are deliberately the same ones the Settings dialog offers, so a value that
        // survives the file also survives being seen by the dialog — before, the dialog's narrower
        // ranges meant opening Settings silently shrank a hand-set value.
        public const int MinWidth = 160, MaxWidth = 1200;
        public const int MinGraphH = 24, MaxGraphH = 600;
        public const int MinDriveRow = 16, MaxDriveRow = 200;
        public const int MinRefreshMs = 200, MaxRefreshMs = 10000;
        public const float MinBigPt = 8f, MaxBigPt = 200f;    // clock, date, weekday
        public const float MinSmallPt = 7f, MaxSmallPt = 72f;  // drive labels, lists, IP, net totals
        public const double MinHotC = 30.0, MaxHotC = 120.0;
        public const float MinMeterPt = 7f, MaxMeterPt = 14f;
        // The tiles (temperatures, fans, batteries): their height, how many to a row (0 = as many as fit),
        // and the sizes of their two texts, as the Temperatures page offers them. Unchecked, a negative height
        // could make the tile layout divide by zero, and a text size of 0 made the Font constructor throw.
        public const int MinTilePx = 24, MaxTilePx = 120;
        public const int MaxTileColumns = 12;
        public const float MinTileLabelPt = 6f, MaxTileLabelPt = 24f;
        public const float MinTileValuePt = 7f, MaxTileValuePt = 40f;
        // A graph's fixed top and the value it turns red at: 0 = auto / off, and no more than the Graphs page
        // takes.
        public const double MaxGraphScale = 100000;
        public const int MaxBatteryLow = 50;
        // Notification rules. A device "low" past 50 % or a laptop "charged" below 50 % is no longer
        // what the rule means; a condition has to last at least a few seconds to be one at all.
        public const int MinNotifyLowPct = 1, MaxNotifyLowPct = 50;
        public const int MinNotifyFullPct = 50, MaxNotifyFullPct = 100;
        public const int MinNotifySec = 5, MaxNotifySec = 600;
        public const int MinNotifyFreeGb = 1, MaxNotifyFreeGb = 1000;
        public const int MaxPowerRestW = 2000;
        public const double MaxPowerPrice = 10000;
        public const int MaxCurrencyChars = 8;
        // The connection's thresholds: below 10 ms every ping is "high"; past 2 s it is lost anyway (the
        // pings time out by then). Loss over half the pings is no longer "a bit lossy".
        public const int MinConnRedMs = 10, MaxConnRedMs = 2000;
        public const int MinConnLossPct = 1, MaxConnLossPct = 50;
        // The data limit: a tenth of a GB at the least (a small prepaid plan) and 100 000 GB at the most;
        // 0 = none. Apps listed: up to five, like the room the section is given.
        public const double MinDataCapGb = 0.1, MaxDataCapGb = 100000;
        public const int MaxDataApps = 5;

        private void ClampAll()
        {
            Width = C(Width, MinWidth, MaxWidth);
            GraphHeight = C(GraphHeight, MinGraphH, MaxGraphH);
            DriveRowHeight = C(DriveRowHeight, MinDriveRow, MaxDriveRow);
            RefreshMs = C(RefreshMs, MinRefreshMs, MaxRefreshMs);
            IpLanRefreshSec = C(IpLanRefreshSec, 2, 3600);
            IpWanRefreshSec = C(IpWanRefreshSec, 30, 86400);

            ClockSize = C(ClockSize, MinBigPt, MaxBigPt);
            DateSize = C(DateSize, MinBigPt, MaxBigPt);
            DaySize = C(DaySize, MinBigPt, MaxBigPt);
            DriveLabelSize = C(DriveLabelSize, MinSmallPt, MaxSmallPt);
            ListSize = C(ListSize, MinSmallPt, MaxSmallPt);
            TopRows = C(TopRows, 1, ProcessSampler.MaxRows);
            IpSize = C(IpSize, MinSmallPt, MaxSmallPt);
            NetTotalsSize = C(NetTotalsSize, MinSmallPt, MaxSmallPt);
            MeterTextSize = C(MeterTextSize, MinMeterPt, MaxMeterPt);
            TileHeight = C(TileHeight, MinTilePx, MaxTilePx);
            TileColumns = C(TileColumns, 0, MaxTileColumns);
            TileLabelSize = C(TileLabelSize, MinTileLabelPt, MaxTileLabelPt);
            TileValueSize = C(TileValueSize, MinTileValuePt, MaxTileValuePt);
            BatteryLowPct = C(BatteryLowPct, 0, MaxBatteryLow);
            NotifyDeviceBatteryPct = C(NotifyDeviceBatteryPct, MinNotifyLowPct, MaxNotifyLowPct);
            NotifyLaptopFullPct = C(NotifyLaptopFullPct, MinNotifyFullPct, MaxNotifyFullPct);
            NotifyLaptopLowPct = C(NotifyLaptopLowPct, MinNotifyLowPct, MaxNotifyLowPct);
            NotifyDriveFreePct = C(NotifyDriveFreePct, MinNotifyLowPct, MaxNotifyLowPct);
            NotifyDriveFreeGb = C(NotifyDriveFreeGb, MinNotifyFreeGb, MaxNotifyFreeGb);
            NotifyHotSec = C(NotifyHotSec, MinNotifySec, MaxNotifySec);
            NotifyThrottleSec = C(NotifyThrottleSec, MinNotifySec, MaxNotifySec);
            PowerRestW = C(PowerRestW, 0, MaxPowerRestW);
            // A price is a positive number or nothing; a negative or absurd one in a hand-edited file
            // means "not set", the same as a missing one.
            if (PowerPrice < 0 || PowerPrice > MaxPowerPrice || double.IsNaN(PowerPrice)) PowerPrice = 0;
            CpuMax = GraphScale(CpuMax); GpuMax = GraphScale(GpuMax); MemMax = GraphScale(MemMax);
            DiskMax = GraphScale(DiskMax); NetMax = GraphScale(NetMax); PowerMax = GraphScale(PowerMax);
            CpuAlert = GraphScale(CpuAlert); GpuAlert = GraphScale(GpuAlert); MemAlert = GraphScale(MemAlert);
            DiskAlert = GraphScale(DiskAlert); NetAlert = GraphScale(NetAlert); PowerAlert = GraphScale(PowerAlert);
            if (PowerCurrency.Length > MaxCurrencyChars) PowerCurrency = PowerCurrency.Substring(0, MaxCurrencyChars);
            NotifyConnLostSec = C(NotifyConnLostSec, MinNotifySec, MaxNotifySec);
            NotifyHighPingSec = C(NotifyHighPingSec, MinNotifySec, MaxNotifySec);
            ConnIntervalSec = C(ConnIntervalSec, ConnectionMonitor.MinIntervalSec, ConnectionMonitor.MaxIntervalSec);
            ConnRedMs = C(ConnRedMs, MinConnRedMs, MaxConnRedMs);
            ConnRedLossPct = C(ConnRedLossPct, MinConnLossPct, MaxConnLossPct);
            ConnSize = C(ConnSize, MinSmallPt, MaxSmallPt);
            DataStartDay = C(DataStartDay, DataPeriods.MinDay, DataPeriods.MaxDay);
            DataCapGb = Cap(DataCapGb);
            DataApps = C(DataApps, 0, MaxDataApps);
            DataSize = C(DataSize, MinSmallPt, MaxSmallPt);

            Opacity = C(Opacity, 0.30, 1.0);

            // 0 means "never highlight" and is a documented, reachable choice — clamping it into the
            // 30..120 band (as this did when it was first written) turned switching the highlight off
            // into "red from 30 C upwards" on the next start.
            TempHotCpuC = Hot(TempHotCpuC);
            TempHotGpuC = Hot(TempHotGpuC);
            TempHotDiskC = Hot(TempHotDiskC);
            TempHotOtherC = Hot(TempHotOtherC);
        }

        // 0 (or anything that is not a positive number) is no limit; the dialog has a tenth of a GB as its
        // step, and the notifications remember the limit they were told for, so a hand-edited 1.2345 is
        // 1.2 here too.
        private static double Cap(double gb)
        {
            if (double.IsNaN(gb) || gb <= 0) return 0;
            return Math.Round(C(gb, MinDataCapGb, MaxDataCapGb), 1);
        }

        // 0 is "never highlight", and so is a threshold that is not a number at all.
        private static double Hot(double v)
        {
            if (v == 0.0 || double.IsNaN(v)) return 0.0;
            return C(v, MinHotC, MaxHotC);
        }

        // A graph's fixed top or red line: 0 (auto / off) for anything that is not a positive number.
        private static double GraphScale(double v)
        {
            if (!(v > 0)) return 0;
            return Math.Min(v, MaxGraphScale);
        }

        // NaN fails every comparison, so "v < lo" would let it through untouched: the test is written the
        // other way round, and NaN comes out as lo.
        private static int C(int v, int lo, int hi) { if (v < lo) return lo; if (v > hi) return hi; return v; }
        private static float C(float v, float lo, float hi) { if (!(v >= lo)) return lo; if (v > hi) return hi; return v; }
        private static double C(double v, double lo, double hi) { if (!(v >= lo)) return lo; if (v > hi) return hi; return v; }

        public void Save() { SaveTo(FilePath(), true); }

        // Persist the current settings as the fallback defaults (position is not saved here,
        // so the default lands top-right on whatever machine loads it).
        public void SaveAsDefaults() { SaveTo(DefaultsPath(), false); }

        private void SaveTo(string path, bool includePosition)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllLines(path, Lines(includePosition).ToArray());
            }
            catch { /* ignore */ }
        }

        // The file's lines: everything with includePosition (settings.ini), else without what is this
        // PC's alone in any case (defaults.ini; see also PortableLines).
        internal List<string> Lines(bool includePosition)
        {
            List<string> l = new List<string>();
            if (includePosition)
            {
                l.Add("x=" + X.ToString(CultureInfo.InvariantCulture));
                l.Add("y=" + Y.ToString(CultureInfo.InvariantCulture));
                l.Add("networkasked=" + B(NetworkAsked));
                if (!string.IsNullOrEmpty(HelperBlocked)) l.Add("helperblocked=" + HelperBlocked);
                l.Add("syncon=" + B(SyncOn));
                if (!string.IsNullOrEmpty(SyncFolder)) l.Add("syncfolder=" + SyncFolder);
                if (!string.IsNullOrEmpty(SyncSeen)) l.Add("syncseen=" + SyncSeen);
                if (!string.IsNullOrEmpty(SyncPending)) l.Add("syncpending=" + SyncPending);
            }
            l.Add("opacity=" + Opacity.ToString("0.00", CultureInfo.InvariantCulture));
            l.Add("theme=" + ThemeName(Theme));
            l.Add("language=" + Lang.UiName(Language));
            l.Add("daylanguage=" + Lang.DayName(DayLanguage));
            l.Add("dockeverywhere=" + B(DockEverywhere));
            l.Add("dockall=" + DockName(DockAll));
            l.Add("meteron=" + B(MeterOn));
            l.Add("meterplace=" + (MeterPlace == MeterPlace.Strip ? "strip" : "taskbar"));
            l.Add("meteritems=" + string.Join(",", MeterItems.ToArray()));
            l.Add("metertextsize=" + F(MeterTextSize));
            l.Add("meterstyle=" + (MeterStyle == MeterStyle.Graphic ? "graphic" : "text"));
            // A particular display is this machine's own, like the positions: defaults.ini, which can
            // go to another PC, keeps only "main" or "all".
            if (includePosition || !MeterDisplay.IsOne) l.Add("meterdisplay=" + MeterDisplay.Save());
            l.Add("meteravoid=" + B(MeterAvoid));
            l.Add("meterposition=" + PositionName(MeterPosition));
            l.Add("hideoverlay=" + B(HideOverlay));
            l.Add("width=" + Width.ToString(CultureInfo.InvariantCulture));
            l.Add("graphheight=" + GraphHeight.ToString(CultureInfo.InvariantCulture));
            l.Add("driverowheight=" + DriveRowHeight.ToString(CultureInfo.InvariantCulture));
            l.Add("order=" + string.Join(",", Order.ToArray()));

            l.Add("showseconds=" + B(ShowSeconds));
            l.Add("clocksize=" + F(ClockSize));
            l.Add("datesize=" + F(DateSize));
            l.Add("daysize=" + F(DaySize));
            l.Add("datebold=" + B(DateBold));
            l.Add("daybold=" + B(DayBold));
            l.Add("clockcolor=" + Hex(ClockColor));
            l.Add("datecolor=" + Hex(DateColor));
            l.Add("daycolor=" + Hex(DayColor));

            l.Add("temptiles=" + string.Join(",", TempTiles.ToArray()));
            l.Add("fantiles=" + string.Join(",", FanTiles.ToArray()));
            l.Add("widesensors=" + B(WideSensors));
            l.Add("batterytiles=" + string.Join(",", BatteryTiles.ToArray()));
            l.Add("batterylow=" + BatteryLowPct.ToString(CultureInfo.InvariantCulture));
            l.Add("batterylogitech=" + B(BatteryLogitech));
            l.Add("batteryvendors=" + B(BatteryVendors));
            l.Add("batteryapple=" + B(BatteryApple));
            l.Add("tileheight=" + TileHeight.ToString(CultureInfo.InvariantCulture));
            l.Add("tilecolumns=" + TileColumns.ToString(CultureInfo.InvariantCulture));
            l.Add("tilelabelsize=" + F(TileLabelSize));
            l.Add("tilevaluesize=" + F(TileValueSize));
            l.Add("tilesfill=" + B(TilesFill));
            l.Add("collapsed=" + string.Join(",", Collapsed.ToArray()));

            l.Add("drivelabelsize=" + F(DriveLabelSize));
            l.Add("drivelabelbold=" + B(DriveLabelBold));
            l.Add("diskhealth=" + DiskHealthName(DiskHealthLines));
            l.Add("listsize=" + F(ListSize));
            l.Add("toprows=" + TopRows.ToString(CultureInfo.InvariantCulture));
            l.Add("groupbyapp=" + B(GroupByApp));
            l.Add("windowsasone=" + B(WindowsAsOne));
            l.Add("ramverdict=" + B(ShowRamVerdict));
            l.Add("ipsize=" + F(IpSize));
            l.Add("nettotalssize=" + F(NetTotalsSize));
            l.Add("datastartday=" + DataStartDay.ToString(CultureInfo.InvariantCulture));
            l.Add("datacapgb=" + D(DataCapGb));
            l.Add("datameteredonly=" + B(DataMeteredOnly));
            l.Add("dataapps=" + DataApps.ToString(CultureInfo.InvariantCulture));
            l.Add("datatoday=" + B(DataToday));
            l.Add("dataprojection=" + B(DataProjection));
            l.Add("datalast=" + B(DataLast));
            l.Add("datasize=" + F(DataSize));

            l.Add("netunitbytes=" + B(NetUnitBytes));
            l.Add("externalip=" + B(ExternalIpEnabled));

            l.Add("tempfahrenheit=" + B(TempFahrenheit));
            l.Add("temphotcpuc=" + D(TempHotCpuC));
            l.Add("temphotgpuc=" + D(TempHotGpuC));
            l.Add("temphotdiskc=" + D(TempHotDiskC));
            l.Add("temphototherc=" + D(TempHotOtherC));
            l.Add("accuratecputempdriver=" + B(AccurateCpuTempDriver));
            l.Add("readsleepinggpu=" + B(ReadSleepingGpu));

            l.Add("cpucolor=" + Hex(CpuColor));
            l.Add("gpucolor=" + Hex(GpuColor));
            l.Add("memcolor=" + Hex(MemColor));
            l.Add("diskcolor=" + Hex(DiskColor));
            l.Add("netdowncolor=" + Hex(NetDownColor));
            l.Add("netupcolor=" + Hex(NetUpColor));
            l.Add("powercolor=" + Hex(PowerColor));

            l.Add("cpumax=" + D(CpuMax));
            l.Add("gpumax=" + D(GpuMax));
            l.Add("memmax=" + D(MemMax));
            l.Add("diskmax=" + D(DiskMax));
            l.Add("netmax=" + D(NetMax));
            l.Add("powermax=" + D(PowerMax));

            l.Add("cpualert=" + D(CpuAlert));
            l.Add("gpualert=" + D(GpuAlert));
            l.Add("memalert=" + D(MemAlert));
            l.Add("diskalert=" + D(DiskAlert));
            l.Add("netalert=" + D(NetAlert));
            l.Add("poweralert=" + D(PowerAlert));

            l.Add("cpuclock=" + B(CpuClock));
            l.Add("cpulimitbadge=" + B(CpuLimitBadge));
            l.Add("powercpu=" + B(PowerCpu));
            l.Add("powergpu=" + B(PowerGpu));
            l.Add("powerbattery=" + B(PowerBattery));
            l.Add("powerrestw=" + PowerRestW.ToString(CultureInfo.InvariantCulture));
            l.Add("powercost=" + B(PowerCostOn));
            l.Add("powerprice=" + D(PowerPrice));
            l.Add("powercurrency=" + PowerCurrency);
            l.Add("powercosthour=" + B(PowerCostHour));
            l.Add("powercostday=" + B(PowerCostDay));
            l.Add("powercostmonth=" + B(PowerCostMonth));

            l.Add("alwaysontop=" + B(AlwaysOnTop));
            l.Add("locked=" + B(Locked));
            l.Add("refreshms=" + RefreshMs.ToString(CultureInfo.InvariantCulture));
            l.Add("debuglog=" + B(DebugLog));
            l.Add("checkupdates=" + B(CheckUpdates));
            l.Add("iplanrefreshsec=" + IpLanRefreshSec.ToString(CultureInfo.InvariantCulture));
            l.Add("ipwanrefreshsec=" + IpWanRefreshSec.ToString(CultureInfo.InvariantCulture));
            l.Add("showwancountry=" + B(ShowWanCountry));
            l.Add("showwanflag=" + B(ShowWanFlag));
            l.Add("conntarget=" + ConnTarget);
            l.Add("conninterval=" + ConnIntervalSec.ToString(CultureInfo.InvariantCulture));
            l.Add("connredms=" + ConnRedMs.ToString(CultureInfo.InvariantCulture));
            l.Add("connredloss=" + ConnRedLossPct.ToString(CultureInfo.InvariantCulture));
            l.Add("connlink=" + B(ConnLink));
            l.Add("connvpn=" + B(ConnVpn));
            l.Add("connlog=" + B(ConnLog));
            l.Add("connsize=" + F(ConnSize));

            l.Add("notify=" + B(NotifyOn));
            l.Add("notifydevicebattery=" + B(NotifyDeviceBattery));
            l.Add("notifydevicebatterypct=" + NotifyDeviceBatteryPct.ToString(CultureInfo.InvariantCulture));
            l.Add("notifylaptopfull=" + B(NotifyLaptopFull));
            l.Add("notifylaptopfullpct=" + NotifyLaptopFullPct.ToString(CultureInfo.InvariantCulture));
            l.Add("notifylaptoplow=" + B(NotifyLaptopLow));
            l.Add("notifylaptoplowpct=" + NotifyLaptopLowPct.ToString(CultureInfo.InvariantCulture));
            l.Add("notifyhot=" + B(NotifyHot));
            l.Add("notifyhotsec=" + NotifyHotSec.ToString(CultureInfo.InvariantCulture));
            l.Add("notifydrivefull=" + B(NotifyDriveFull));
            l.Add("notifydrivefreepct=" + NotifyDriveFreePct.ToString(CultureInfo.InvariantCulture));
            l.Add("notifydrivefreegb=" + NotifyDriveFreeGb.ToString(CultureInfo.InvariantCulture));
            l.Add("notifyipchange=" + B(NotifyIpChange));
            l.Add("notifythrottle=" + B(NotifyThrottle));
            l.Add("notifythrottlesec=" + NotifyThrottleSec.ToString(CultureInfo.InvariantCulture));
            l.Add("notifydiskhealth=" + B(NotifyDiskHealth));
            l.Add("notifydiskerrors=" + B(NotifyDiskErrors));
            l.Add("notifyconnlost=" + B(NotifyConnLost));
            l.Add("notifyconnlostsec=" + NotifyConnLostSec.ToString(CultureInfo.InvariantCulture));
            l.Add("notifyhighping=" + B(NotifyHighPing));
            l.Add("notifyhighpingsec=" + NotifyHighPingSec.ToString(CultureInfo.InvariantCulture));
            l.Add("notifymic=" + B(NotifyMic));
            l.Add("notifycam=" + B(NotifyCam));
            l.Add("notifydatacap=" + B(NotifyDataCap));
            l.Add("miccamera=" + B(MicCamera));
            l.Add("micalways=" + B(MicAlways));
            l.Add("micclickmute=" + B(MicClickMute));
            l.Add("micignorealways=" + B(MicIgnoreAlways));
            l.Add("micignore=" + CleanList(MicIgnore));

            l.Add("history=" + B(HistoryOn));
            l.Add("historydays=" + HistoryDays.ToString(CultureInfo.InvariantCulture));
            l.Add("historyitems=" + string.Join(",", HistoryItems.ToArray()));
            l.Add("historyclick=" + B(HistoryClick));

            foreach (string key in AllSections)
                l.Add("show_" + key + "=" + B(GetShow(key)));

            if (includePosition)
            {
                foreach (KeyValuePair<string, int[]> e in Positions)
                    l.Add("pos." + e.Key + "=" +
                          e.Value[0].ToString(CultureInfo.InvariantCulture) + "," +
                          e.Value[1].ToString(CultureInfo.InvariantCulture));
                // Per-setup docks are positional state too, so they stay out of defaults.ini.
                foreach (KeyValuePair<string, DockChoice> e in Docks)
                    l.Add("dock." + e.Key + "=" + DockName(e.Value));
            }
            return l;
        }

        // ---- settings carried to another PC (Export / Import, the sync folder) ----

        // What stays on each PC even so, besides what defaults.ini leaves out already (positions, docks per
        // display setup, the sync folder, NetworkAsked, HelperBlocked):
        //  - what belongs to this PC's hardware or drivers. The tiles are lists of this PC's sensor and
        //    battery IDs, and another PC's would hide its own (an empty list shows all); the accurate CPU
        //    temperature driver and the chipset sensors are set up per PC, with Windows' consent, and must
        //    never be switched on by a file; reading a sleeping graphics card, talking to the makers' devices
        //    and the rest-of-the-PC estimate are about this PC's parts; a particular display is its screen;
        //  - TOP NET, for the same reason as the CPU temperature driver: it has the helper that runs with
        //    system rights start a network trace, and where the helper is not set up, switching it on asks
        //    for that setup. Set up and switched on per PC, never by another PC's file;
        //  - listening for AirPods' broadcasts, which has this PC's Bluetooth radio listen - like asking the
        //    devices, for each PC to choose, never started by another PC's file;
        //  - whether this PC reads batteries at all: the BATTERIES section's switch, and the taskbar meter's
        //    battery item (see PortableLines). Either has the PC ask its devices - HID, game controllers, and
        //    the makers' own protocols where those are on (they are by default) - so another PC's file never
        //    starts that;
        //  - the internet connections asked about on this PC's first start (NetworkPrompt): the public IP,
        //    its country and flag, the update check - an answer given on one PC is no answer for another
        //    (a work PC, say), and a shared folder must not be a way round it - and how often the public IP
        //    is asked for. Likewise whether this PC pings: the CONNECTION section's switch here, and the
        //    taskbar meter's PING (see PortableLines); and whom it pings and how often, the internet target
        //    and its interval - whoever can write to a shared folder must not choose a host every PC then
        //    pings, nor how often;
        //  - docking on every display setup, which is about this PC's screens like the per-setup docks;
        //  - the data plan this PC's connections are on (see DataUsage): the day its period starts, its
        //    limit and whether only metered connections count. A desktop on a home line and a laptop on a
        //    phone's hotspot are on different plans; the DATA section's look (what it lists, its text) travels;
        //  - this PC's history (see HistoryRecorder), which never leaves it: whether it is kept, what goes into
        //    it - the busiest apps' names, readable by this PC's administrators, a work PC's say - and for how
        //    long. Fewer days delete what is older, which is asked about on OK here, never done by a file
        //    from elsewhere. A click opening it is a preference like any other and travels.
        internal static readonly string[] PerPcKeys =
        {
            "meterdisplay", "temptiles", "fantiles", "batterytiles", "widesensors", "accuratecputempdriver",
            "show_" + SecTopNet,
            "readsleepinggpu", "batterylogitech", "batteryvendors", "batteryapple", "powerrestw",
            "externalip", "ipwanrefreshsec", "showwancountry", "showwanflag", "checkupdates", "dockeverywhere", "dockall",
            "show_" + SecConn, "conntarget", "conninterval", "show_" + SecBattery,
            "datastartday", "datacapgb", "datameteredonly",
            "history", "historydays", "historyitems"
        };

        private static HashSet<string> _portable;

        // The keys another PC's settings may set here: what defaults.ini has, less PerPcKeys - a list of
        // what is allowed, so a key added later is carried only once it is written by Lines.
        internal static HashSet<string> PortableKeys
        {
            get
            {
                if (_portable == null)
                {
                    HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string line in new Settings().Lines(false))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) keys.Add(line.Substring(0, eq));
                    }
                    foreach (string k in PerPcKeys) keys.Remove(k);
                    _portable = keys;
                }
                return _portable;
            }
        }

        // The lines an export and the sync folder's file carry.
        internal List<string> PortableLines()
        {
            List<string> l = new List<string>();
            foreach (string line in Lines(false))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq);
                if (!PortableKeys.Contains(key)) continue;
                Func<bool, Color> def = ThemeDefault(key);
                if (def != null && IsThemeDefault(GetColor(ReadKv(new string[] { line }), key, Color.Empty), def))
                    l.Add(key + "=" + Hex(def(true)));
                else if (key == "meteritems")
                {
                    // The meter's items travel; its PING and its batteries do not (see OwnMeterItems).
                    List<string> items = new List<string>(MeterItems);
                    foreach (string own in OwnMeterItems) items.Remove(own);
                    l.Add(key + "=" + string.Join(",", items.ToArray()));
                }
                else l.Add(line);
            }
            return l;
        }

        // The meter's items that are each PC's own, like the sections they go with: PING has the PC ping, the
        // batteries have it ask its devices (see PerPcKeys). They never go to another PC, and another PC's
        // items never add them here, nor take this PC's away - except where another PC's file switches the
        // meter on, which must not start them either (see the end of Merge).
        private static readonly string[] OwnMeterItems = { TaskbarMeter.Ping, TaskbarMeter.Battery };

        // The text colours that follow the theme while nobody has chosen one (see OverlayForm.ApplyTheme):
        // either theme's default travels as the dark one's, and comes in as whatever default the PC has
        // now - so a PC in the light theme and one in the dark do not hand each other white or black text.
        private static Func<bool, Color> ThemeDefault(string key)
        {
            switch (key)
            {
                case "clockcolor": return global::LoadView.Theme.DefaultClock;
                case "datecolor": return global::LoadView.Theme.DefaultDate;
                case "daycolor": return global::LoadView.Theme.DefaultDay;
            }
            return null;
        }

        private static bool IsThemeDefault(Color c, Func<bool, Color> def)
        {
            if (c.IsEmpty) return false;
            Color d = def(true), l = def(false);
            return (c.R == d.R && c.G == d.G && c.B == d.B) || (c.R == l.R && c.G == l.G && c.B == l.B);
        }

        // This PC's settings with another PC's portable ones put in: its own positions, docks, sync folder
        // and hardware choices kept; a portable key the other file lacks (an older LoadView) keeps this PC's
        // value; anything else the file holds is ignored. Read and checked like settings.ini itself.
        internal static Settings Merge(Settings local, Dictionary<string, string> incoming)
        {
            Dictionary<string, string> kv = ReadKv(local.Lines(true));
            if (incoming != null)
                foreach (KeyValuePair<string, string> e in incoming)
                {
                    if (!PortableKeys.Contains(e.Key)) continue;
                    Func<bool, Color> def = ThemeDefault(e.Key);
                    if (def != null && IsThemeDefault(GetColor(incoming, e.Key, Color.Empty), def))
                    {
                        // A default colour: this PC keeps its own default, or goes back to it.
                        if (!IsThemeDefault(GetColor(kv, e.Key, Color.Empty), def)) kv[e.Key] = Hex(def(global::LoadView.Theme.IsDark));
                        continue;
                    }
                    if (e.Key == "meteritems")
                    {
                        // The other PC's items, with this PC's own PING and batteries (or none), each where this
                        // PC had it - taken in this PC's order, so each goes back to its place.
                        List<string> items = MeterList(e.Value);
                        foreach (string own in OwnMeterItems) items.Remove(own);
                        for (int i = 0; i < local.MeterItems.Count; i++)
                            if (Array.IndexOf(OwnMeterItems, local.MeterItems[i]) >= 0)
                                items.Insert(Math.Min(i, items.Count), local.MeterItems[i]);
                        kv[e.Key] = string.Join(",", items.ToArray());
                        continue;
                    }
                    kv[e.Key] = e.Value;
                }
            Settings m = FromKv(kv);
            // Nor through the meter being switched on elsewhere, with this PC's PING or batteries among its
            // items: another PC's settings never make this one start pinging, or asking its devices (as
            // OverlayForm.WantConnection and WantBatteries have it).
            if (incoming != null && !Pings(local) && Pings(m)) m.MeterItems.Remove(TaskbarMeter.Ping);
            if (incoming != null && !ReadsBatteries(local) && ReadsBatteries(m)) m.MeterItems.Remove(TaskbarMeter.Battery);
            return m;
        }

        private static bool Pings(Settings s)
        {
            return s.GetShow(SecConn) || (s.MeterOn && s.MeterItems.Contains(TaskbarMeter.Ping));
        }

        private static bool ReadsBatteries(Settings s)
        {
            return s.GetShow(SecBattery) || (s.MeterOn && s.MeterItems.Contains(TaskbarMeter.Battery));
        }

        // A sync stamp as written ("o", UTC), or "" when it is not one.
        internal static string Stamp(string v)
        {
            DateTime t;
            if (string.IsNullOrEmpty(v) || !DateTime.TryParse(v, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                return "";
            return t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        // Keep only known keys (in saved order), then append any known keys that are missing
        // (forward-compatibility when new sections are added).
        private static DockSide ParseSide(string s)
        {
            string v = (s ?? "").Trim().ToLowerInvariant();
            if (v == "left") return DockSide.Left;
            if (v == "right") return DockSide.Right;
            if (v == "top") return DockSide.Top;
            if (v == "bottom") return DockSide.Bottom;
            return DockSide.Off;
        }

        private static string SideName(DockSide side)
        {
            switch (side)
            {
                case DockSide.Left: return "left";
                case DockSide.Right: return "right";
                case DockSide.Top: return "top";
                case DockSide.Bottom: return "bottom";
            }
            return "off";
        }

        // "right,reserve" / "bottom" / "off"
        private static DockChoice ParseDock(string s)
        {
            string[] parts = (s ?? "").Split(',');
            bool reserve = false;
            for (int i = 1; i < parts.Length; i++)
                if (parts[i].Trim().ToLowerInvariant() == "reserve") reserve = true;
            return new DockChoice(ParseSide(parts[0]), reserve);
        }

        private static string DockName(DockChoice c)
        {
            return SideName(c.Side) + (c.Reserve ? ",reserve" : "");
        }

        private static ThemeMode ParseTheme(string s)
        {
            if (s != null)
            {
                string v = s.Trim().ToLowerInvariant();
                if (v == "dark") return ThemeMode.Dark;
                if (v == "light") return ThemeMode.Light;
            }
            return ThemeMode.System;
        }

        private static string ThemeName(ThemeMode m)
        {
            if (m == ThemeMode.Dark) return "dark";
            if (m == ThemeMode.Light) return "light";
            return "system";
        }

        private static MeterPosition ParsePosition(string s)
        {
            string v = (s ?? "").Trim().ToLowerInvariant();
            if (v == "tray") return MeterPosition.Tray;
            if (v == "left") return MeterPosition.Left;
            return MeterPosition.Auto;
        }

        private static string PositionName(MeterPosition p)
        {
            if (p == MeterPosition.Tray) return "tray";
            if (p == MeterPosition.Left) return "left";
            return "auto";
        }

        // "off" / "problems" / "always"; anything else keeps the default.
        private static DiskHealthShow ParseDiskHealth(string s, DiskHealthShow def)
        {
            string v = (s ?? "").Trim().ToLowerInvariant();
            if (v == "off") return DiskHealthShow.Off;
            if (v == "problems") return DiskHealthShow.Problems;
            if (v == "always") return DiskHealthShow.Always;
            return def;
        }

        private static string DiskHealthName(DiskHealthShow d)
        {
            if (d == DiskHealthShow.Off) return "off";
            if (d == DiskHealthShow.Always) return "always";
            return "problems";
        }

        // The meter's readings: known keys only, each once, in the saved order. No key at all (a file
        // from before the meter) means the defaults; a present but empty one means nothing ticked.
        private static List<string> MeterList(string raw)
        {
            if (raw == null) return new List<string>(TaskbarMeter.DefaultItems);
            List<string> list = new List<string>();
            foreach (string part in raw.Split(','))
            {
                string k = part.Trim().ToLowerInvariant();
                if (Array.IndexOf(TaskbarMeter.AllItems, k) >= 0 && !list.Contains(k)) list.Add(k);
            }
            return list;
        }

        // A list typed by hand, one line in the ini: names separated by ", ", without what would break the
        // line or the list (line breaks, "="), each once.
        internal static string CleanList(string raw)
        {
            List<string> names = new List<string>();
            foreach (string part in (raw ?? "").Split(',', ';', '\r', '\n', '='))
            {
                string n = part.Trim();
                bool seen = false;
                foreach (string x in names) if (string.Equals(x, n, StringComparison.OrdinalIgnoreCase)) seen = true;
                if (n.Length > 0 && !seen) names.Add(n);
            }
            return string.Join(", ", names.ToArray());
        }

        // What the history records, like MeterList: known items once each, no key at all = everything.
        private static List<string> HistoryList(string raw)
        {
            if (raw == null) return new List<string>(HistoryCh.AllItems);
            List<string> list = new List<string>();
            foreach (string part in raw.Split(','))
            {
                string k = part.Trim().ToLowerInvariant();
                if (Array.IndexOf(HistoryCh.AllItems, k) >= 0 && !list.Contains(k)) list.Add(k);
            }
            return list;
        }

        // The days kept are one of the three Settings offers; a hand-edited number gets the next one up.
        public static int HistoryDaysFor(int days)
        {
            foreach (int d in HistoryDayChoices) if (days <= d) return d;
            return HistoryDayChoices[HistoryDayChoices.Length - 1];
        }

        // Comma-separated ini value -> list, trimmed, empties dropped. Used for the tile selection.
        private static List<string> SplitList(string raw)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string part in raw.Split(','))
            {
                string s = part.Trim();
                if (s.Length > 0 && !list.Contains(s)) list.Add(s);
            }
            return list;
        }

        private static List<string> NormalizeOrder(string raw)
        {
            List<string> result = new List<string>();
            if (!string.IsNullOrEmpty(raw))
            {
                foreach (string part in raw.Split(','))
                {
                    string k = part.Trim().ToLowerInvariant();
                    if (Array.IndexOf(AllSections, k) >= 0 && !result.Contains(k))
                        result.Add(k);
                }
            }
            // New sections land under the clock rather than at the very end — and each one goes after
            // the previous one in this list, not all at the same spot. Inserting each at clock+1 put
            // them in reverse (clock, fans, temps), which is how v3.0.0 shipped fans above
            // temperatures. If a section is already placed somewhere, the next one follows it there,
            // so a layout the user arranged is respected.
            string prev = SecClock;
            foreach (string k in AfterClock)
            {
                if (!result.Contains(k))
                {
                    int at = result.IndexOf(prev);
                    if (at >= 0) result.Insert(at + 1, k); else result.Insert(0, k);
                }
                prev = k;
            }

            // One-time repair for configurations written by v3.0.0/v3.0.1, which have exactly
            // "clock, fans, temps". Deliberately narrow: only that adjacent pair, and only directly
            // after the clock, so someone who genuinely wants fans first keeps their arrangement as
            // soon as it differs from the shipped mistake by even one position.
            int c = result.IndexOf(SecClock);
            if (c >= 0 && c + 2 < result.Count
                && result[c + 1] == SecFans && result[c + 2] == SecTemps)
            {
                result[c + 1] = SecTemps;
                result[c + 2] = SecFans;
            }
            // The newer process lists follow TOP RAM (or the one before them, once placed) the same way.
            // Without TOP RAM in the saved order there is no anchor, and they simply go on the end.
            string after = SecTopRam;
            foreach (string k in AfterTopRam)
            {
                int at = result.IndexOf(after);
                if (!result.Contains(k) && at >= 0) result.Insert(at + 1, k);
                if (result.Contains(k)) after = k;
            }
            after = SecNet;
            foreach (string k in AfterNet)
            {
                int at = result.IndexOf(after);
                if (!result.Contains(k) && at >= 0) result.Insert(at + 1, k);
                if (result.Contains(k)) after = k;
            }
            after = SecIp;
            foreach (string k in AfterIp)
            {
                int at = result.IndexOf(after);
                if (!result.Contains(k) && at >= 0) result.Insert(at + 1, k);
                if (result.Contains(k)) after = k;
            }
            after = SecNetTotals;
            foreach (string k in AfterNetTotals)
            {
                int at = result.IndexOf(after);
                if (!result.Contains(k) && at >= 0) result.Insert(at + 1, k);
                if (result.Contains(k)) after = k;
            }
            foreach (string k in AllSections)
                if (!result.Contains(k)) result.Add(k);
            return result;
        }

        // ---- formatting helpers ----
        private static string B(bool v) { return v ? "true" : "false"; }
        private static string F(float v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }
        private static string D(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        private static string Hex(Color c) { return string.Format(CultureInfo.InvariantCulture, "{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }

        // ---- parse helpers ----
        private static string GetString(Dictionary<string, string> kv, string key, string def)
        {
            string v;
            return kv.TryGetValue(key, out v) ? v : def;
        }

        private static int GetInt(Dictionary<string, string> kv, string key, int def)
        {
            bool had = false;
            return GetInt(kv, key, def, ref had);
        }

        private static int GetInt(Dictionary<string, string> kv, string key, int def, ref bool found)
        {
            string v; int r;
            if (kv.TryGetValue(key, out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r))
            {
                found = true;
                return r;
            }
            return def;
        }

        // NumberStyles.Float takes "NaN" and "Infinity" too, but no setting means either: they count as
        // missing, like any other value that is not a number. Left in, a NaN got past every clamp (it fails
        // each comparison) into a Font constructor, which threw at every start.
        private static double GetDouble(Dictionary<string, string> kv, string key, double def)
        {
            string v; double r;
            if (kv.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)
                && !double.IsNaN(r) && !double.IsInfinity(r))
                return r;
            return def;
        }

        private static float GetFloat(Dictionary<string, string> kv, string key, float def)
        {
            string v; float r;
            if (kv.TryGetValue(key, out v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)
                && !float.IsNaN(r) && !float.IsInfinity(r))
                return r;
            return def;
        }

        private static bool GetBool(Dictionary<string, string> kv, string key, bool def)
        {
            string v;
            if (!kv.TryGetValue(key, out v)) return def;
            v = v.Trim().ToLowerInvariant();
            if (v == "true" || v == "1" || v == "yes") return true;
            if (v == "false" || v == "0" || v == "no") return false;
            return def;
        }

        private static Color GetColor(Dictionary<string, string> kv, string key, Color def)
        {
            string v;
            if (!kv.TryGetValue(key, out v)) return def;
            v = v.Trim().TrimStart('#');
            int rgb;
            if (v.Length == 6 && int.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            return def;
        }
    }
}
