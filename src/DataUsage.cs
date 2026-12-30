using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LoadView
{
    // Data used this billing period, against a data limit if there is one, and which apps used it.
    //
    // Where the figures come from. Windows itself counts the data every connection moves, whether or
    // not LoadView runs, keeps it for about two months, and says how much each app used (Settings ›
    // Network › Data usage shows the same figures, for 30 days). LoadView reads them through
    // Windows.Networking.Connectivity (see WinUsage) - read only, on a worker thread, when it starts, when
    // the computer joins a network and otherwise every few hours, since every answer costs Windows'
    // service seconds of processor time - and fills the time in between with its own count of the network
    // adapters' byte counters (GetIfTable2), so the figure moves as a download runs.
    // Where Windows has no figures (the call fails, or the service that collects them is switched
    // off), LoadView's own count is all there is: it carries over restarts, and even counts what went
    // through while it was closed as long as Windows was not restarted meanwhile (the adapters' counters
    // run from the start of Windows), but it misses whatever happened after its last save before a
    // restart.
    //
    // What is counted. Every connection except loopback - but each byte once: a VPN's traffic goes
    // through the real adapter too (encrypted), and the network filters Windows stacks on an adapter
    // repeat its counts, so only real adapters count (see DataProfiles.Counts). With "Metered
    // connections only", only the connections Windows treats as metered: a phone's hotspot, a mobile
    // connection, or any network set as metered in Windows Settings.
    internal enum DataSource { None, Windows, Own }

    // Where the data used stands against the limit: amber from 80 %, red from 100 %.
    internal enum DataLevel { None, Ok, Warn, Over }

    // One line of the app list. Key groups (an exe's path, a package, Windows as one line); Name is
    // what is shown, worked out from it at the end for the few lines that are shown.
    internal sealed class DataApp
    {
        public string Key = "";
        public string Name = "";
        public double Bytes;

        // The two lines that are not one app, in the user's language.
        public string Display
        {
            get
            {
                if (Key == AppGroups.WindowsKey) return Lang.T("Windows");
                if (Key == DataAppNames.SystemKey) return Lang.T("System");
                return Name;
            }
        }
    }

    // One consistent picture for the DATA section, the meter and the notification rule, made on the UI
    // thread. Immutable once handed out.
    internal sealed class DataSnapshot
    {
        public bool Ready;                 // something to show
        public string Message;             // shown instead, before anything is known ("Reading...")
        public DataSource Source;
        public double Used = -1;           // bytes this period
        public double Today = -1;          // bytes since midnight; below 0 = not known
        public double Last = -1;           // bytes in the period before; below 0 = not known
        public double Cap;                 // bytes; 0 = no limit
        public double Projected = -1;      // where the period is heading; below 0 = too early to say
        public DateTime PeriodStart, PeriodEnd;   // local midnights
        public DateTime CountedSince;      // local; later than PeriodStart when LoadView's own count began later
        public int DaysLeft;
        public bool MeteredOnly;
        public bool MeteredUnknown;        // metered only, but Windows did not say which connections are
        public DateTime WindowsReadUtc = DateTime.MinValue;   // Windows' figures as of; MinValue = never
        public DataApp[] Apps = new DataApp[0];
        public string PeriodKey = "";

        public DataLevel Level { get { return DataPeriods.Level(Used, Cap); } }
        public double Fraction { get { return Cap > 0 && Used >= 0 ? Used / Cap : 0; } }
    }

    // The billing period, by the calendar: it starts at midnight on a day of the month (1 to 28, so
    // that every month has it) and lasts until that day next month. Daylight saving changes the
    // length of a period by an hour, not its days.
    internal static class DataPeriods
    {
        public const int MinDay = 1, MaxDay = 28;
        // A projection from the first days of a period would be a guess: a weekend, one big download.
        public const double MinProjectionDays = 3;
        // Amber from here, in the DATA section's bar and the meter's pie, and the first notification.
        public const int WarnPct = 80;
        public const double WarnShare = WarnPct / 100.0;

        public static int ClampDay(int day) { return day < MinDay ? MinDay : (day > MaxDay ? MaxDay : day); }

        // Midnight on the given day of this month, or of last month while that day has not come yet.
        public static DateTime Start(DateTime local, int day)
        {
            day = ClampDay(day);
            DateTime s = new DateTime(local.Year, local.Month, day, 0, 0, 0, local.Kind);
            return local.Day < day ? s.AddMonths(-1) : s;
        }

        public static DateTime End(DateTime start) { return start.AddMonths(1); }
        public static DateTime Previous(DateTime start) { return start.AddMonths(-1); }

        public static string Key(DateTime start) { return start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        public static bool TryParseKey(string key, out DateTime start)
        {
            return DateTime.TryParseExact(key ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out start);
        }

        // Calendar days to the reset: 1 on the last day of the period ("resets tomorrow").
        public static int DaysLeft(DateTime local, DateTime end)
        {
            int d = (end.Date - local.Date).Days;
            return d < 0 ? 0 : d;
        }

        // The moment a wall-clock time stands for. A time the clock skips (a zone that moves its clocks
        // forward at midnight) means the moment the clock got there; an hour that happens twice, the
        // later one.
        public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
        {
            DateTime t = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            try
            {
                for (int i = 0; i < 8 && zone.IsInvalidTime(t); i++) t = t.AddMinutes(30);
                return TimeZoneInfo.ConvertTimeToUtc(t, zone);
            }
            catch (ArgumentException) { return DateTime.SpecifyKind(t - zone.BaseUtcOffset, DateTimeKind.Utc); }
        }

        // Where the period is heading if the rest of it goes at its average so far - measured in real
        // time, so a period with a daylight saving change is an hour shorter or longer. Below 0 when it
        // is too early to say, or the figure does not cover the whole period so far.
        public static double Projection(double used, DateTime start, DateTime nowUtc, TimeZoneInfo zone)
        {
            if (used < 0) return -1;
            DateTime s = ToUtc(start, zone), e = ToUtc(End(start), zone);
            double elapsed = (nowUtc - s).TotalSeconds, total = (e - s).TotalSeconds;
            if (total <= 0 || elapsed < MinProjectionDays * 86400 || elapsed > total) return -1;
            return used * total / elapsed;
        }

        public static DataLevel Level(double used, double cap)
        {
            if (cap <= 0 || used < 0) return DataLevel.None;
            if (used >= cap) return DataLevel.Over;
            if (used >= cap * WarnShare) return DataLevel.Warn;
            return DataLevel.Ok;
        }
    }

    // How a figure is written. In the overlay the way the NET totals write theirs (a dot, GB of 1024
    // MB, as Windows' own data usage page counts); three digits are plenty for a month's total.
    internal static class DataText
    {
        private const double KB = 1024.0, MB = KB * 1024, GB = MB * 1024, TB = GB * 1024;

        public static string Amount(double bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes >= 1000 * GB) return Num(bytes / TB) + " TB";
            if (bytes >= GB) return Num(bytes / GB) + " GB";
            if (bytes >= MB) return Num(bytes / MB) + " MB";
            return (bytes / KB).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        private static string Num(double v)
        {
            string f = v >= 99.95 ? "0" : (v >= 9.995 ? "0.0" : "0.00");
            return v.ToString(f, CultureInfo.InvariantCulture);
        }

        // "412 / 500 GB": both in the limit's unit, with a decimal only for a limit under 10 of it
        // (a 1.5 GB plan). The meter's tighter form has no spaces.
        public static string OfCap(double used, double cap, bool tight)
        {
            if (used < 0) used = 0;
            double unit = cap >= 1000 * GB ? TB : (cap >= GB ? GB : MB);
            string name = unit == TB ? "TB" : (unit == GB ? "GB" : "MB");
            string f = cap / unit < 9.95 ? "0.0" : "0";
            string a = (used / unit).ToString(f, CultureInfo.InvariantCulture);
            string b = (cap / unit).ToString(f, CultureInfo.InvariantCulture);
            return tight ? a + "/" + b + " " + name : a + " / " + b + " " + name;
        }

        public static string Percent(double share)
        {
            return (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        // "resets in 9 days", "resets tomorrow". Czech counts 2 to 4 days in a form of its own, which
        // has a key of its own for that reason.
        public static string Resets(int days)
        {
            if (days <= 1) return Lang.T("resets tomorrow");
            if (Lang.Code == "cs" && days >= 2 && days <= 4) return Lang.F("resets in {0} days (2 to 4)", days);
            return Lang.F("resets in {0} days", days);
        }

        // The same, starting a sentence (in a notification).
        public static string ResetsSentence(int days)
        {
            if (days <= 1) return Lang.T("It resets tomorrow.");
            if (Lang.Code == "cs" && days >= 2 && days <= 4) return Lang.F("It resets in {0} days (2 to 4).", days);
            return Lang.F("It resets in {0} days.", days);
        }

        // Dates the way Windows' regional format writes them: the whole date, and a day of the month.
        public static string Date(DateTime d) { return d.ToString("d", CultureInfo.CurrentCulture); }

        public static string Day(DateTime d)
        {
            return d.ToString(CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern, CultureInfo.CurrentCulture);
        }

        // A time of day, as Windows' regional format writes it ("14:05", "2:05 PM").
        public static string Time(DateTime d) { return d.ToString("t", CultureInfo.CurrentCulture); }
    }

    // A network interface as GetIfTable2 has it.
    internal struct IfRow
    {
        public long Luid;
        public Guid Guid;
        public ulong In, Out;   // bytes received and sent since the adapter started (normally since Windows did)
        public int Type;        // IANA ifType: 6 Ethernet, 71 Wi-Fi, 243 and 244 mobile broadband, 131 tunnel, 24 loopback
        public int Medium;      // NDIS physical medium: 10 = Bluetooth
        public bool Hardware;   // a real adapter, not one made up by software
        public bool Filter;     // a filter Windows stacks on an adapter, which repeats its counts
    }

    // Which connections count, so that each byte counts once.
    internal static class DataProfiles
    {
        public const int Ethernet = 6, WiFi = 71, Wwan = 243, Wwan2 = 244;
        public const int Bluetooth = 10;   // NdisPhysicalMediumBluetooth

        // A real adapter: Ethernet (USB tethering and docks included), Wi-Fi or mobile broadband that is
        // hardware - or a Bluetooth network connection to a phone, which Windows does not mark as
        // hardware. Not: the filters stacked on an adapter (each repeats its counts), VPN and tunnel
        // adapters (what goes through them goes through a real adapter as well), virtual switches for
        // virtual machines and WSL (their internet traffic leaves through the real adapter too), and
        // loopback.
        public static bool Counts(IfRow r)
        {
            if (r.Filter) return false;
            if (r.Type != Ethernet && r.Type != WiFi && r.Type != Wwan && r.Type != Wwan2) return false;
            return r.Hardware || r.Medium == Bluetooth;
        }

        // A connection profile of Windows' (one per network ever joined), by its adapter. An adapter
        // that is there now decides as above. One that is not (a phone's USB tethering unplugged) is
        // judged by its kind alone, since software adapters - VPNs, virtual switches - stay installed
        // while they are not in use.
        public static bool Counts(ProfileInfo p, Dictionary<Guid, IfRow> adapters, bool meteredOnly)
        {
            if (meteredOnly && !p.Metered) return false;
            IfRow r;
            if (p.HasAdapter && adapters != null && adapters.TryGetValue(p.AdapterId, out r)) return Counts(r);
            if (p.IsWlan || p.IsWwan) return true;
            return p.HasAdapter && (p.Iana == Ethernet || p.Iana == WiFi || p.Iana == Wwan || p.Iana == Wwan2);
        }

        // A network as LoadView keeps its figures: a hash of its name (a Wi-Fi network's name, say) and its
        // adapter, so that datausage.ini holds no network names.
        public static string Id(string name, Guid adapter)
        {
            ulong h = 14695981039346656037UL;   // 64-bit FNV-1a
            string s = (name ?? "") + "|" + adapter.ToString("N");
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            return h.ToString("x16", CultureInfo.InvariantCulture);
        }
    }

    // What the selection needs to know about a profile, taken from Windows' object (see WinUsage) so
    // that the rule can be tested without it.
    internal struct ProfileInfo
    {
        public bool HasAdapter;
        public Guid AdapterId;
        public int Iana;
        public bool IsWlan, IsWwan;
        public bool Metered;       // Windows' cost: fixed or variable
        public bool Connected;
    }

    internal static class NetIfs
    {
        // iphlpapi.dll is not a KnownDLL: taken from System32 alone, never from the folder LoadView.exe
        // sits in (see NativeGuard).
        [DllImport("iphlpapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetIfTable2(out IntPtr table);

        [DllImport("iphlpapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void FreeMibTable(IntPtr table);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        // MIB_IF_ROW2, as laid out on 64-bit Windows (LoadView is built for x64 only): 1352 bytes, the
        // fields used at these offsets. The table starts with its count, padded to 8.
        private const int RowSize = 1352, TableHeader = 8;
        private const int OffLuid = 0, OffGuid = 12, OffType = 1128, OffMedium = 1140, OffFlags = 1152,
            OffIn = 1208, OffOut = 1280;

        // Every interface, cleared into the given list. False when Windows would not say. One to three
        // milliseconds with forty-odd interfaces (most of them filters and pseudo-interfaces).
        public static bool Read(List<IfRow> into)
        {
            into.Clear();
            IntPtr t;
            if (GetIfTable2(out t) != 0 || t == IntPtr.Zero) return false;
            try
            {
                int n = Marshal.ReadInt32(t);
                if (n < 0 || n > 4096) return false;
                byte[] g = new byte[16];
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = new IntPtr(t.ToInt64() + TableHeader + (long)i * RowSize);
                    IfRow r = new IfRow();
                    r.Luid = Marshal.ReadInt64(row, OffLuid);
                    Marshal.Copy(new IntPtr(row.ToInt64() + OffGuid), g, 0, 16);
                    r.Guid = new Guid(g);
                    r.Type = Marshal.ReadInt32(row, OffType);
                    r.Medium = Marshal.ReadInt32(row, OffMedium);
                    byte flags = Marshal.ReadByte(row, OffFlags);
                    r.Hardware = (flags & 1) != 0;
                    r.Filter = (flags & 2) != 0;
                    r.In = (ulong)Marshal.ReadInt64(row, OffIn);
                    r.Out = (ulong)Marshal.ReadInt64(row, OffOut);
                    into.Add(r);
                }
                return true;
            }
            finally { FreeMibTable(t); }
        }

        // When Windows started, by the real clock (sleep and hibernation included): the adapters'
        // counters run from about then. A minute either way is the same start.
        public static DateTime BootUtc()
        {
            return DateTime.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());
        }

        // How long Windows has been running (sleep included), which only grows within one run of it.
        public static long UptimeMs() { return (long)GetTickCount64(); }

        // Windows' own count of its starts (the prefetcher's BootId), read only: the same number is the same
        // run of Windows, whatever the clock did meanwhile. -1 when it cannot be read.
        public static long BootId()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", false))
                {
                    object v = k == null ? null : k.GetValue("BootId");
                    if (v is int) return (long)(uint)(int)v;
                }
            }
            catch (Exception) { }
            return -1;
        }
    }

    // Windows' figures for one network, kept so that the next start need not ask about it again.
    internal sealed class NetFigures
    {
        public string Period = "";   // the period they are for
        public double Bytes;         // that period; below 0 = not known (only the last period is)
        public double Last = -1;     // the one before; below 0 = not known
        public DateTime AnsweredUtc = DateTime.MinValue;   // when Windows was asked for Bytes
        // The apps that used it that period, as Windows listed them (null: not known), and when they were
        // asked: good for as long as Bytes is, when asked with it or after it (see WinUsage).
        public List<WinApp> Apps;
        public DateTime AppsUtc = DateTime.MinValue;
    }

    // A network seen connected in a period (DataUsage's cheap look): when last, whether it was metered the
    // last time it was seen connected, and from when - when it was seen unmetered before that in the same
    // period (a connection marked metered later: counted from then on, not for the whole period).
    internal sealed class SeenNet
    {
        public string Id = "", Period = "";
        public bool Metered;
        public DateTime LastUtc;
        public DateTime MeteredSinceUtc = DateTime.MinValue;   // MinValue: the whole period
    }

    // LoadView's own count of a period, made where it ran: all connections, and the metered ones.
    internal sealed class OwnRecord
    {
        public double All, Metered;
        public DateTime SinceUtc;    // when the count began; the period start or later
    }

    // What LoadView keeps between runs, in %LOCALAPPDATA%\LoadView\datausage.ini - a small ini like
    // settings.ini, kept apart from it because it changes every few minutes while settings.ini changes
    // only when a setting does, and in the local (not roaming) folder because it describes this computer.
    // Nothing in it is needed: a missing or damaged file is a fresh start.
    //
    //   boot, saved, up  the Windows start, the time the adapter counters below were read, and how long
    //                    Windows had been running then (ms; it only grows within one run of Windows)
    //   bootid           Windows' count of its starts then (-1 = not known)
    //   ended            1: LoadView was still running when the session ended (nothing went unseen since)
    //   if.<luid>        an adapter's counters then (received, sent)
    //   own.<period>     LoadView's own count of a period: all, metered, since when (UTC ticks)
    //   day.<date>       the same per day: all, metered
    //   shown.<period>   the last figures shown for a period (all, metered), to start from next time
    //   told.<period>    the data limit (GB) the 80 % and 100 % notifications were told for, 0 = not yet
    //   net.<hash>       Windows' figures for one network: the period they are for, that period, the one
    //                    before (-1 = not known), when it was asked; the hash stands for the network's
    //                    name and adapter
    //   apps.<hash>      the apps that used that network this period, as Windows listed them: the period,
    //                    when asked (UTC ticks), then each app as bytes*id*name (an exe's path or a Store
    //                    app's package, and Windows' name for it), '|' between them - so that a start does not
    //                    ask again about every network's apps; only the latest period's, as many as fit
    //                    MaxAppsBytes (the rest are asked again)
    //   seen.<hash>      a network seen connected in a period: the period, metered when last seen (1/0),
    //                    when last, since when metered (UTC ticks, 0 = the whole period)
    //   cover            the period LoadView has watched, whether since its start (1/0), and since when
    //                    it has been looking at every network again (UTC ticks, 0 = not)
    internal sealed class DataStore
    {
        public const int MaxFileBytes = 256 * 1024;
        public const double MaxBytes = 1e16;          // 10 PB: anything above is a damaged value
        private const int KeepPeriods = 3, KeepDays = 3, MaxAdapters = 256, MaxNets = 256;
        // A network's app list longer than this is not kept (asked again at the next start), nor one with a
        // name too long; all of them together take at most MaxAppsBytes of the file (UTF-8, line ends
        // included), which leaves well over half of MaxFileBytes for everything else.
        public const int MaxAppsPerNet = 64, MaxAppText = 512, MaxAppsBytes = 96 * 1024;

        public string FilePath;    // null: kept in memory only (tests)
        public bool Existed;       // a file was there: LoadView has counted before
        public DateTime BootUtc = DateTime.MinValue;
        public DateTime SavedUtc = DateTime.MinValue;
        public long BootId = -1;
        public bool EndedWithSession;
        public readonly Dictionary<long, ulong[]> Base = new Dictionary<long, ulong[]>();
        public readonly Dictionary<string, OwnRecord> Own = new Dictionary<string, OwnRecord>(StringComparer.Ordinal);
        public readonly Dictionary<string, double[]> Days = new Dictionary<string, double[]>(StringComparer.Ordinal);
        public readonly Dictionary<string, double[]> Shown = new Dictionary<string, double[]>(StringComparer.Ordinal);
        public readonly Dictionary<string, double[]> Told = new Dictionary<string, double[]>(StringComparer.Ordinal);
        public readonly Dictionary<string, NetFigures> Nets = new Dictionary<string, NetFigures>(StringComparer.Ordinal);
        public readonly Dictionary<string, SeenNet> Seen = new Dictionary<string, SeenNet>(StringComparer.Ordinal);   // by SeenKey
        public string CoverPeriod = "";
        public bool Covered;
        public DateTime CoverSinceUtc = DateTime.MinValue;
        public long UpMs;
        public bool Dirty;

        public static string DefaultPath()
        {
            return Path.Combine(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoadView"), "datausage.ini");
        }

        public static DataStore Load(string path)
        {
            DataStore s = new DataStore();
            s.FilePath = path;
            if (path == null) return s;
            string[] lines;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists) return s;
                s.Existed = true;
                if (fi.Length > MaxFileBytes) { Log.Write("data usage: datausage.ini too large, starting afresh"); return s; }
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("data usage: reading datausage.ini", ex); return s; }
            s.Parse(lines);
            return s;
        }

        internal void Parse(string[] lines)
        {
            foreach (string line in lines)
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                try { ParseOne(k, v); }
                catch (Exception) { }   // one damaged line costs that line only
            }
        }

        private void ParseOne(string k, string v)
        {
            string[] p = v.Split(',');
            if (k == "boot") BootUtc = Ticks(p[0]);
            else if (k == "saved") SavedUtc = Ticks(p[0]);
            else if (k == "up")
            {
                long up;
                if (long.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out up)) UpMs = up;
            }
            else if (k == "bootid")
            {
                long id;
                if (long.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out id)) BootId = id;
            }
            else if (k == "ended") EndedWithSession = p[0] == "1";
            else if (k.StartsWith("if.", StringComparison.Ordinal))
            {
                long luid;
                ulong a, b;
                if (Base.Count < MaxAdapters && p.Length == 2
                    && long.TryParse(k.Substring(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out luid)
                    && ulong.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out a)
                    && ulong.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out b))
                    Base[luid] = new ulong[] { a, b };
            }
            else if (k.StartsWith("own.", StringComparison.Ordinal))
            {
                string key = PeriodKey(k.Substring(4));
                if (key == null || p.Length != 3) return;
                OwnRecord r = new OwnRecord();
                r.All = Bytes(p[0]);
                r.Metered = Math.Min(r.All, Bytes(p[1]));
                r.SinceUtc = Ticks(p[2]);
                if (r.SinceUtc == DateTime.MinValue) return;
                Own[key] = r;
            }
            else if (k.StartsWith("day.", StringComparison.Ordinal)) Pair(Days, k.Substring(4), p);
            else if (k.StartsWith("shown.", StringComparison.Ordinal)) Pair(Shown, k.Substring(6), p);
            else if (k.StartsWith("told.", StringComparison.Ordinal))
            {
                string key = PeriodKey(k.Substring(5));
                if (key == null || p.Length != 2) return;
                Told[key] = new double[] { Gb(p[0]), Gb(p[1]) };
            }
            else if (k.StartsWith("net.", StringComparison.Ordinal))
            {
                string id = k.Substring(4), key = PeriodKey(p[0]);
                if (!IsNetId(id) || key == null || p.Length != 4 || Nets.Count >= MaxNets) return;
                NetFigures f = new NetFigures();
                f.Period = key;
                f.Bytes = Unknown(p[1]);
                f.Last = Unknown(p[2]);
                f.AnsweredUtc = p[3] == "0" ? DateTime.MinValue : Ticks(p[3]);
                Nets[id] = f;
            }
            else if (k.StartsWith("apps.", StringComparison.Ordinal))
            {
                // After its network's figures (see Lines), and for the same period: otherwise asked again.
                string id = k.Substring(5);
                string[] e = v.Split('|');
                NetFigures f;
                if (!IsNetId(id) || e.Length < 2 || e.Length - 2 > MaxAppsPerNet || !Nets.TryGetValue(id, out f)
                    || PeriodKey(e[0]) != f.Period) return;
                DateTime asked = Ticks(e[1]);
                List<WinApp> apps = new List<WinApp>();
                for (int i = 2; i < e.Length; i++)
                {
                    string[] x = e[i].Split('*');
                    if (x.Length != 3 || x[1].Length > MaxAppText || x[2].Length > MaxAppText) return;
                    WinApp a = new WinApp();
                    a.Bytes = Bytes(x[0]);
                    a.Id = x[1];
                    a.Name = x[2];
                    apps.Add(a);
                }
                f.Apps = apps;
                f.AppsUtc = asked;
            }
            else if (k.StartsWith("seen.", StringComparison.Ordinal))
            {
                string id = k.Substring(5), key = PeriodKey(p[0]);
                if (!IsNetId(id) || key == null || p.Length != 4 || (p[1] != "0" && p[1] != "1") || Seen.Count >= 2 * MaxNets) return;
                SeenNet n = new SeenNet();
                n.Id = id;
                n.Period = key;
                n.Metered = p[1] == "1";
                n.LastUtc = Ticks(p[2]);
                n.MeteredSinceUtc = p[3] == "0" ? DateTime.MinValue : Ticks(p[3]);
                Seen[SeenKey(key, id)] = n;
            }
            else if (k == "cover")
            {
                string key = PeriodKey(p[0]);
                if (key == null || p.Length != 3 || (p[1] != "0" && p[1] != "1")) return;
                CoverSinceUtc = p[2] == "0" ? DateTime.MinValue : Ticks(p[2]);
                CoverPeriod = key;
                Covered = p[1] == "1";
            }
        }

        // A network's sighting in a period, as Seen keeps it.
        public static string SeenKey(string period, string id) { return period + "|" + id; }

        // Times ahead of now are from before the clock was set back: taken as now, or what is compared
        // with them would wait for the clock to catch up (see DataUsage.ClampClock).
        internal void Clamp(DateTime utc)
        {
            if (SavedUtc > utc) SavedUtc = utc;
            // The look at every network first: one answered before it began stays before it (still to be
            // looked at), however far the clock went back.
            DateTime oldCover = CoverSinceUtc;
            if (CoverSinceUtc > utc) CoverSinceUtc = utc;
            foreach (OwnRecord r in Own.Values) if (r.SinceUtc > utc) r.SinceUtc = utc;
            foreach (NetFigures f in Nets.Values)
            {
                DateTime was = f.AnsweredUtc;
                if (f.AnsweredUtc < oldCover && f.AnsweredUtc >= CoverSinceUtc && CoverSinceUtc > DateTime.MinValue)
                    f.AnsweredUtc = CoverSinceUtc.AddTicks(-1);
                if (f.AnsweredUtc > utc) f.AnsweredUtc = utc;
                // Its apps are good only while asked with the figure or after it (see WinUsage): times moved to
                // now could make an older list pass for that, so the list goes, and is asked again.
                if (f.AnsweredUtc != was || f.AppsUtc > utc) DropApps(f);
            }
            foreach (SeenNet n in Seen.Values)
            {
                if (n.LastUtc > utc) n.LastUtc = utc;
                if (n.MeteredSinceUtc > utc) n.MeteredSinceUtc = utc;
            }
        }

        internal static void DropApps(NetFigures f)
        {
            f.Apps = null;
            f.AppsUtc = DateTime.MinValue;
        }

        // A figure, or -1 for "not known".
        private static double Unknown(string s)
        {
            double d;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsNaN(d)) throw new FormatException();
            return d < 0 ? -1 : Bytes(s);
        }

        private static bool IsNetId(string id)
        {
            if (id.Length != 16) return false;
            foreach (char c in id) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        private static void Pair(Dictionary<string, double[]> into, string key, string[] p)
        {
            key = PeriodKey(key);
            if (key == null || p.Length != 2) return;
            double all = Bytes(p[0]);
            into[key] = new double[] { all, Math.Min(all, Bytes(p[1])) };
        }

        // A date key as written ("2027-01-15"), or null.
        private static string PeriodKey(string s)
        {
            DateTime d;
            return DataPeriods.TryParseKey(s, out d) ? DataPeriods.Key(d) : null;
        }

        private static double Bytes(string s)
        {
            double d;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) throw new FormatException();
            if (double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > MaxBytes) throw new FormatException();
            return d;
        }

        private static double Gb(string s)
        {
            double d;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                || double.IsNaN(d) || d < 0 || d > 1e7) throw new FormatException();
            return d;
        }

        private static DateTime Ticks(string s)
        {
            long t;
            if (!long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out t)) throw new FormatException();
            if (t <= 0 || t > DateTime.MaxValue.Ticks) throw new FormatException();
            return new DateTime(t, DateTimeKind.Utc);
        }

        // Only the recent periods and days are worth keeping.
        internal void Trim()
        {
            TrimMap(Own, KeepPeriods);
            TrimMap(Days, KeepDays);
            TrimMap(Shown, KeepPeriods);
            TrimMap(Told, KeepPeriods);
            // Networks' figures and sightings: the two latest periods (this one, and the last for its total).
            List<string> periods = new List<string>();
            foreach (NetFigures f in Nets.Values) if (!periods.Contains(f.Period)) periods.Add(f.Period);
            foreach (SeenNet n in Seen.Values) if (!periods.Contains(n.Period)) periods.Add(n.Period);
            periods.Sort(StringComparer.Ordinal);
            if (periods.Count > 2)
            {
                string oldest = periods[periods.Count - 2];
                List<string> drop = new List<string>();
                foreach (KeyValuePair<string, NetFigures> e in Nets) if (string.CompareOrdinal(e.Value.Period, oldest) < 0) drop.Add(e.Key);
                foreach (string k in drop) Nets.Remove(k);
                drop.Clear();
                foreach (KeyValuePair<string, SeenNet> e in Seen) if (string.CompareOrdinal(e.Value.Period, oldest) < 0) drop.Add(e.Key);
                foreach (string k in drop) Seen.Remove(k);
            }
        }

        private static void TrimMap<T>(Dictionary<string, T> m, int keep)
        {
            if (m.Count <= keep) return;
            List<string> keys = new List<string>(m.Keys);
            keys.Sort(StringComparer.Ordinal);   // yyyy-MM-dd sorts by date
            for (int i = 0; i < keys.Count - keep; i++) m.Remove(keys[i]);
        }

        internal List<string> Lines()
        {
            Trim();
            List<string> l = new List<string>();
            l.Add("version=1");
            l.Add("boot=" + BootUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            l.Add("saved=" + SavedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            l.Add("up=" + UpMs.ToString(CultureInfo.InvariantCulture));
            l.Add("bootid=" + (BootId < 0 ? "-1" : BootId.ToString(CultureInfo.InvariantCulture)));
            if (EndedWithSession) l.Add("ended=1");
            foreach (KeyValuePair<long, ulong[]> e in Base)
                l.Add("if." + e.Key.ToString("x", CultureInfo.InvariantCulture) + "=" + e.Value[0].ToString(CultureInfo.InvariantCulture)
                    + "," + e.Value[1].ToString(CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, OwnRecord> e in Own)
                l.Add("own." + e.Key + "=" + D(e.Value.All) + "," + D(e.Value.Metered) + "," + e.Value.SinceUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, double[]> e in Days) l.Add("day." + e.Key + "=" + D(e.Value[0]) + "," + D(e.Value[1]));
            foreach (KeyValuePair<string, double[]> e in Shown) l.Add("shown." + e.Key + "=" + D(e.Value[0]) + "," + D(e.Value[1]));
            foreach (KeyValuePair<string, double[]> e in Told) l.Add("told." + e.Key + "=" + D(e.Value[0]) + "," + D(e.Value[1]));
            foreach (KeyValuePair<string, NetFigures> e in Nets)
                l.Add("net." + e.Key + "=" + e.Value.Period + "," + (e.Value.Bytes < 0 ? "-1" : D(e.Value.Bytes)) + ","
                    + (e.Value.Last < 0 ? "-1" : D(e.Value.Last)) + ","
                    + (e.Value.AnsweredUtc == DateTime.MinValue ? "0" : e.Value.AnsweredUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
            l.AddRange(AppsLines());
            foreach (SeenNet n in Seen.Values)
                l.Add("seen." + n.Id + "=" + n.Period + "," + (n.Metered ? "1" : "0") + "," + n.LastUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ","
                    + (n.MeteredSinceUtc == DateTime.MinValue ? "0" : n.MeteredSinceUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
            if (CoverPeriod.Length > 0)
                l.Add("cover=" + CoverPeriod + "," + (Covered ? "1" : "0") + ","
                    + (CoverSinceUtc == DateTime.MinValue ? "0" : CoverSinceUtc.Ticks.ToString(CultureInfo.InvariantCulture)));
            return l;
        }

        private static string D(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        // The app lists worth keeping: the latest period's (only this period's apps are ever asked about),
        // the networks that moved the most first, as many as MaxAppsBytes allows - counted as written, in
        // UTF-8: a path in Japanese takes three bytes a character. A list that cannot be written whole is not
        // written: that network's apps are asked again, never shown short.
        private List<string> AppsLines()
        {
            string latest = "";
            foreach (NetFigures f in Nets.Values) if (string.CompareOrdinal(f.Period, latest) > 0) latest = f.Period;
            List<KeyValuePair<string, NetFigures>> nets = new List<KeyValuePair<string, NetFigures>>();
            foreach (KeyValuePair<string, NetFigures> e in Nets)
                if (e.Value.Apps != null && e.Value.Period == latest && e.Value.Bytes >= 0 && e.Value.Apps.Count <= MaxAppsPerNet) nets.Add(e);
            nets.Sort(delegate(KeyValuePair<string, NetFigures> a, KeyValuePair<string, NetFigures> b)
            {
                int c = b.Value.Bytes.CompareTo(a.Value.Bytes);
                return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
            });
            List<string> l = new List<string>();
            int left = MaxAppsBytes;
            foreach (KeyValuePair<string, NetFigures> e in nets)
            {
                StringBuilder sb = new StringBuilder("apps." + e.Key + "=" + e.Value.Period + "|"
                    + e.Value.AppsUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                bool ok = e.Value.AppsUtc > DateTime.MinValue;
                foreach (WinApp a in e.Value.Apps)
                {
                    string id = a.Id ?? "", name = Plain(a.Name);
                    // An id is never altered (it is what the apps are told apart by): one that cannot be
                    // written as it is keeps the whole list out.
                    if (id.Length > MaxAppText || name.Length > MaxAppText || id.IndexOfAny(Separators) >= 0) { ok = false; break; }
                    sb.Append('|').Append(D(a.Bytes)).Append('*').Append(id).Append('*').Append(name);
                }
                if (!ok) continue;
                string line = sb.ToString();
                int bytes = Encoding.UTF8.GetByteCount(line) + 2;   // and its line end
                if (bytes > left) continue;
                left -= bytes;
                l.Add(line);
            }
            return l;
        }

        private static readonly char[] Separators = { '|', '*', '\r', '\n' };

        // Windows' name for an app, as written: the separators made spaces (a name only labels the line).
        private static string Plain(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c == '|' || c == '*' || c < ' ' ? ' ' : c);
            return sb.ToString().Trim();
        }

        // Written to a new file first and then put in place, so a crash halfway leaves the old one.
        public void Save()
        {
            Dirty = false;
            if (FilePath == null) return;
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = FilePath + ".new";
                File.WriteAllLines(tmp, Lines().ToArray(), new UTF8Encoding(false));
                if (!File.Exists(FilePath)) File.Move(tmp, FilePath);
                else
                {
                    try { File.Replace(tmp, FilePath, null); }
                    catch (IOException)
                    {
                        // A file system without the replace (FAT, some network folders): copied over instead.
                        File.Copy(tmp, FilePath, true);
                        File.Delete(tmp);
                    }
                }
                Existed = true;
            }
            catch (Exception ex) { Log.Write("data usage: writing datausage.ini", ex); }
        }

        public OwnRecord OwnFor(string key, DateTime sinceUtc)
        {
            OwnRecord r;
            if (!Own.TryGetValue(key, out r)) { r = new OwnRecord(); r.SinceUtc = sinceUtc; Own[key] = r; Dirty = true; }
            return r;
        }

        public double[] DayFor(string key)
        {
            double[] d;
            if (!Days.TryGetValue(key, out d)) { d = new double[2]; Days[key] = d; }
            return d;
        }
    }

    // The coordinator, owned by the overlay and called from its tick (UI thread). It reads nothing
    // while nothing wants it: not the DATA section, not the meter's reading, not the data limit's
    // notification.
    internal sealed class DataUsage : IDisposable
    {
        // How often what is looked at.
        //  - LoadView's own count of the adapters: every 10 s (a millisecond or two).
        //  - Which networks are connected and metered (the cheap look, see WinUsage.Look): a few seconds
        //    after an address came or went, at least 30 s apart (a minute, two ... five while addresses
        //    keep changing), and every five minutes besides, for a connection marked metered in Windows'
        //    settings meanwhile (no address changes then). Measured at about a quarter of a second, most of
        //    it waiting for Windows. Between a change and the look after it, no byte is counted as metered,
        //    so the home Wi-Fi after a phone's hotspot is never taken for the hotspot: the figure errs on
        //    the low side until Windows' next answer, and never tells of a limit not reached.
        //  - Windows' usage figures, which cost its data usage service seconds of processor time per
        //    question (see WinUsage): at the start (two minutes after a logon), a minute after a network
        //    change (at most every 15 minutes, and then even while changes go on), when a new period
        //    starts, two seconds after an option it depends on changed, otherwise at most every three hours
        //    and only after the adapters moved 16 MB (or after six quiet hours). A look in which not one
        //    question about a period was answered is tried again after 15 minutes, then 30, an hour and so
        //    on up to a day, and a try is never a look at every network.
        public const double OwnEverySec = 10;
        public const double LookEverySec = 5 * 60;
        public const double LookSettleSec = 5;
        public const double LookGapSec = 30;             // looks after address changes at least this far apart
        public const double WindowsEverySec = 3 * 60 * 60;
        public const double GateBytes = 16 * 1024.0 * 1024.0;
        public const double QuietSec = 6 * 60 * 60;
        public const double SettleSec = 60;              // a network change, until Windows is asked about it
        public const double ChangeGapSec = 15 * 60;      // ...and at most this often (a network that keeps
                                                         // dropping and coming back costs four looks an hour)
        public const double ContinueSec = 5 * 60;        // a look that left networks for the next one
        public const double RetrySec = 15 * 60, MaxRetrySec = 24 * 60 * 60;
        public const double ConfigQuietSec = 2;          // options being changed in Settings: asked once they rest
        public const double LogonUptimeSec = 10 * 60, LogonDelaySec = 2 * 60;
        // LoadView's own count from this recently before a question can be traffic Windows had not
        // counted yet when it answered; more than that above Windows' figure is an error, and goes.
        public const int LagMinutes = 10;
        public const double HoldSlackBytes = 16 * 1024.0 * 1024.0;
        public const double SaveEverySec = 5 * 60;
        // Windows says nothing went through, LoadView has counted this much: the service that collects
        // Windows' figures is switched off, and LoadView's own count is the one to show.
        public const double NotCollectingBytes = 16 * 1024.0 * 1024.0;
        // ...counted before the question, that is (see Build): where it was only counted after one, Windows is
        // asked again this soon, rather than at the regular time hours later.
        public const double ZeroRecheckSec = 15 * 60;

        // Stand-ins for Windows, for the tests.
        internal Func<List<IfRow>, bool> ReadIfs = NetIfs.Read;
        internal Func<DateTime> BootUtc = NetIfs.BootUtc;
        internal Func<long> UptimeMs = NetIfs.UptimeMs;
        internal Func<long> BootId = NetIfs.BootId;
        internal Func<WinQuery, WinResult> AskWindows;
        internal Func<DateTime, NetLook> LookNetworks;
        internal bool Inline = false;  // run Windows' questions on the calling thread (tests)
        internal TimeZoneInfo Zone = TimeZoneInfo.Local;

        private DataStore _store;          // read from its file when first needed
        private readonly string _storePath;
        private readonly WinUsage _win = new WinUsage();
        private readonly object _lock = new object();
        private bool _active;
        private volatile bool _running, _looking;   // a usage query / a cheap look is out
        private WinResult _arrived;       // handed over by the worker, taken by the next tick
        private NetLook _lookArrived;
        private bool _lookCame;
        private WinResult _result;        // the latest good one, kept when a later attempt fails
        private bool _windowsFailed;      // the latest attempt failed altogether
        private DateTime _lastAskUtc = DateTime.MinValue, _askCheckUtc = DateTime.MinValue, _firstAskUtc = DateTime.MinValue;
        // The last question that was not only a continuation (see WinQuery.Continuation), and the one the
        // figure in use is anchored to: continuations neither restart the waits nor move the anchor.
        private DateTime _regularAskUtc = DateTime.MinValue, _anchorAskUtc = DateTime.MinValue;
        private DateTime _retryUtc = DateTime.MinValue, _continueUtc = DateTime.MinValue, _configUtc = DateTime.MinValue;
        private DateTime _lastLookUtc = DateTime.MinValue, _changeUtc = DateTime.MinValue;
        private DateTime _lastTickUtc = DateTime.MinValue;   // to notice the clock going back
        private double _backoffSec;       // 0 = not failing
        private int _lastRemaining = -1;  // what the last look left for later (see Take)
        private bool _changeToAsk;        // a network change Windows has not been asked about yet
        private DateTime _changeToAskUtc = DateTime.MinValue;   // ...since when
        private volatile bool _addressChanged;   // told on a thread of the system's
        private bool _configChanged, _listening, _forceAsk;
        private DateTime _lastOwnUtc = DateTime.MinValue, _lastSaveUtc = DateTime.MinValue;
        private DateTime _prevOwnUtc = DateTime.MinValue;   // the last look at the adapters this run
        private double _unseenAtStart;
        private bool _sameBootAtStart = true;
        private long _bootId = -1;
        private bool _rebuild = true;     // something the picture depends on has moved
        private long _builtMinute = -1;
        private readonly List<IfRow> _rows = new List<IfRow>();
        private HashSet<Guid> _meteredAdapters = new HashSet<Guid>();
        private HashSet<string> _connectedIds = new HashSet<string>(StringComparer.Ordinal);   // at the last look
        private bool _lookedOnce;         // a look has answered since LoadView became active
        private bool _meteredKnown, _meteredPending;
        private DateTime _meteredAsOf = DateTime.MinValue;   // when the metered set in use was looked at
        private DateTime _pendingSinceUtc = DateTime.MinValue;   // the first change not yet settled by a look
        private DateTime _settledUtc = DateTime.MinValue;        // when a look last settled one
        private double _lookGapSec = LookGapSec;

        // LoadView's own count since it became active, all and metered: the part of it after a Windows
        // reading is added to that reading. The same since midnight, for today's figure.
        private double _sessionAll, _sessionMetered;
        private double _sessionDayAll, _sessionDayMetered;
        private string _sessionDay = "";
        private double _askedAtAll, _askedAtMetered, _askedAtDayAll, _askedAtDayMetered;   // when the query went out
        private double _askedLagAll, _askedLagMetered;
        private string _askedDay = "";
        private DateTime _askedStart = DateTime.MinValue;   // the period the last question was about
        private double _anchorAll, _anchorMetered, _anchorDayAll, _anchorDayMetered;       // ...for the reading in use
        private double _anchorLagAll, _anchorLagMetered;
        private string _anchorDay = "";
        // The own count by the minute, the last sixteen minutes (see LagMinutes).
        private readonly long[] _lagMinute = new long[16];
        private readonly double[] _lagAll = new double[16], _lagMetered = new double[16];

        // What is shown never goes back within a period: a new reading of Windows' that is a minute
        // behind LoadView's own count holds the figure until it has caught up - by no more than LoadView
        // counted just before the question (see LagMinutes). Per period, connections counted and source.
        private string _holdKey = "";
        private double _hold, _holdToday;
        private string _holdTodayKey = "";
        // Windows' latest figure and LoadView's count since, for the period shown: what is kept for the
        // next start (never the held figure, which may be ahead of it).
        private bool _freshValid;
        private string _freshPeriod = "";
        private bool _freshMetered;
        private double _freshUsed;

        // Settings, as last applied.
        private int _day = 1;
        private double _cap;
        private bool _meteredOnly, _wantToday = true, _wantLast, _wantProjection = true, _byApp = true, _winOne = true;
        private int _apps = 3;
        private string _optionsSig = "";

        private DataSnapshot _snap = new DataSnapshot();
        private string _snapSig = "";

        // Kept in this file (null: in memory only), read when something first wants the figures.
        public DataUsage(string storePath)
        {
            _storePath = storePath;
            AskWindows = _win.Run;
            LookNetworks = _win.Look;
        }

        internal DataUsage(DataStore store)
        {
            _store = store;
            AskWindows = _win.Run;
            LookNetworks = _win.Look;
        }

        public DataSnapshot Snapshot { get { return _snap; } }
        public bool Active { get { return _active; } }
        internal DataStore Store { get { return _store; } }
        internal WinUsage Windows { get { return _win; } }

        // Whether anything wants the figures at all.
        public static bool Wanted(Settings s)
        {
            return s.GetShow(Settings.SecData)
                || (s.MeterOn && s.MeterItems.Contains(TaskbarMeter.Data))
                || (s.NotifyOn && s.NotifyDataCap && s.DataCapGb > 0);
        }

        public void Configure(Settings s)
        {
            _day = DataPeriods.ClampDay(s.DataStartDay);
            _cap = s.DataCapGb > 0 ? s.DataCapGb * 1024.0 * 1024 * 1024 : 0;
            _meteredOnly = s.DataMeteredOnly;
            // The apps and the last period are only ever shown by the section: for the meter or the
            // notification alone, Windows is not asked for them (each is a question that costs).
            bool shown = s.GetShow(Settings.SecData);
            _apps = shown ? Math.Max(0, Math.Min(Settings.MaxDataApps, s.DataApps)) : 0;
            _wantToday = s.DataToday;
            _wantLast = shown && s.DataLast;
            _wantProjection = s.DataProjection;
            _byApp = s.GroupByApp;
            _winOne = s.WindowsAsOne;
            // What Windows is asked depends on these; anything else only changes how it is shown - the app
            // list's naming too (Group by app, Windows as one), which every answer brings in all four forms
            // (see WinResult.AppsFor). Asked once they have rested a moment (see ConfigQuietSec): Settings
            // applies every click live.
            string sig = _day + "|" + _meteredOnly + "|" + (_apps > 0) + "|" + _wantToday + "|" + _wantLast;
            if (sig != _optionsSig)
            {
                bool first = _optionsSig.Length == 0;
                _optionsSig = sig;
                if (!first) _configChanged = true;
            }
            _snapSig = "";   // shown again in the language and with the options now set
            _rebuild = true;
        }

        // From the overlay's tick. True when the snapshot changed. Between the looks at the adapters
        // (every 10 s) and Windows' answers there is nothing new, and nothing is done.
        public bool Tick(DateTime utc, DateTime local, bool wanted)
        {
            if (!wanted)
            {
                if (_active) Deactivate();
                return false;
            }
            if (!_active) Activate(utc, local);
            if (_lastTickUtc != DateTime.MinValue && utc < _lastTickUtc.AddSeconds(-1)) ClampClock(utc);
            _lastTickUtc = utc;

            if (_addressChanged)
            {
                // The latest change restarts the waits; until a look after it says which connection is
                // metered now, no byte is counted as metered (see SampleOwn). The changes of one switch (the
                // old addresses going, the new IPv4 and IPv6 ones coming) are one; another change soon after
                // a look settled the last one means addresses keep changing, and the looks spread out.
                _addressChanged = false;
                if (!_meteredPending)
                {
                    _pendingSinceUtc = utc;
                    if (_settledUtc != DateTime.MinValue && utc >= _settledUtc && (utc - _settledUtc).TotalSeconds < _lookGapSec)
                        _lookGapSec = Math.Min(LookEverySec, _lookGapSec * 2);
                    else _lookGapSec = LookGapSec;
                }
                _changeUtc = utc;   // a change while one is still to be settled is part of it (settled from the last)
                if (!_changeToAsk) _changeToAskUtc = utc;
                _changeToAsk = true;
                _meteredPending = true;
            }
            if (_configChanged) { _configChanged = false; _configUtc = utc; }

            if ((utc - _lastOwnUtc).TotalSeconds >= OwnEverySec || utc < _lastOwnUtc)
            {
                _lastOwnUtc = utc;
                SampleOwn(utc, local, false);
                _rebuild = true;
            }

            WinResult got = null;
            NetLook look = null;
            bool lookCame = false;
            lock (_lock)
            {
                if (_arrived != null) { got = _arrived; _arrived = null; }
                if (_lookCame) { look = _lookArrived; lookCame = true; _lookArrived = null; _lookCame = false; }
            }
            if (lookCame) TakeLook(look, utc, local);
            if (got != null) { Take(got, utc); _rebuild = true; }

            LookIfDue(utc);
            AskIfDue(utc, local);

            if (_store.Dirty && ((utc - _lastSaveUtc).TotalSeconds >= SaveEverySec || utc < _lastSaveUtc)) Save(utc);

            // The days left and the projection move with the clock, not with the data.
            long minute = local.Ticks / TimeSpan.TicksPerMinute;
            if (minute != _builtMinute) { _builtMinute = minute; _rebuild = true; }
            if (!_rebuild) return false;
            _rebuild = false;
            return Build(utc, local);
        }

        // Ask Windows again on the next tick (outside a failure's wait). For the tests: LoadView itself asks
        // only when something calls for it (see AskIfDue), each question being costly.
        internal void Refresh() { _forceAsk = true; }

        // An address came or went: on a thread of the system's, so only noted here (see Tick).
        internal void NetworkChanged() { _addressChanged = true; }

        // Windows is ending the session (shut down, restart, sign out) with LoadView running: nothing goes
        // unseen after this, so the next start after a restart of Windows needs no look at every network.
        // A sign-out (the same run of Windows goes on) or a shutdown cancelled after this lands here too:
        // the mark is used only by a start in the very next run of Windows (see Activate), and within one
        // run the counters tell what went unseen anyway.
        public void SessionEnding()
        {
            if (!_active || _store == null) return;
            _store.EndedWithSession = true;
            _store.Dirty = true;
            Save(DateTime.UtcNow);
        }

        // The clock went back (a time sync, a wrong clock put right): what was noted ahead of now is taken
        // as now, or the waits measured from it would last until the clock caught up.
        private void ClampClock(DateTime utc)
        {
            _store.Clamp(utc);
            if (_firstAskUtc > utc.AddSeconds(LogonDelaySec)) _firstAskUtc = utc.AddSeconds(LogonDelaySec);
            if (_retryUtc > utc.AddSeconds(_backoffSec)) _retryUtc = utc.AddSeconds(_backoffSec);
            if (_continueUtc > utc.AddSeconds(ContinueSec)) _continueUtc = utc.AddSeconds(ContinueSec);
            _lastAskUtc = Earlier(_lastAskUtc, utc);
            _regularAskUtc = Earlier(_regularAskUtc, utc);
            _anchorAskUtc = Earlier(_anchorAskUtc, utc);
            _configUtc = Earlier(_configUtc, utc);
            _changeUtc = Earlier(_changeUtc, utc);
            _changeToAskUtc = Earlier(_changeToAskUtc, utc);
            _pendingSinceUtc = Earlier(_pendingSinceUtc, utc);
            _settledUtc = Earlier(_settledUtc, utc);
            _meteredAsOf = Earlier(_meteredAsOf, utc);
            // The own count, the looks and the saves take a clock gone back as "due" by themselves.
        }

        private static DateTime Earlier(DateTime a, DateTime b) { return a > b ? b : a; }

        private void OnAddressChanged(object sender, EventArgs e) { _addressChanged = true; }

        private void Listen(bool on)
        {
            if (on == _listening) return;
            try
            {
                if (on) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnAddressChanged;
                else System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnAddressChanged;
                _listening = on;
            }
            catch (Exception ex) { Log.Write("data usage: network changes", ex); }
        }

        private void Activate(DateTime utc, DateTime local)
        {
            if (_store == null) _store = DataStore.Load(_storePath);
            _active = true;
            _unseenAtStart = 0;
            _sameBootAtStart = true;
            _lastTickUtc = utc;
            _lastRemaining = -1;
            _changeToAskUtc = _pendingSinceUtc = _settledUtc = DateTime.MinValue;
            _lookGapSec = LookGapSec;
            _lookedOnce = false;
            _sessionAll = _sessionMetered = _sessionDayAll = _sessionDayMetered = 0;
            _sessionDay = _askedDay = _anchorDay = "";
            _askedStart = DateTime.MinValue;
            _askedAtAll = _askedAtMetered = _askedAtDayAll = _askedAtDayMetered = _askedLagAll = _askedLagMetered = 0;
            _anchorAll = _anchorMetered = _anchorDayAll = _anchorDayMetered = _anchorLagAll = _anchorLagMetered = 0;
            for (int i = 0; i < _lagMinute.Length; i++) { _lagMinute[i] = 0; _lagAll[i] = _lagMetered[i] = 0; }
            _hold = _holdToday = 0;
            _holdKey = _holdTodayKey = "";
            _freshValid = false;
            _lastOwnUtc = utc;
            _prevOwnUtc = DateTime.MinValue;
            _lastSaveUtc = utc;
            _lastAskUtc = _askCheckUtc = _retryUtc = _continueUtc = _configUtc = _lastLookUtc = _changeUtc = DateTime.MinValue;
            _regularAskUtc = _anchorAskUtc = DateTime.MinValue;
            _backoffSec = 0;
            _changeToAsk = _configChanged = _forceAsk = false;
            _addressChanged = false;
            _meteredKnown = _meteredPending = false;
            _meteredAsOf = DateTime.MinValue;
            _connectedIds = new HashSet<string>(StringComparer.Ordinal);
            _rebuild = true;
            _store.Clamp(utc);   // times ahead of now are from before the clock was set back
            // Just after a logon, the first question waits a little: Windows has plenty to do then.
            long up = 0;
            try { up = UptimeMs(); } catch (Exception) { }
            _firstAskUtc = up < LogonUptimeSec * 1000 ? utc.AddSeconds(LogonDelaySec) : utc;
            try { _bootId = BootId(); } catch (Exception) { _bootId = -1; }
            long savedBootId = _store.BootId;
            // The end of a session counts only for the very next run of Windows: a whole run without
            // LoadView in between (or no boot id to tell) and it says nothing.
            bool ended = _store.EndedWithSession && _bootId >= 0 && savedBootId >= 0 && _bootId == savedBootId + 1;
            if (_store.EndedWithSession) { _store.EndedWithSession = false; _store.Dirty = true; }
            _sameBootAtStart = !(_bootId >= 0 && savedBootId >= 0 && _bootId != savedBootId);   // if the counters cannot be read
            SampleOwn(utc, local, true);
            // Who knows which networks were used while LoadView was not watching, so every network is
            // looked at (a few per look): on its first run; after traffic while it was closed within this
            // run of Windows; after a restart of Windows that LoadView did not see coming (it was closed
            // before, so the end of that run went unseen); and when it starts long after Windows did, with
            // traffic since. Not for the traffic of a start of Windows itself: that went over the network
            // connected now, which is asked about anyway.
            string key = DataPeriods.Key(DataPeriods.Start(local, _day));
            bool gap;
            if (!_store.Existed) gap = true;
            else if (_sameBootAtStart) gap = _unseenAtStart >= GateBytes;
            else if (!ended) gap = true;
            else gap = up >= LogonUptimeSec * 1000 && _unseenAtStart >= GateBytes;
            if (gap)
            {
                _store.CoverPeriod = key;
                _store.Covered = false;
                _store.CoverSinceUtc = utc;   // every network not asked about since is looked at again
                _store.Dirty = true;
            }
            else CarryCover(key, utc);
            Listen(true);
        }

        // A new period watched from its start, or after a gap without traffic, is watched as the last one was.
        // Not one that a new billing day made: the networks seen and the figures kept are filed under the old
        // periods, which neither this period nor the last one is - so every network is looked at again, for
        // both (a full look from now on; see WinQuery.Full and PrevWatched).
        private void CarryCover(string key, DateTime utc)
        {
            if (_store.CoverPeriod == key) return;
            DateTime old;
            bool dayMoved = DataPeriods.TryParseKey(_store.CoverPeriod, out old) && old.Day != _day;
            bool was = _store.CoverPeriod.Length > 0 && _store.Covered && !dayMoved;
            _store.CoverPeriod = key;
            _store.Covered = was;
            if (dayMoved) _store.CoverSinceUtc = utc;
            _store.Dirty = true;
        }

        // Nothing wants the figures any more: saved, and forgotten until something does again. A query
        // still out is simply dropped when it comes back.
        public void Deactivate()
        {
            if (!_active) return;
            Listen(false);
            Save(DateTime.UtcNow);
            _active = false;
            _result = null;
            _windowsFailed = false;
            _meteredKnown = false;
            _snap = new DataSnapshot();
            _snapSig = "";
            lock (_lock) { _arrived = null; _lookArrived = null; _lookCame = false; }
        }

        public void Save() { if (_active) Save(DateTime.UtcNow); }

        private void Save(DateTime utc)
        {
            if (_store == null) return;
            _lastSaveUtc = utc;
            // What the next start begins from before Windows has answered: Windows' figure and what
            // LoadView counted since - never more (the held figure can be ahead of it).
            if (_freshValid && _freshPeriod.Length > 0)
            {
                double[] sh;
                if (!_store.Shown.TryGetValue(_freshPeriod, out sh)) { sh = new double[2]; _store.Shown[_freshPeriod] = sh; }
                int i = _freshMetered ? 1 : 0;
                if (sh[i] != _freshUsed) { sh[i] = _freshUsed; _store.Dirty = true; }
            }
            if (_store.Dirty) _store.Save();   // written only when something in it changed
        }

        // ---------- LoadView's own count ----------

        // The adapters' counters since the last look, added to the period and the day they belong to.
        // On activation, also what went through while LoadView was not looking: since its last save if
        // Windows has not restarted since (the counters still run from the same start), or everything
        // since Windows started if it has - but nothing the first time ever, when there is no "last"
        // to count from.
        private void SampleOwn(DateTime utc, DateTime local, bool first)
        {
            bool ok;
            try { ok = ReadIfs(_rows); }
            catch (Exception ex) { Log.Write("data usage: adapter counters", ex); ok = false; }
            if (!ok) return;

            DateTime boot = BootUtc();
            long up = 0;
            try { up = UptimeMs(); } catch (Exception) { }
            bool unseen = first && _store.Existed;
            bool sameBoot = first && SameBoot(boot, up);
            if (first) _sameBootAtStart = sameBoot;
            DateTime unseenSince = sameBoot ? _store.SavedUtc : boot;

            double all = 0, metered = 0;
            bool baseChanged = false;
            Dictionary<long, ulong[]> seen = new Dictionary<long, ulong[]>();
            foreach (IfRow r in _rows)
            {
                if (!DataProfiles.Counts(r)) continue;
                seen[r.Luid] = new ulong[] { r.In, r.Out };
                ulong[] was;
                bool had = _store.Base.TryGetValue(r.Luid, out was);
                if (!had) baseChanged = true;
                double d;
                if (first)
                {
                    if (!unseen) continue;
                    if (sameBoot && had) d = Delta(r.In, was[0]) + Delta(r.Out, was[1]);
                    else d = (double)r.In + r.Out;   // an adapter that started since: all of it is new
                }
                else if (had) d = Delta(r.In, was[0]) + Delta(r.Out, was[1]);
                else d = (double)r.In + r.Out;       // plugged in since the last look
                all += d;
                // Between an address change and the look after it, a byte is not counted as metered: it may
                // be the next network's. Windows' next answer has them, on the low side till then.
                if (_meteredKnown && !_meteredPending && _meteredAdapters.Contains(r.Guid)) metered += d;
            }
            if (seen.Count != _store.Base.Count) baseChanged = true;
            _store.Base.Clear();
            foreach (KeyValuePair<long, ulong[]> e in seen) _store.Base[e.Key] = e.Value;
            _store.BootUtc = boot;
            _store.BootId = _bootId;
            _store.SavedUtc = utc;
            _store.UpMs = up;
            // Saved only when there is something new to keep.
            if (first || baseChanged || all > 0) _store.Dirty = true;

            if (first) _unseenAtStart = unseen ? all : 0;
            if (first && unseen && (all > 0 || metered > 0)) AddUnseen(all, metered, unseenSince, utc, local);
            else Add(all, metered, utc, local);
            _prevOwnUtc = utc;
        }

        // The same run of Windows as at the last save: Windows' own count of its starts says so - or, where
        // that cannot be read, the start of Windows worked out from the clock matches, or (the clock having
        // been set meanwhile) that start is not after the last save, Windows has been running longer than
        // it had then, and every adapter counter is still at or above where it was.
        private bool SameBoot(DateTime boot, long upMs)
        {
            if (_bootId >= 0 && _store.BootId >= 0) return _bootId == _store.BootId && upMs >= _store.UpMs;
            if (_store.BootUtc == DateTime.MinValue) return false;
            if (Math.Abs((boot - _store.BootUtc).TotalMinutes) < 2) return true;
            if (boot > _store.SavedUtc.AddMinutes(1)) return false;   // Windows started after it: a new run
            if (_store.UpMs <= 0 || upMs < _store.UpMs) return false;
            bool any = false;
            foreach (IfRow r in _rows)
            {
                ulong[] was;
                if (!DataProfiles.Counts(r) || !_store.Base.TryGetValue(r.Luid, out was)) continue;
                if (r.In < was[0] || r.Out < was[1]) return false;
                any = true;
            }
            return any;
        }

        // A counter that went back started again (the adapter was restarted): what it shows now is all new.
        internal static double Delta(ulong now, ulong was) { return now >= was ? (double)(now - was) : (double)now; }

        private void Add(double all, double metered, DateTime utc, DateTime local)
        {
            DateTime start = DataPeriods.Start(local, _day);
            // A period that began while LoadView was counting is counted from its start.
            DateTime startUtc = DataPeriods.ToUtc(start, Zone);
            DateTime since = _prevOwnUtc != DateTime.MinValue && _prevOwnUtc <= startUtc && utc >= startUtc ? startUtc : utc;
            OwnRecord r = _store.OwnFor(DataPeriods.Key(start), since);
            r.All += all;
            r.Metered += metered;
            double[] day = _store.DayFor(DataPeriods.Key(local.Date));
            day[0] += all;
            day[1] += metered;
            _sessionAll += all;
            _sessionMetered += metered;
            string dk = DataPeriods.Key(local.Date);
            if (dk != _sessionDay) { _sessionDay = dk; _sessionDayAll = _sessionDayMetered = 0; }
            _sessionDayAll += all;
            _sessionDayMetered += metered;
            long m = utc.Ticks / TimeSpan.TicksPerMinute;
            int slot = (int)(m % _lagMinute.Length);
            if (_lagMinute[slot] != m) { _lagMinute[slot] = m; _lagAll[slot] = _lagMetered[slot] = 0; }
            _lagAll[slot] += all;
            _lagMetered[slot] += metered;
        }

        // What LoadView counted in the last LagMinutes minutes.
        private double Lag(DateTime utc, bool metered)
        {
            long m = utc.Ticks / TimeSpan.TicksPerMinute;
            double sum = 0;
            for (int i = 0; i < _lagMinute.Length; i++)
                if (_lagMinute[i] > m - LagMinutes && _lagMinute[i] <= m) sum += metered ? _lagMetered[i] : _lagAll[i];
            return sum;
        }

        // What went through while LoadView was not looking. When that time spans the start of this
        // period, the count is split by time between the two, as if the rate had been even - the one
        // place this is a guess, and only for LoadView's own count.
        private void AddUnseen(double all, double metered, DateTime sinceUtc, DateTime utc, DateTime local)
        {
            DateTime start = DataPeriods.Start(local, _day);
            DateTime startUtc = DataPeriods.ToUtc(start, Zone);
            double share = 1;
            if (sinceUtc < startUtc && utc > sinceUtc)
                share = Math.Max(0, Math.Min(1, (utc - startUtc).TotalSeconds / (utc - sinceUtc).TotalSeconds));
            string key = DataPeriods.Key(start);
            OwnRecord now = _store.OwnFor(key, sinceUtc > startUtc ? sinceUtc : startUtc);
            now.All += all * share;
            now.Metered += metered * share;
            if (share < 1)
            {
                OwnRecord before;
                if (_store.Own.TryGetValue(DataPeriods.Key(DataPeriods.Previous(start)), out before))
                {
                    before.All += all * (1 - share);
                    before.Metered += metered * (1 - share);
                }
            }
            // Today's figure gets them only when all of that time was today: how much of a time spanning
            // earlier days fell on today is not known, and today is left without it rather than given the
            // other days' (LoadView's own count for today then starts now; Windows' answer has it all).
            if (sinceUtc >= DataPeriods.ToUtc(local.Date, Zone))
            {
                double[] day = _store.DayFor(DataPeriods.Key(local.Date));
                day[0] += all * share;
                day[1] += metered * share;
            }
            _store.Dirty = true;
        }

        // ---------- which networks are connected and metered (cheap) ----------

        private void LookIfDue(DateTime utc)
        {
            if (_looking || LookNetworks == null) return;
            bool due = _lastLookUtc == DateTime.MinValue || utc < _lastLookUtc || (utc - _lastLookUtc).TotalSeconds >= LookEverySec;
            if (!due && _meteredPending)
            {
                // After an address change: once it has settled - or, while changes keep coming, once the
                // gap has passed since the first of them - and never sooner than the gap after the last look.
                bool spaced = (utc - _lastLookUtc).TotalSeconds >= _lookGapSec;
                bool settled = utc >= _changeUtc.AddSeconds(LookSettleSec);
                bool churn = (utc - _pendingSinceUtc).TotalSeconds >= _lookGapSec;
                due = spaced && (settled || churn);
            }
            if (!due) return;
            _lastLookUtc = utc;
            _looking = true;
            Func<DateTime, NetLook> look = LookNetworks;
            DateTime at = utc;
            if (Inline) { LookArrive(SafeLook(look, at)); return; }
            try { ThreadPool.QueueUserWorkItem(delegate { LookArrive(SafeLook(look, at)); }); }
            catch (Exception ex) { _looking = false; Log.Write("data usage: networks", ex); }
        }

        private static NetLook SafeLook(Func<DateTime, NetLook> look, DateTime at)
        {
            try { return look(at); }
            catch (Exception ex) { Log.Write("data usage: networks", ex); return null; }
        }

        private void LookArrive(NetLook l)
        {
            lock (_lock) { _lookArrived = l; _lookCame = true; _looking = false; }
        }

        private void TakeLook(NetLook l, DateTime utc, DateTime local)
        {
            if (l == null) return;   // Windows would not say: what was known stays
            bool sameNets = _lookedOnce && l.Connected.Count == _connectedIds.Count;
            if (sameNets) foreach (string id in l.Connected.Keys) if (!_connectedIds.Contains(id)) { sameNets = false; break; }

            // Other networks connected than at the last look, with no address change told (one can be
            // missed): Windows is asked about it as about a change - and what LoadView counted as metered
            // meanwhile may have been the other network's, so it is no reason to hold the figure up then.
            if (_lookedOnce && !sameNets)
            {
                if (!_changeToAsk) _changeToAskUtc = utc;
                _changeToAsk = true;
                if (!_meteredPending)
                    for (int i = 0; i < _lagMetered.Length; i++) _lagMetered[i] = 0;
            }
            Metered(l.MeteredAdapters, l.StartedUtc);

            // Networks seen connected this period, and whether they were metered then: Windows is asked
            // about these (and only these, while LoadView watches), and metered only counts them by it.
            string key = DataPeriods.Key(DataPeriods.Start(local, _day));
            // One connected at the last look and gone now was used until some time in between: seen as
            // of now, so that Windows is asked about its last minutes too.
            foreach (string id in _connectedIds)
            {
                SeenNet gone;
                if (l.Connected.ContainsKey(id) || !_store.Seen.TryGetValue(DataStore.SeenKey(key, id), out gone)) continue;
                if (gone.LastUtc < l.StartedUtc) { gone.LastUtc = l.StartedUtc; _store.Dirty = true; }
            }
            _connectedIds = new HashSet<string>(l.Connected.Keys, StringComparer.Ordinal);
            _lookedOnce = true;
            foreach (KeyValuePair<string, bool> e in l.Connected)
            {
                string sk = DataStore.SeenKey(key, e.Key);
                SeenNet n;
                bool had = _store.Seen.TryGetValue(sk, out n);
                if (!had)
                {
                    n = new SeenNet();
                    n.Id = e.Key;
                    n.Period = key;
                    _store.Seen[sk] = n;
                }
                // Seen unmetered before this period and metered now (marked so in Windows' settings): it
                // counts as metered from now on, not for the whole period.
                if (e.Value && had && !n.Metered && n.MeteredSinceUtc == DateTime.MinValue) n.MeteredSinceUtc = l.StartedUtc;
                n.Metered = e.Value;
                n.LastUtc = l.StartedUtc;
                _store.Dirty = true;
            }
        }

        // The metered adapters as a look (or a question) found them - if it was made once the last
        // network change had settled, and is not older than what is in use.
        private void Metered(HashSet<Guid> adapters, DateTime asOf)
        {
            if (_changeUtc != DateTime.MinValue && asOf < _changeUtc.AddSeconds(LookSettleSec)) return;
            if (_meteredKnown && asOf < _meteredAsOf) return;
            _meteredAdapters = adapters;
            _meteredAsOf = asOf;
            _meteredKnown = true;
            if (_meteredPending) _settledUtc = asOf;
            _meteredPending = false;
        }

        // ---------- Windows' figures ----------

        private void AskIfDue(DateTime utc, DateTime local)
        {
            // An answer that came after this tick looked for one is still to be taken: until it is (next
            // tick), the question counts as out - or a retry due now would ask again at once, and the answer
            // would then be anchored to the new question's counts.
            bool busy;
            lock (_lock) busy = _running || _arrived != null;
            if (busy || utc < _firstAskUtc) return;
            DateTime start = DataPeriods.Start(local, _day);
            bool first = _lastAskUtc == DateTime.MinValue;
            bool back = !first && utc < _lastAskUtc;   // the clock went back
            double since = first || back || utc < _regularAskUtc ? double.MaxValue : (utc - _regularAskUtc).TotalSeconds;
            bool failing = _backoffSec > 0;
            bool retry = failing && (utc >= _retryUtc || back);
            bool newPeriod = _askedStart != DateTime.MinValue && start != _askedStart;
            bool config = _configUtc != DateTime.MinValue && (utc < _configUtc || (utc - _configUtc).TotalSeconds >= ConfigQuietSec);
            // A network change: once it has settled - or once the gap has passed since the first change not
            // asked about, while changes go on.
            bool changed = _changeToAsk && since >= ChangeGapSec && (utc < _changeUtc || (utc - _changeUtc).TotalSeconds >= SettleSec
                || utc < _changeToAskUtc || (utc - _changeToAskUtc).TotalSeconds >= ChangeGapSec);
            bool cont = _continueUtc != DateTime.MinValue && (utc >= _continueUtc || back);
            bool timed = since >= WindowsEverySec;
            if (failing && !retry && !first) return;   // while failing, only the retry asks
            bool zero = since >= ZeroRecheckSec && ZeroToCheck(DataPeriods.Key(start));
            bool now = first || retry || _forceAsk || newPeriod || config || changed || cont || zero;
            if (first || newPeriod || config) _lastRemaining = -1;   // a different look: what it leaves is not compared
            if (!now)
            {
                if (!timed) return;
                // The regular look: only with something moved, or after quiet hours - checked every 10 s,
                // since the count that decides it moves that often.
                if (utc >= _askCheckUtc && utc < _askCheckUtc.AddSeconds(OwnEverySec)) return;
                _askCheckUtc = utc;
                if (_sessionAll - _askedAtAll < GateBytes && since < QuietSec) return;
            }

            // The figure a question is anchored to: LoadView's own count right before it.
            if (_lastOwnUtc != utc) { _lastOwnUtc = utc; SampleOwn(utc, local, false); _rebuild = true; }
            string key = DataPeriods.Key(start), day = DataPeriods.Key(local.Date);
            CarryCover(key, utc);

            WinQuery q = new WinQuery();
            q.PeriodStart = start;
            q.PrevStart = DataPeriods.Previous(start);
            q.TodayStart = local.Date;
            q.Now = local;
            q.NowUtc = utc;
            q.Zone = Zone;
            q.MeteredOnly = _meteredOnly;
            q.WantToday = _wantToday;
            q.WantApps = _apps > 0;
            q.Apps = Math.Max(_apps, 1);
            q.WantLast = _wantLast;
            q.ByApp = _byApp;
            q.WinOne = _winOne;
            q.Full = !_store.Covered && !failing;   // a retry is never a look at every network
            q.Continuation = cont && !(first || retry || _forceAsk || newPeriod || config || changed || zero);
            q.FullSinceUtc = Earlier(_store.CoverSinceUtc, utc);
            string prevKey = DataPeriods.Key(q.PrevStart);
            q.PrevWatched = _store.Covered && _store.CoverSinceUtc <= DataPeriods.ToUtc(q.PrevStart, Zone);
            q.Known = new Dictionary<string, NetFigures>(StringComparer.Ordinal);
            q.Prev = new Dictionary<string, NetFigures>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, NetFigures> e in _store.Nets)
            {
                if (e.Value.AnsweredUtc > utc) { e.Value.AnsweredUtc = utc; DataStore.DropApps(e.Value); }   // see DataStore.Clamp
                if (e.Value.Period == key) q.Known[e.Key] = e.Value;
                else if (e.Value.Period == prevKey) q.Prev[e.Key] = e.Value;
            }
            q.Seen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            q.SeenMetered = new Dictionary<string, bool>(StringComparer.Ordinal);
            q.MeteredSince = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            q.PrevSeen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (SeenNet n in _store.Seen.Values)
            {
                DateTime last = Earlier(n.LastUtc, utc);
                if (n.Period == prevKey) { q.PrevSeen[n.Id] = last; continue; }
                if (n.Period != key) continue;
                q.Seen[n.Id] = last;
                q.SeenMetered[n.Id] = n.Metered;
                if (n.Metered && n.MeteredSinceUtc != DateTime.MinValue)
                    q.MeteredSince[n.Id] = TimeZoneInfo.ConvertTimeFromUtc(Earlier(n.MeteredSinceUtc, utc), Zone).Date;
            }
            q.AnchorUtc = _anchorAskUtc;
            _lastAskUtc = utc;
            _configUtc = _continueUtc = DateTime.MinValue;
            _askedStart = start;
            if (!q.Continuation)
            {
                // What the answer will be anchored to (see Take); a continuation is anchored to the last one.
                _regularAskUtc = utc;
                _forceAsk = _changeToAsk = false;
                _askedAtAll = _sessionAll;
                _askedAtMetered = _sessionMetered;
                _askedLagAll = Lag(utc, false);
                _askedLagMetered = Lag(utc, true);
                _askedDay = day;
                bool sameDay = _sessionDay == _askedDay;
                _askedAtDayAll = sameDay ? _sessionDayAll : 0;
                _askedAtDayMetered = sameDay ? _sessionDayMetered : 0;
            }
            _running = true;

            Func<WinQuery, WinResult> ask = AskWindows;
            if (Inline) { Arrive(Ask(ask, q)); return; }
            try { ThreadPool.QueueUserWorkItem(delegate { Arrive(Ask(ask, q)); }); }
            catch (Exception ex)
            {
                Log.Write("data usage: Windows' figures", ex);
                WinResult f = new WinResult();
                f.Error = ex.GetType().Name;
                Arrive(f);
            }
        }

        // Windows' answer in use says nothing went through this period, LoadView had counted too little before
        // the question to call that a service that is off (see Build), and has counted that much since: worth
        // asking again soon - a period that had only just begun when asked, or a service that is off, told
        // apart within minutes rather than at the regular question. Once told apart it waits as ever: a service
        // that is off keeps saying 0, but LoadView then counted plenty before the question too.
        private bool ZeroToCheck(string key)
        {
            WinResult w = _result;
            if (w == null || w.PeriodKey != key || w.MeteredOnly != _meteredOnly || w.Period > 0) return false;
            OwnRecord own;
            _store.Own.TryGetValue(key, out own);
            double ownUsed = own == null ? 0 : (_meteredOnly ? own.Metered : own.All);
            double since = Math.Max(0, _meteredOnly ? _sessionMetered - _anchorMetered : _sessionAll - _anchorAll);
            return ownUsed - since < NotCollectingBytes && since >= NotCollectingBytes;
        }

        private static WinResult Ask(Func<WinQuery, WinResult> ask, WinQuery q)
        {
            try { return ask(q); }
            catch (Exception ex)
            {
                // WinRT itself could not be loaded (a Windows without it): a failure like any other.
                Log.Write("data usage: Windows' figures", ex);
                WinResult r = new WinResult();
                r.Error = ex.GetType().Name;
                return r;
            }
        }

        private void Arrive(WinResult r)
        {
            lock (_lock) { _arrived = r; _running = false; }
        }

        private void Take(WinResult r, DateTime utc)
        {
            // Which connections are metered comes with every answer, a failed one too - if it was asked
            // after the last network change had settled.
            if (r.MeteredKnown) Metered(r.MeteredAdapters ?? new HashSet<Guid>(), r.StartedUtc);
            // Everything waits only when not one question about a period was answered, or the networks
            // could not be listed; one network's failing questions are that network's (see WinUsage).
            if (!r.Ok)
            {
                _backoffSec = _backoffSec <= 0 ? RetrySec : Math.Min(MaxRetrySec, _backoffSec * 2);
                _retryUtc = _lastAskUtc.AddSeconds(_backoffSec);
                _windowsFailed = true;
                return;
            }
            _backoffSec = 0;
            _retryUtc = DateTime.MinValue;
            _windowsFailed = false;
            _result = r;
            // The networks' figures, kept for the next start (see WinUsage).
            List<string> old = new List<string>();
            foreach (KeyValuePair<string, NetFigures> e in _store.Nets) if (e.Value.Period == r.PeriodKey) old.Add(e.Key);
            foreach (string k in old) _store.Nets.Remove(k);
            foreach (KeyValuePair<string, NetFigures> e in r.Figures) _store.Nets[e.Key] = e.Value;
            if (r.WasFull && r.Stale == 0 && _store.CoverPeriod == r.PeriodKey) _store.Covered = true;
            // What was left goes on five minutes later - as long as each look gets further than the last.
            if (r.Remaining > 0 && (_lastRemaining < 0 || r.Remaining < _lastRemaining)) _continueUtc = utc.AddSeconds(ContinueSec);
            _lastRemaining = r.Remaining > 0 ? r.Remaining : -1;
            _store.Dirty = true;
            // A continuation asked nothing that moved since the last anchor (see WinQuery.Continuation):
            // the figures in it go with that anchor still.
            if (r.Continuation) return;
            _anchorAskUtc = r.StartedUtc;
            _anchorAll = _askedAtAll;
            _anchorMetered = _askedAtMetered;
            _anchorLagAll = _askedLagAll;
            _anchorLagMetered = _askedLagMetered;
            _anchorDay = _askedDay;
            _anchorDayAll = _askedAtDayAll;
            _anchorDayMetered = _askedAtDayMetered;
        }

        // ---------- the picture ----------

        private bool Build(DateTime utc, DateTime local)
        {
            DateTime start = DataPeriods.Start(local, _day);
            string key = DataPeriods.Key(start);
            string today = DataPeriods.Key(local.Date);
            DataSnapshot s = new DataSnapshot();
            s.PeriodKey = key;
            s.PeriodStart = start;
            s.PeriodEnd = DataPeriods.End(start);
            s.DaysLeft = DataPeriods.DaysLeft(local, s.PeriodEnd);
            s.Cap = _cap;
            s.MeteredOnly = _meteredOnly;
            s.CountedSince = start;

            OwnRecord own;
            _store.Own.TryGetValue(key, out own);
            double ownUsed = own == null ? 0 : (_meteredOnly ? own.Metered : own.All);
            double[] day;
            _store.Days.TryGetValue(today, out day);
            double ownToday = day == null ? 0 : day[_meteredOnly ? 1 : 0];

            // Windows' figures when they are for this period and these connections - the latest good
            // ones, even if a later attempt failed - unless Windows says nothing went through while
            // LoadView counted plenty: then the service that collects them is off. Plenty as of the
            // question: what LoadView counted after it is not in the answer yet (a period that has just
            // begun, asked about at once, would otherwise look so within minutes, until the next question).
            WinResult w = _result;
            bool winFits = w != null && w.PeriodKey == key && w.MeteredOnly == _meteredOnly;
            double sinceAsk = Math.Max(0, _meteredOnly ? _sessionMetered - _anchorMetered : _sessionAll - _anchorAll);
            bool collecting = winFits && !(w.Period <= 0 && ownUsed - sinceAsk >= NotCollectingBytes);
            double[] shown;
            double fresh = -1, allowance = 0;
            _freshValid = false;
            if (collecting)
            {
                s.Source = DataSource.Windows;
                s.WindowsReadUtc = _anchorAskUtc != DateTime.MinValue ? _anchorAskUtc : w.StartedUtc;   // see Take
                s.Used = fresh = w.Period + sinceAsk;
                allowance = (_meteredOnly ? _anchorLagMetered : _anchorLagAll) + HoldSlackBytes;
                _freshValid = true;
                _freshPeriod = key;
                _freshMetered = _meteredOnly;
                _freshUsed = fresh;
                if (_wantToday)
                {
                    if (w.TodayKey == today && w.Today >= 0)
                    {
                        double sinceDay = _sessionDay != today ? 0 : (_anchorDay != today
                            ? (_meteredOnly ? _sessionDayMetered : _sessionDayAll)
                            : (_meteredOnly ? _sessionDayMetered - _anchorDayMetered : _sessionDayAll - _anchorDayAll));
                        s.Today = w.Today + Math.Max(0, sinceDay);
                    }
                    // Past midnight since Windows was read, or a day Windows' days do not match (a clock
                    // change): LoadView's own count for today.
                    else s.Today = ownToday;
                }
                if (_wantLast && w.Last >= 0) s.Last = w.Last;
                s.Apps = w.AppsFor(_byApp, _winOne);
                s.MeteredUnknown = _meteredOnly && !_meteredKnown;
            }
            else if (w == null && !_windowsFailed)
            {
                // Windows has not answered yet this session (it takes a few seconds). The figure last
                // shown, and what has gone through since LoadView started, are a good start; with
                // neither, it says it is reading.
                if (!_store.Shown.TryGetValue(key, out shown) || shown[_meteredOnly ? 1 : 0] <= 0)
                {
                    s.Message = Lang.T("Reading Windows' figures…");
                    return Publish(s);
                }
                s.Source = DataSource.Windows;
                s.Used = shown[_meteredOnly ? 1 : 0] + (_meteredOnly ? _sessionMetered : _sessionAll);
                if (_wantToday) s.Today = ownToday;
                s.MeteredUnknown = _meteredOnly && !_meteredKnown;
            }
            else
            {
                // LoadView's own count: Windows could not be read, or does not collect the figures.
                s.Source = DataSource.Own;
                s.Used = ownUsed;
                if (own != null)
                {
                    DateTime sinceLocal = TimeZoneInfo.ConvertTimeFromUtc(own.SinceUtc, Zone);
                    if (sinceLocal > start) s.CountedSince = sinceLocal;
                }
                if (_wantToday) s.Today = ownToday;
                if (_wantLast)
                {
                    OwnRecord last;
                    if (_store.Own.TryGetValue(DataPeriods.Key(DataPeriods.Previous(start)), out last))
                        s.Last = _meteredOnly ? last.Metered : last.All;
                }
                s.MeteredUnknown = _meteredOnly && !_meteredKnown;
            }

            // Never back within a period (see _hold) - but no further above Windows' figure than LoadView
            // counted just before it was asked.
            string hk = key + "|" + _meteredOnly + "|" + s.Source;
            if (hk != _holdKey) { _holdKey = hk; _hold = 0; }
            if (fresh >= 0 && _hold > fresh + allowance) _hold = fresh;
            if (s.Used < _hold) s.Used = _hold; else _hold = s.Used;
            if (s.Today >= 0)
            {
                string tk = today + "|" + _meteredOnly;
                if (tk != _holdTodayKey) { _holdTodayKey = tk; _holdToday = 0; }
                if (_holdToday > s.Today + allowance) _holdToday = s.Today;
                if (s.Today < _holdToday) s.Today = _holdToday; else _holdToday = s.Today;
                if (s.Today > s.Used) s.Today = s.Used;
            }

            if (_wantProjection && s.CountedSince == start)
                s.Projected = DataPeriods.Projection(s.Used, start, utc, Zone);
            s.Ready = true;
            return Publish(s);
        }

        private bool Publish(DataSnapshot s)
        {
            // Compared at the precision it is shown with, so the section repaints when a figure it shows
            // moves, not on every tick.
            StringBuilder sb = new StringBuilder();
            sb.Append(s.Ready).Append('|').Append(s.Message).Append('|').Append(s.Source).Append('|')
              .Append(DataText.Amount(s.Used)).Append('|').Append(DataText.Amount(s.Today)).Append('|')
              .Append(DataText.Amount(s.Last)).Append('|').Append(s.Last >= 0).Append(s.Today >= 0).Append('|')
              .Append(s.Cap).Append('|').Append(DataText.Amount(s.Projected)).Append(s.Projected >= 0).Append('|')
              .Append(s.DaysLeft).Append('|').Append(s.PeriodKey).Append('|').Append(s.CountedSince.Ticks).Append('|')
              .Append(s.MeteredOnly).Append(s.MeteredUnknown).Append('|').Append(s.WindowsReadUtc.Ticks).Append('|')
              .Append(Lang.Code);
            foreach (DataApp a in s.Apps) sb.Append('|').Append(a.Key).Append(a.Name).Append(DataText.Amount(a.Bytes));
            string sig = sb.ToString();
            _snap = s;
            if (sig == _snapSig) return false;
            _snapSig = sig;
            return true;
        }

        // ---------- the data limit's notifications ----------

        // Whether the notice for this share of the limit (80 or 100) was told this period, for this limit.
        public bool Told(string periodKey, int level, double capGb)
        {
            double[] t;
            if (_store == null || !_store.Told.TryGetValue(periodKey, out t)) return false;
            return t[level >= 100 ? 1 : 0] == capGb && capGb > 0;
        }

        // Called once the notice has really been shown (see Notifier.Release).
        public void MarkTold(string periodKey, int level, double capGb)
        {
            if (_store == null) return;
            double[] t;
            if (!_store.Told.TryGetValue(periodKey, out t)) { t = new double[2]; _store.Told[periodKey] = t; }
            t[level >= 100 ? 1 : 0] = capGb;
            if (level >= 100) t[0] = capGb;   // past the limit, the 80 % notice has nothing to add
            _store.Dirty = true;
            Save(DateTime.UtcNow);
        }

        // The overlay saves when it closes; this catches what changed after that (nothing, normally).
        public void Dispose()
        {
            Listen(false);
            if (_active && _store != null) Save(DateTime.UtcNow);   // written only if something changed
        }
    }
}
