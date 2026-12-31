using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LoadView
{
    // Which drives anything wants: none, only the fixed ones (all the disk-space notification looks at),
    // or every drive, as the DRIVES section and the meter show them.
    internal enum DriveNeed { None, Fixed, All }

    // A drive as Windows lists it, before anything is asked of it: its root and its kind. Neither goes to
    // a network drive's server.
    internal struct DriveSlot
    {
        public string Name;
        public DriveType Type;
        public DriveInfo Info;   // null in the tests
    }

    // Background provider for things that can be slow or block: drive enumeration
    // (incl. mapped network drives), the internal LAN IP, and the external/public IP.
    // Kept off the UI thread so a disconnected share or a slow web lookup never stalls
    // the overlay. Only what the overlay shows or watches is read (see SetWanted).
    internal sealed class SystemInfoProvider : IDisposable
    {
        private const double GiB = 1024.0 * 1024.0 * 1024.0;

        // How often each thing is read while it is wanted. The LAN IP every LanRefreshSec (the setting),
        // and sooner when an address changes - but not more often than every 2 s, which a VPN that keeps
        // dropping would otherwise set the pace of (one that comes meanwhile is read once the 2 s are up). A
        // network drive is asked at most every 15 s: each question goes to its server, which can keep a NAS
        // awake, or hang on a share that is gone.
        private const double DrivesEverySec = 3;
        private const double NetDriveEverySec = 15;
        private const double LanEventGapSec = 2;

        private readonly object _lock = new object();
        private DriveLine[] _drives = new DriveLine[0];
        private string _internalIp = "";
        private string _externalIp = "";
        private string _wanCountry = "";
        private string _wanCc = "";

        // Off until the overlay passes the setting on. It used to start out on, and the worker's first
        // pass runs straight away - before the setting arrived - so even with the public IP switched off
        // every start made one request to api.ipify.org.
        private volatile bool _extOn;
        private volatile bool _geoOn;    // resolve the country of the WAN IP
        private volatile bool _flagOn;   // also download the country flag image
        public volatile int LanRefreshSec = 10;
        public volatile int WanRefreshSec = 600;

        // The user's switches. Each wakes the worker: switched off, what was found goes at once; on, it is
        // looked up at once (if something wants it).
        public bool ExternalIpEnabled
        {
            get { return _extOn; }
            set
            {
                if (_extOn == value) return;
                // Switched on again: asked at once, not after the retry wait of the lookup before.
                if (value) lock (_lock) { _lastExtAttempt = DateTime.MinValue; }
                _extOn = value;
                Kick();
            }
        }
        public bool GeoEnabled { get { return _geoOn; } set { if (_geoOn != value) { _geoOn = value; Kick(); } } }
        public bool FlagEnabled
        {
            get { return _flagOn; }
            set
            {
                if (_flagOn == value) return;
                if (value) _flagRetry = true;   // switched on again: a flag that failed is asked for at once
                _flagOn = value;
                Kick();
            }
        }

        // What the overlay shows or watches (under _lock). Until it first says, the LAN IP and every drive
        // are read once, so the first layout has them as it always did; the public IP is not.
        private bool _wantLan = true, _wantWan, _wanShown;
        private DriveNeed _wantDrives = DriveNeed.All;
        // Read on the next pass whatever the timers say: just wanted again. _lanChanged: an address changed
        // (read once LanEventGapSec has passed since the last read).
        private volatile bool _lanDue, _drivesDue, _lanChanged;

        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop;
        private readonly object _hookLock = new object();
        private bool _hooked;   // subscribed to address changes (while the LAN IP is wanted)
        private DateTime _lastExtAttempt = DateTime.MinValue;
        // The country and its code are those of _lastGeoIp, and are handed out only while that is the IP
        // shown: never beside another one. _geoForce: looked up again even for the same IP (Refresh WAN now).
        private string _lastGeoIp = "";
        private bool _geoForce;

        // The flag files (worker thread only, except _flagBad*, under _lock, and _flagRetry): the one found
        // whole this session; a download that failed, not tried again for a while - 2 min, then 10, then an
        // hour - unless the IP changes, Refresh WAN now or Show flag is switched on again (_flagRetry); one the
        // overlay could not use. _flagGen counts the files saved, so the overlay knows when to look again.
        // _flagSaved*: the last flag saved, and when - one that has to be fetched again within FlagLostSec
        // of that (something deletes or damages it) counts as a failure, so it never sets the pace of downloads.
        private const double FlagLostSec = 300;
        private string _flagOkCc;
        private string _flagFailCc = "";
        private int _flagFails;
        private DateTime _flagFailUtc = DateTime.MinValue;
        private string _flagSavedCc;
        private DateTime _flagSavedUtc = DateTime.MinValue;
        private volatile bool _flagRetry;
        private string _flagBadCc;
        private int _flagBadGen;
        private volatile int _flagGen;

        // Network drives' last answers, by drive (worker thread only).
        private sealed class NetRead { public DateTime At; public bool Ready; public DriveLine Line; }
        private readonly Dictionary<string, NetRead> _netDrives = new Dictionary<string, NetRead>(StringComparer.OrdinalIgnoreCase);

        // Tests answer here instead of the network, the adapters and the drives - no test reaches a real
        // service. Fetch: (url, cap) -> the reply's body, or null.
        internal Func<string, int, byte[]> FetchForTest = null;
        internal Func<string> LanReadForTest = null;
        internal Func<DriveSlot[]> DriveListForTest = null;
        internal Func<string, DriveLine?> DriveReadForTest = null;

        // Where the flags are kept; tests point it at a folder of their own.
        internal string FlagDir = DefaultFlagDir();

        // The worker's passes begun and finished: a test waits until every pass begun before a change it made
        // has finished, after which the change has surely been seen.
        internal int PassesBegun, PassesDone;

        public SystemInfoProvider() : this(false) { }

        // idle: nothing is read before the first SetWanted - for the tests, which put their stand-ins in
        // place first.
        internal SystemInfoProvider(bool idle)
        {
            if (idle) { _wantLan = false; _wantDrives = DriveNeed.None; }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.SysInfo";
            _thread.Start();
        }

        public DriveLine[] Drives() { lock (_lock) { return _drives; } }
        public string InternalIp() { lock (_lock) { return _internalIp; } }
        public string ExternalIp() { lock (_lock) { return _externalIp; } }
        public string WanCountry() { lock (_lock) { return _externalIp == _lastGeoIp ? _wanCountry : ""; } }
        public string WanCc() { lock (_lock) { return _externalIp == _lastGeoIp ? _wanCc : ""; } }

        // A new flag file has been saved since the overlay last looked when this has moved.
        public int FlagGeneration { get { return _flagGen; } }

        // What the overlay shows or watches (see OverlayForm.ApplyNetInputs); nothing else is read. lan: the
        // IP section; drives: see DriveNeed; wan: the public IP, for the section or the "public IP changed"
        // notification; wanShown: on screen, so its country and flag are looked up too. Something wanted
        // again is read on the next pass - at once, as this wakes the worker - so nothing shows stale. The
        // public IP is asked again only once its last answer is older than its refresh time; an answer that
        // old is not shown again while the new one comes.
        public void SetWanted(bool lan, DriveNeed drives, bool wan, bool wanShown)
        {
            bool kick;
            lock (_lock)
            {
                kick = (lan && !_wantLan) || drives > _wantDrives || (wan && !_wantWan) || (wanShown && !_wanShown);
                if (lan && !_wantLan) _lanDue = true;
                if (drives > _wantDrives) _drivesDue = true;
                if (wan && !_wantWan && HaveIp(_externalIp) && Since(_lastExtAttempt, DateTime.UtcNow) >= WanEverySec())
                    _externalIp = "";
                _wantLan = lan;
                _wantDrives = drives;
                _wantWan = wan;
                _wanShown = wanShown;
            }
            HookAddressChanges(lan);
            if (kick) Kick();
        }

        // Force an immediate WAN IP + geo refresh (a failed flag is fetched again with it).
        public void RefreshWanNow()
        {
            lock (_lock) { _lastExtAttempt = DateTime.MinValue; _geoForce = true; }
            Kick();
        }

        private void Kick()
        {
            try { _wake.Set(); } catch { }
        }

        private static bool HaveIp(string ip) { return ip.Length > 0 && ip != "—"; }

        private int WanEverySec() { int s = WanRefreshSec; return s < 5 ? 5 : s; }

        // Seconds from then to now; a clock set back counts as long ago, so nothing waits for the clock to
        // catch up.
        private static double Since(DateTime then, DateTime now)
        {
            double s = (now - then).TotalSeconds;
            return s >= 0 ? s : double.MaxValue;
        }

        // ---------- the worker ----------

        private void Loop()
        {
            DateTime lastDrives = DateTime.MinValue, lastLan = DateTime.MinValue;
            while (!_stop)
            {
                Interlocked.Increment(ref PassesBegun);
                DateTime now = DateTime.UtcNow;
                bool lan, wan;
                DriveNeed drives;
                lock (_lock) { lan = _wantLan; drives = _wantDrives; wan = _wantWan; }

                if (drives != DriveNeed.None && (_drivesDue || Since(lastDrives, now) >= DrivesEverySec))
                {
                    _drivesDue = false;
                    lastDrives = now;
                    try { RefreshDrives(drives, now); } catch (Exception ex) { Log.Write("drives", ex); }
                }
                double sinceLan = Since(lastLan, now);
                if (lan && (_lanDue || sinceLan >= Math.Max(2, LanRefreshSec) || (_lanChanged && sinceLan >= LanEventGapSec)))
                {
                    _lanDue = false;
                    _lanChanged = false;
                    lastLan = now;
                    try { RefreshInternalIp(); } catch (Exception ex) { Log.Write("LAN IP", ex); }
                }
                try { RefreshExternalIp(now); } catch { }
                try { RefreshWanGeo(now); } catch { }
                Interlocked.Increment(ref PassesDone);

                // Woken at once by a change of what is wanted, an address change or Dispose. Otherwise a look
                // every second while anything is wanted (the timers above), and none at all while nothing is;
                // an address change that has to wait for its 2 s is looked at as soon as they are up.
                if (_stop) break;
                bool any = lan || drives != DriveNeed.None || (wan && _extOn);
                int wait = any ? 1000 : Timeout.Infinite;
                if (lan && _lanChanged)
                {
                    double left = LanEventGapSec - Since(lastLan, DateTime.UtcNow);
                    wait = Math.Min(wait, left > 0 ? (int)(left * 1000) + 1 : 1);
                }
                _wake.WaitOne(wait);
            }
        }

        // An address came or went (a thread-pool thread): the LAN IP is read again (see LanEventGapSec).
        private void OnAddressChanged(object sender, EventArgs e)
        {
            try { _lanChanged = true; _wake.Set(); } catch { }
        }

        private void HookAddressChanges(bool on)
        {
            lock (_hookLock)
            {
                if (on == _hooked || (on && _stop)) return;
                try
                {
                    if (on) NetworkChange.NetworkAddressChanged += OnAddressChanged;
                    else NetworkChange.NetworkAddressChanged -= OnAddressChanged;
                    _hooked = on;
                }
                catch (Exception ex) { Log.Write("LAN IP: address changes", ex); }
            }
        }

        // ---------- drives ----------

        // need All: every drive, a network drive asked at most every NetDriveEverySec (its last answer
        // stands in between). need Fixed: only the fixed drives are read; the others keep their last
        // reading, for when something shows them again (it reads them all at once then).
        internal void RefreshDrives(DriveNeed need, DateTime now)
        {
            DriveSlot[] slots = ListDrives();
            Dictionary<string, DriveLine> before = null;
            List<DriveLine> list = new List<DriveLine>();
            HashSet<string> net = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DriveSlot d in slots)
            {
                try
                {
                    if (d.Type != DriveType.Fixed && d.Type != DriveType.Removable && d.Type != DriveType.Network) continue;
                    string label = d.Name.TrimEnd('\\');
                    if (need != DriveNeed.All && d.Type != DriveType.Fixed)
                    {
                        if (before == null)
                        {
                            before = new Dictionary<string, DriveLine>(StringComparer.OrdinalIgnoreCase);
                            foreach (DriveLine old in Drives()) before[old.Label] = old;
                        }
                        DriveLine kept;
                        if (before.TryGetValue(label, out kept)) list.Add(kept);
                        continue;
                    }
                    if (d.Type == DriveType.Network)
                    {
                        net.Add(label);
                        NetRead r;
                        if (!_netDrives.TryGetValue(label, out r) || Since(r.At, now) >= NetDriveEverySec)
                        {
                            // Noted before it is asked: a share that throws is not asked again on every pass.
                            r = new NetRead();
                            r.At = now;
                            _netDrives[label] = r;
                            DriveLine? got = ReadDrive(d);
                            r.Ready = got.HasValue;
                            if (got.HasValue) r.Line = got.Value;
                        }
                        if (r.Ready) list.Add(r.Line);
                        continue;
                    }
                    DriveLine? line = ReadDrive(d);
                    if (line.HasValue) list.Add(line.Value);
                }
                catch { }
            }
            // A drive no longer mapped is forgotten: mapped again (perhaps to another share), it is asked afresh.
            if (need == DriveNeed.All)
            {
                List<string> gone = new List<string>();
                foreach (string k in _netDrives.Keys) if (!net.Contains(k)) gone.Add(k);
                foreach (string k in gone) _netDrives.Remove(k);
            }
            DriveLine[] arr = list.ToArray();
            lock (_lock) { _drives = arr; }
        }

        private DriveSlot[] ListDrives()
        {
            Func<DriveSlot[]> f = DriveListForTest;
            if (f != null) return f();
            List<DriveSlot> slots = new List<DriveSlot>();
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                try
                {
                    DriveSlot s;
                    s.Name = di.Name;
                    s.Type = di.DriveType;
                    s.Info = di;
                    slots.Add(s);
                }
                catch { }
            }
            return slots.ToArray();
        }

        // One drive's figures; null when it is not ready (no disc, a share that is not there).
        private DriveLine? ReadDrive(DriveSlot d)
        {
            Func<string, DriveLine?> f = DriveReadForTest;
            if (f != null) return f(d.Name);
            DriveInfo di = d.Info;
            if (di == null || !di.IsReady) return null;
            double total = di.TotalSize / GiB;
            if (total <= 0) return null;
            double free = di.TotalFreeSpace / GiB;
            double used = total - free;

            DriveLine dl;
            dl.Label = di.Name.TrimEnd('\\');
            dl.UsedGB = used;
            dl.TotalGB = total;
            dl.FreeGB = free;
            dl.Pct = total > 0 ? 100.0 * used / total : 0;
            dl.Fixed = d.Type == DriveType.Fixed;
            return dl;
        }

        // ---------- the LAN IP ----------

        private void RefreshInternalIp()
        {
            Func<string> f = LanReadForTest;
            string best = f != null ? f() : ReadInternalIp();
            lock (_lock) { _internalIp = !string.IsNullOrEmpty(best) ? best : "—"; }
        }

        private static string ReadInternalIp()
        {
            string best = "";
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    IPInterfaceProperties props = ni.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork)
                        { hasGateway = true; break; }

                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ua.Address)) continue;
                        string ip = ua.Address.ToString();
                        if (hasGateway) { best = ip; break; }   // prefer an adapter with a gateway
                        if (best.Length == 0) best = ip;
                    }
                    if (hasGateway && best.Length > 0) break;
                }
            }
            catch { }
            return best;
        }

        // ---------- the public IP ----------

        private void RefreshExternalIp(DateTime now)
        {
            if (!_extOn) { lock (_lock) { _externalIp = ""; } return; }
            // Nothing shows or watches it: no request. The last answer stays (see SetWanted).
            bool wanted;
            string cur; DateTime last;
            lock (_lock) { wanted = _wantWan; cur = _externalIp; last = _lastExtAttempt; }
            if (!wanted) return;

            bool have = HaveIp(cur);
            double since = Since(last, now);
            int wan = WanEverySec();
            int retry = wan < 30 ? wan : 30;
            // refresh every WanRefreshSec once known; retry sooner until we have one
            if (have && since < wan) return;
            if (!have && since < retry) return;

            lock (_lock) { _lastExtAttempt = now; }
            string ip = "—";
            try
            {
                // Capped read: an IP is at most 45 characters, so there is no reason to pull an unbounded
                // body into memory just to reject it afterwards.
                byte[] body = Fetch("https://api.ipify.org", 256);
                if (body != null)
                {
                    string parsed = ParseIp(Encoding.UTF8.GetString(body));
                    if (parsed != null) ip = parsed;
                }
            }
            catch { }
            lock (_lock) { _externalIp = ip; }
        }

        // The reply as an address in its usual written form, or null. What comes back is shown, goes into the
        // "public IP changed" notification and into the country lookup's URL: anything that is not plainly one
        // address - a portal's page, two lines, a shortened or padded form - is a failed lookup.
        internal static string ParseIp(string reply)
        {
            if (reply == null) return null;
            string t = reply.Trim();
            if (t.Length == 0 || t.Length > 45) return null;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '.' || c == ':'))
                    return null;   // no spaces, no letters beyond hex, no '%' zone, no brackets
            }
            IPAddress a;
            if (!IPAddress.TryParse(t, out a)) return null;
            string s = a.ToString();
            // IPv4 only as four plain numbers: "1.2.3" or "010.0.0.1" parse too, as something else.
            if (a.AddressFamily == AddressFamily.InterNetwork) return s == t ? s : null;
            if (a.AddressFamily == AddressFamily.InterNetworkV6) return s;
            return null;
        }

        // ---------- the country and its flag ----------

        // Resolve the WAN IP's country (and optionally download its flag). Runs only when enabled and on
        // screen, and only when the IP has changed since the last lookup — the country rarely changes.
        private void RefreshWanGeo(DateTime now)
        {
            if (!_geoOn)
            {
                lock (_lock) { _wanCountry = ""; _wanCc = ""; _lastGeoIp = ""; }
                return;
            }

            string ip, lastGeo, cc;
            bool shown, force;
            lock (_lock) { ip = _externalIp; lastGeo = _lastGeoIp; cc = _wanCc; shown = _wanShown; force = _geoForce; }
            // Not on screen: nothing looked up. What was found stays, and is brought up to date once it shows.
            if (!shown || !HaveIp(ip)) return;

            // Resolve the country only when the IP changed (it rarely changes).
            if (ip != lastGeo || force)
            {
                lock (_lock) { _geoForce = false; }
                string country = "";
                cc = "";
                try
                {
                    // Only ever an address in its plain form (see ParseIp) goes into the URL.
                    byte[] body = ParseIp(ip) == ip ? Fetch("https://ipwho.is/" + ip, 8 * 1024) : null;
                    if (body != null)
                    {
                        string json = Encoding.UTF8.GetString(body);
                        country = Extract(json, "\"country\"\\s*:\\s*\"([^\"]*)\"");
                        if (country.Length > 64) country = country.Substring(0, 64);
                        cc = Extract(json, "\"country_code\"\\s*:\\s*\"([^\"]*)\"").ToLowerInvariant();
                        // This value ends up in a file name, and two characters are enough to do
                        // damage: "c:" or "\x" make Path.Combine return a rooted path, so the write
                        // would land outside the flags folder entirely. Only a-z is a country code.
                        if (!IsCountryCode(cc)) cc = "";
                    }
                }
                catch { }
                lock (_lock) { _wanCountry = country; _wanCc = cc; _lastGeoIp = ip; }
                _flagFailCc = "";   // a new IP (or Refresh WAN now): a flag that failed is tried again
                _flagFails = 0;
                _flagSavedCc = null;
            }

            // Ensure the flag image exists whenever it's enabled — independent of the geo gate above, so
            // it also downloads when the flag is switched on after the country was already resolved (or a
            // previous download failed).
            if (_flagOn && IsCountryCode(cc)) EnsureFlag(cc, now);
        }

        private static string Extract(string s, string pattern)
        {
            try { Match m = Regex.Match(s, pattern); return m.Success ? m.Groups[1].Value : ""; }
            catch { return ""; }
        }

        // Exactly two ASCII letters. Anything else came from a service that is lying to us, and it
        // is about to be pasted into a path and a URL.
        private static bool IsCountryCode(string cc)
        {
            if (cc == null || cc.Length != 2) return false;
            for (int i = 0; i < 2; i++)
                if (cc[i] < 'a' || cc[i] > 'z') return false;
            return true;
        }

        private static string DefaultFlagDir()
        {
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(app) ? null : Path.Combine(app, "LoadView", "flags");
        }

        // Local path where a country flag PNG is cached (downloaded on demand). cc is ISO-2, lowercase.
        public string FlagPath(string cc)
        {
            string dir = FlagDir;
            if (!IsCountryCode(cc) || string.IsNullOrEmpty(dir)) return null;
            return Path.Combine(dir, cc + ".png");
        }

        // The overlay could not use the flag file it found for cc (from any thread). gen: FlagGeneration
        // when it looked - a file saved since then is a new one, and stays.
        public void FlagUnusable(string cc, int gen)
        {
            lock (_lock) { _flagBadCc = cc; _flagBadGen = gen; }
            Kick();
        }

        // Download the small country flag PNG once and cache it locally. A 40px-wide flag is a few
        // hundred bytes, so the download is capped: an endless reply must not be able to fill the disk.
        // A flag is at most MaxFlagSide pixels either way: GDI+ makes a bitmap as big as the PNG's header
        // says, and a few KB can say 30000 x 30000.
        internal const int MaxFlagBytes = 64 * 1024;
        internal const int MaxFlagSide = 256;

        private void EnsureFlag(string cc, DateTime now)
        {
            if (_flagRetry) { _flagRetry = false; _flagFailCc = ""; _flagFails = 0; _flagSavedCc = null; }
            TakeUnusableFlag(now);
            string path = FlagPath(cc);
            if (path == null) return;
            if (File.Exists(path))
            {
                if (cc == _flagOkCc) return;
                // Saved at an earlier start - perhaps by a version that wrote straight into place, where a
                // dropped download stayed behind cut short: looked at once, and one that is not a whole flag
                // goes and is fetched again.
                if (FlagFileOk(path)) { _flagOkCc = cc; return; }
                Log.Write("flag " + cc + ": the saved file was not a whole flag, fetched again");
                TryDelete(path);
            }
            // Saved only a moment ago, and gone or broken again: one more failure (once per save).
            if (cc == _flagSavedCc && Since(_flagSavedUtc, now) < FlagLostSec)
            {
                _flagSavedCc = null;
                FlagFailed(cc, now);
            }
            if (cc == _flagFailCc && Since(_flagFailUtc, now) < FlagWaitSec(_flagFails)) return;

            byte[] png = null;
            try { png = Fetch("https://flagcdn.com/w40/" + cc + ".png", MaxFlagBytes); }
            catch (Exception ex) { Log.Write("flag download failed (" + cc + ")", ex); }
            if (!FlagBytesOk(png))
            {
                if (png != null) Log.Write("flag " + cc + ": the download was not a whole flag");
                FlagFailed(cc, now);
                return;
            }
            // Written beside it and moved into place only once whole: a write cut short (a crash, a full
            // disk) never leaves a broken flag under the real name.
            string part = path + ".part";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(part, png);
                if (File.Exists(path)) File.Delete(path);
                File.Move(part, path);
                // The failures are kept: one that saves whole but will not draw is handed back by the overlay
                // and counts as one more, so its wait grows too. (They only hold back a download while there
                // is no file; a new IP, Refresh WAN now or Show flag switched on starts them afresh.)
                _flagOkCc = cc;
                _flagSavedCc = cc;
                _flagSavedUtc = now;
                _flagGen++;
            }
            catch (Exception ex)
            {
                Log.Write("flag " + cc + ": not saved", ex);
                TryDelete(part);
                FlagFailed(cc, now);
            }
        }

        // The file the overlay could not use goes. One cut short (damaged on the disk: no download is saved
        // that way) is fetched again at once - unless it was saved only minutes ago (see FlagLostSec); a whole
        // PNG that still would not draw would come back the same, so that one waits as a failed download does
        // (counted here, so not once more as lost).
        private void TakeUnusableFlag(DateTime now)
        {
            string bad; int gen;
            lock (_lock) { bad = _flagBadCc; gen = _flagBadGen; _flagBadCc = null; }
            if (bad == null || gen != _flagGen) return;
            string path = FlagPath(bad);
            if (path == null) return;
            bool whole = FlagFileOk(path);
            TryDelete(path);
            if (_flagOkCc == bad) _flagOkCc = null;
            if (whole)
            {
                FlagFailed(bad, now);
                if (_flagSavedCc == bad) _flagSavedCc = null;
            }
            else if (bad == _flagFailCc) _flagFailUtc = DateTime.MinValue;   // its failures stay counted
        }

        // One more failure for cc's flag: the wait before the next try grows with each in a row.
        private void FlagFailed(string cc, DateTime now)
        {
            if (cc != _flagFailCc) _flagFails = 0;
            _flagFailCc = cc;
            _flagFailUtc = now;
            _flagFails++;
        }

        // 2 min after a first failure - most are a moment's trouble - then 10 min, then an hour.
        internal static double FlagWaitSec(int fails)
        {
            return fails <= 1 ? 120 : fails == 2 ? 600 : 3600;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Log.Write("flag: could not delete " + Path.GetFileName(path), ex); }
        }

        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        // A whole PNG of a flag's size, from its own structure: the signature; the header chunk first, with
        // the width and height (checked before anything decodes it); then chunk after chunk up to the end
        // chunk, which ends the file. A download cut short has no end chunk.
        internal static bool FlagBytesOk(byte[] b)
        {
            if (b == null || b.Length < 8 + 25 + 12 || b.Length > MaxFlagBytes) return false;
            for (int i = 0; i < 8; i++) if (b[i] != PngSignature[i]) return false;
            if (BigEndian(b, 8) != 13 || !ChunkIs(b, 12, "IHDR")) return false;
            uint w = BigEndian(b, 16), h = BigEndian(b, 20);
            if (w < 1 || w > MaxFlagSide || h < 1 || h > MaxFlagSide) return false;
            long at = 8;
            while (at + 12 <= b.Length)
            {
                long next = at + 12 + BigEndian(b, (int)at);
                if (next > b.Length) return false;
                if (ChunkIs(b, (int)at + 4, "IEND")) return next == b.Length && BigEndian(b, (int)at) == 0;
                at = next;
            }
            return false;
        }

        // A flag file read whole into memory; null when it is bigger than any flag. Open only for that read, and
        // shared all ways: a look at it (the overlay's, on the UI thread, or this worker's) never makes the
        // worker's delete or move-into-place fail - which would count as a failed flag.
        internal static byte[] ReadFlagFile(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > MaxFlagBytes) return null;
                byte[] b = new byte[(int)fs.Length];
                int total = 0, n;
                while (total < b.Length && (n = fs.Read(b, total, b.Length - total)) > 0) total += n;
                return total == b.Length ? b : null;
            }
        }

        private static bool FlagFileOk(string path)
        {
            try { return File.Exists(path) && FlagBytesOk(ReadFlagFile(path)); }
            catch { return false; }
        }

        private static uint BigEndian(byte[] b, int at)
        {
            return ((uint)b[at] << 24) | ((uint)b[at + 1] << 16) | ((uint)b[at + 2] << 8) | b[at + 3];
        }

        private static bool ChunkIs(byte[] b, int at, string type)
        {
            for (int i = 0; i < 4; i++) if (b[at + i] != (byte)type[i]) return false;
            return true;
        }

        // ---------- requests ----------

        // Every request answers within seconds or not at all. Timeout covers connecting and the reply's
        // headers; ReadWriteTimeout each read of its body, which would otherwise wait 300 s - holding up this
        // thread, and with it the drives and the LAN IP. The whole body gets BodyMs: one that trickles in
        // ends too.
        internal const int ConnectMs = 5000, ReadMs = 5000, BodyMs = 10000;

        internal static HttpWebRequest NewRequest(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = ConnectMs;
            req.ReadWriteTimeout = ReadMs;
            req.UserAgent = "LoadView";
            req.KeepAlive = false;   // fresh connection so a VPN / network change re-routes the request
            req.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            return req;
        }

        private byte[] Fetch(string url, int cap)
        {
            Func<string, int, byte[]> f = FetchForTest;
            return f != null ? f(url, cap) : Download(url, cap);
        }

        // The body of a reply, at most cap bytes. Third-party endpoints are not trusted to be finite: a
        // longer one (an endless reply must not fill memory or the disk) or a slower one is null, and the
        // connection is dropped rather than drained. A failed request throws.
        private static byte[] Download(string url, int cap)
        {
            HttpWebRequest req = NewRequest(url);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.ContentLength > cap) { req.Abort(); return null; }
                using (Stream rs = resp.GetResponseStream())
                {
                    byte[] body = ReadBody(rs, cap, BodyMs);
                    if (body == null) req.Abort();
                    return body;
                }
            }
        }

        // At most cap bytes of a stream, within budgetMs (each read is bounded by the request's
        // ReadWriteTimeout); null when there is more, or it takes longer.
        internal static byte[] ReadBody(Stream rs, int cap, int budgetMs)
        {
            byte[] buf = new byte[cap + 1];
            int total = 0, n;
            Stopwatch sw = Stopwatch.StartNew();
            while (total < buf.Length && (n = rs.Read(buf, total, buf.Length - total)) > 0)
            {
                total += n;
                if (sw.ElapsedMilliseconds > budgetMs) return null;
            }
            if (total > cap) return null;
            byte[] body = new byte[total];
            Buffer.BlockCopy(buf, 0, body, 0, total);
            return body;
        }

        public void Dispose()
        {
            _stop = true;
            HookAddressChanges(false);   // the static event would keep this alive, and keep calling it
            Kick();
            try { if (_thread != null) _thread.Join(1500); } catch { }
        }
    }
}
