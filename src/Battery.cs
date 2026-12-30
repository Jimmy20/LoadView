using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace LoadView
{
    internal enum BatteryKind { System, Mouse, Keyboard, Headset, Gamepad, Phone, Other }

    // Plugged: on mains power but not charging below full - a laptop holding at its charge limit.
    internal enum ChargeState { Unknown, Discharging, Charging, Full, Plugged }

    // One battery: the computer's own, or a wireless device's. Id is stable across restarts and is
    // what the user's selection is stored against (see Settings.BatteryTiles), never an index.
    internal struct BatteryReading
    {
        public string Id;
        public string Name;
        public BatteryKind Kind;
        public int Percent;          // 0..100
        public bool Approx;          // a coarse level the device reports, not a measured percentage
        public ChargeState State;
        public string Source;        // English, for the Settings list: "Bluetooth", "Logitech", ...
        // Earbuds read directly (see EarbudBattery): each bud and the case, null where unknown. Percent
        // is then the weaker bud, which is the one that runs out first.
        public int? Left, Right, Case;
        public ChargeState LeftState, RightState, CaseState;
        // How old the case's level is, in minutes; 0 while it is fresh. AirPods tell the case's level
        // only while a bud is in it, so with both in the ears the last one heard is shown with its age.
        public int CaseAgeMin;
        public bool HasParts { get { return Left.HasValue || Right.HasValue || Case.HasValue; } }

        // A name as part of an Id: the selection is stored as a comma-separated list.
        internal static string IdPart(string s) { return (s ?? "").Replace(',', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        public bool IsLow(int lowPct)
        {
            return lowPct > 0 && Percent <= lowPct
                && State != ChargeState.Charging && State != ChargeState.Full && State != ChargeState.Plugged;
        }
    }

    // What Windows says about the computer's battery beyond the percentage.
    internal struct SystemPower
    {
        public bool Present;
        public bool Online;          // on mains power
        public int RateMw;           // + charging, - discharging, 0 unknown or idle
        public int SecondsLeft;      // on battery, Windows' own estimate; -1 unknown
        public int SecondsToFull;    // charging, from the charge rate; -1 unknown
        public double HealthPct;     // full-charge capacity against design capacity; -1 unknown
    }

    // Reads every battery LoadView can see, on its own thread, and only while something shows them -
    // or, for the POWER section or a notification rule about the laptop's battery, that one battery
    // alone (SetSystemWanted): then no device is asked anything.
    //
    // All of it uses what Windows provides to any program - nothing needs administrator rights, the
    // helper or a driver:
    //   * the computer's battery: the battery class driver (IOCTL_BATTERY_*), as the tray icon does;
    //   * Bluetooth headphones and the like: the level Windows itself keeps for the device and shows
    //     in Settings -> Bluetooth (the hands-free profile reports it);
    //   * Bluetooth LE mice, keyboards and controllers: the standard GATT Battery Service;
    //   * Xbox controllers: XInput;
    //   * USB and Bluetooth HID devices that report a standard battery-strength value;
    //   * Logitech receivers and devices: HID++, Logitech's own protocol (opt-out in Settings);
    //   * other makers' receivers, controllers and earbuds: their own protocols (VendorBattery,
    //     EarbudBattery), and an Android phone through Phone Link's card (PhoneBattery); all
    //     experimental, opt-out in Settings;
    //   * AirPods and Beats: the broadcast they send for iPhones (AppleBattery); experimental, opt-in
    //     in Settings.
    //
    // The computer's battery is read every few seconds (the call is cheap and the charge rate moves);
    // devices twice a minute, and Logitech's every two minutes, because asking those means a radio
    // message to a device that is saving its own battery.
    internal sealed class BatteryProvider : IDisposable
    {
        private const int SystemEveryMs = 3000;
        private const int DevicesEveryMs = 30000;
        private const int LogitechEveryMs = 120000;
        // A device that sleeps between polls (Logitech mice do) keeps its last reading this long.
        private const double HoldSec = 330;

        private readonly object _lock = new object();
        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private volatile bool _stop;
        private volatile bool _wanted;
        private volatile bool _logitech = true;
        private volatile bool _vendors = true;
        // AirPods (AppleBattery): the setting, and whether their tile can be seen at all - the overlay
        // showing BATTERIES or the meter showing batteries - and the Batteries page's choice of tiles.
        private volatile bool _apple;
        private volatile bool _airpodsSeen;
        private volatile string[] _chosen = new string[0];
        private volatile bool _devicesDue = true;
        // The computer's own battery wanted with no battery shown - by the POWER section, which takes a
        // laptop's drain on battery as the whole PC's draw, or by a notification rule about the laptop's
        // charge: only that one is read, Readings() holds it alone and Power() its drain.
        private volatile bool _systemOnly;

        private BatteryReading[] _readings = new BatteryReading[0];
        private SystemPower _power;
        private readonly Dictionary<string, KeyValuePair<BatteryReading, DateTime>> _held =
            new Dictionary<string, KeyValuePair<BatteryReading, DateTime>>();
        private readonly LogitechBattery _logi = new LogitechBattery();
        private readonly EarbudBattery _earbuds = new EarbudBattery();
        private readonly VendorBattery _vendor = new VendorBattery();
        private readonly PhoneBattery _phone = new PhoneBattery();
        private readonly AppleBattery _airpods = new AppleBattery();
        // The Bluetooth devices the last pass found (this thread only): an AirPods reading heard between
        // two passes goes on its tile from these, without asking any device anything again.
        private List<BluetoothBattery.BtDevice> _bt;

        public BatteryProvider()
        {
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "LoadView.Batteries";
            _thread.Start();
        }

        // Nothing is read while nothing shows a battery; turning it on reads at once.
        public void SetWanted(bool wanted, bool logitech) { SetWanted(wanted, logitech, _vendors); }

        // vendors: the other makers' own protocols (experimental): earbuds over Bluetooth and the
        // receivers VendorBattery knows.
        public void SetWanted(bool wanted, bool logitech, bool vendors) { SetWanted(wanted, logitech, vendors, _apple); }

        // apple: AirPods and Beats, from the broadcast they send for iPhones. Switched either way it
        // reads the devices again at once, so that switched off their levels go now, not in 30 s.
        public void SetWanted(bool wanted, bool logitech, bool vendors, bool apple)
        {
            bool wake = (wanted && !_wanted) || (logitech && !_logitech) || (vendors && !_vendors) || apple != _apple;
            _wanted = wanted;
            _logitech = logitech;
            _vendors = vendors;
            _apple = apple;
            if (wake) { _devicesDue = true; _wake.Set(); }
        }

        // Whether AirPods' tile can be seen at all (from the overlay's every tick): listened for only
        // then. Hidden, listening stops at the next pass; shown again (with the setting on), the devices
        // are read at once to find the AirPods again.
        public void SetAirPodsSeen(bool seen)
        {
            if (seen == _airpodsSeen) return;
            _airpodsSeen = seen;
            if (seen && _apple) _devicesDue = true;
            _wake.Set();
        }

        // The Batteries page's tiles (empty: every one): AirPods unticked there are not listened for.
        public void SetChosen(IList<string> ids)
        {
            string[] now = new string[ids == null ? 0 : ids.Count];
            if (ids != null) ids.CopyTo(now, 0);
            if (string.Join(",", _chosen) == string.Join(",", now)) return;
            _chosen = now;
            if (_apple) { _devicesDue = true; _wake.Set(); }
        }

        // One switch for whoever needs the system battery alone (the overlay ORs them together), so one
        // letting go never takes it away from the other.
        public void SetSystemWanted(bool wanted)
        {
            bool wake = wanted && !_systemOnly && !_wanted;
            _systemOnly = wanted;
            if (wake) _wake.Set();
        }

        public BatteryReading[] Readings() { lock (_lock) { return (BatteryReading[])_readings.Clone(); } }
        public SystemPower Power() { lock (_lock) { return _power; } }

        private void Loop()
        {
            DateTime nextDevices = DateTime.MinValue, nextLogi = DateTime.MinValue;
            bool logiWas = true;
            while (!_stop)
            {
                if (!_wanted)
                {
                    BatteryReading[] only = new BatteryReading[0];
                    SystemPower power = new SystemPower();
                    if (_systemOnly)
                    {
                        try
                        {
                            BatteryReading sys;
                            if (SystemBattery.Read(out sys, out power)) only = new BatteryReading[] { sys };
                        }
                        catch (Exception ex) { Log.Write("batteries system", ex); }
                    }
                    lock (_lock) { _readings = only; _power = power; _held.Clear(); }
                    _vendor.Update(null, false);    // nothing is asked while nothing shows
                    _airpods.Update(null, false);   // nor listened for
                    _bt = null;
                    nextDevices = nextLogi = DateTime.MinValue;
                    _wake.WaitOne(_systemOnly ? SystemEveryMs : 5000);
                    continue;
                }

                try { Pass(ref nextDevices, ref nextLogi, ref logiWas); }
                catch (Exception ex) { Log.Write("batteries", ex); }

                _wake.WaitOne(SystemEveryMs);
            }
        }

        private void Pass(ref DateTime nextDevices, ref DateTime nextLogi, ref bool logiWas)
        {
            DateTime now = DateTime.UtcNow;
            List<BatteryReading> fresh = new List<BatteryReading>();

            // AirPods: open or close a listening window (see below for a new reading) - only with the
            // setting on and their tile in sight. Otherwise not one more window: stop now.
            bool listen = _apple && _airpodsSeen, airpodsChanged = false;
            if (listen) Try(delegate { airpodsChanged = _airpods.Tick(); }, "airpods");
            else _airpods.Update(null, false);

            SystemPower power;
            BatteryReading sys;
            bool hasSys = SystemBattery.Read(out sys, out power);
            if (hasSys) fresh.Add(sys);

            bool logi = _logitech;
            if (logi != logiWas)
            {
                // Switched off: forget what it found, so the devices go at once rather than after
                // the hold time.
                if (!logi) lock (_lock) RemoveHeld("logi:");
                logiWas = logi;
            }

            if (_devicesDue || now >= nextDevices)
            {
                _devicesDue = false;
                nextDevices = now.AddMilliseconds(DevicesEveryMs);
                List<BatteryReading> dev = new List<BatteryReading>();
                List<HidInfo> hid = null;
                bool vendors = _vendors;
                string[] chosen = _chosen;
                Try(delegate
                {
                    if (!DevEnum.Usable) return;
                    List<BluetoothBattery.BtDevice> bt = BluetoothBattery.Devices();
                    _bt = bt;
                    _earbuds.Update(bt, vendors);
                    _airpods.Update(bt, listen, chosen);
                    dev.AddRange(BluetoothBattery.ToReadings(bt, vendors ? _earbuds : null, listen ? _airpods : null));
                }, "bluetooth");
                Try(delegate { hid = HidInfo.Enumerate(); }, "hid list");
                if (hid != null) Try(delegate { dev.AddRange(HidBattery.Read(hid)); }, "hid");
                // The other makers' receivers are asked on VendorBattery's own thread; here only its
                // latest readings are collected.
                Try(delegate
                {
                    _vendor.Update(hid, vendors);
                    if (vendors) dev.AddRange(_vendor.Readings());
                }, "vendors");
                if (vendors) Try(delegate { dev.AddRange(_phone.Read()); }, "phone link");
                Try(delegate { dev.AddRange(XInputBattery.Read()); }, "xinput");
                if (logi && hid != null && now >= nextLogi)
                {
                    nextLogi = now.AddMilliseconds(LogitechEveryMs);
                    Try(delegate { dev.AddRange(_logi.Read(hid)); }, "logitech");
                }
                lock (_lock)
                {
                    // Bluetooth and XInput say outright when a device is gone, so their readings are
                    // replaced wholesale; HID and Logitech devices that did not answer keep their
                    // last reading for a while (a mouse asleep is still a mouse).
                    RemoveHeld("bt:");
                    RemoveHeld("xinput:");
                    RemoveHeld("hid:");
                    RemoveHeld("dev:");     // VendorBattery holds its own
                    RemoveHeld("phone:");   // and Phone Link's card says when the phone is gone
                    foreach (BatteryReading r in dev)
                        _held[r.Id] = new KeyValuePair<BatteryReading, DateTime>(r, now);
                    List<string> old = new List<string>();
                    foreach (KeyValuePair<string, KeyValuePair<BatteryReading, DateTime>> e in _held)
                        if ((now - e.Value.Value).TotalSeconds > HoldSec) old.Add(e.Key);
                    foreach (string k in old) _held.Remove(k);
                }
            }
            else if (airpodsChanged && _bt != null)
            {
                // A new AirPods reading between two passes: the Bluetooth tiles again, from the devices
                // the last pass found. Nothing is asked of any device for it, and the other devices keep
                // their twice a minute.
                List<BatteryReading> bt = null;
                bool vendors = _vendors;
                Try(delegate { bt = BluetoothBattery.ToReadings(_bt, vendors ? _earbuds : null, _airpods); }, "airpods");
                if (bt != null)
                    lock (_lock)
                    {
                        RemoveHeld("bt:");
                        foreach (BatteryReading r in bt) _held[r.Id] = new KeyValuePair<BatteryReading, DateTime>(r, now);
                    }
            }

            lock (_lock)
            {
                List<BatteryReading> held = new List<BatteryReading>();
                foreach (KeyValuePair<string, KeyValuePair<BatteryReading, DateTime>> e in _held) held.Add(e.Value.Key);
                fresh.AddRange(Merge(held));
                _readings = fresh.ToArray();
                _power = power;
            }
        }

        private void RemoveHeld(string prefix)
        {
            List<string> gone = new List<string>();
            foreach (string k in _held.Keys) if (k.StartsWith(prefix, StringComparison.Ordinal)) gone.Add(k);
            foreach (string k in gone) _held.Remove(k);
        }

        private static void Try(ThreadStart a, string what)
        {
            try { a(); }
            catch (Exception ex) { Log.Write("batteries " + what, ex); }
        }

        // One device can be visible several ways: a Logitech mouse over Bluetooth answers HID++ and
        // also has a GATT battery service; a Bluetooth keyboard may report battery strength over HID
        // as well. Same name from two different sources = same device, and the source that says the
        // most wins (HID++ knows whether it is charging, GATT does not). Two devices of one name seen
        // the same way (two identical headsets) both stay. Sorted by kind, then name, so tiles do not
        // shuffle.
        internal static List<BatteryReading> Merge(List<BatteryReading> all)
        {
            List<BatteryReading> list = new List<BatteryReading>();
            foreach (BatteryReading r in all)
            {
                int same = -1;
                for (int i = 0; i < list.Count; i++)
                    if (string.Equals((list[i].Name ?? "").Trim(), (r.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                        && SourceOf(list[i].Id) != SourceOf(r.Id)) { same = i; break; }
                if (same < 0) list.Add(r);
                else if (Rank(r) > Rank(list[same])) list[same] = r;
            }
            list.Sort(delegate(BatteryReading a, BatteryReading b)
            {
                int c = ((int)a.Kind).CompareTo((int)b.Kind);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);   // List.Sort is not stable
            });
            return list;
        }

        private static string SourceOf(string id)
        {
            int c = id == null ? -1 : id.IndexOf(':');
            return c < 0 ? (id ?? "") : id.Substring(0, c);
        }

        private static int Rank(BatteryReading r)
        {
            int score = r.Approx ? 0 : 10;
            if (r.State != ChargeState.Unknown) score += 5;
            if (r.Id.StartsWith("logi:", StringComparison.Ordinal)) score += 3;
            else if (r.Id.StartsWith("bt:", StringComparison.Ordinal) || r.Id.StartsWith("dev:", StringComparison.Ordinal)) score += 2;
            else if (r.Id.StartsWith("hid:", StringComparison.Ordinal)) score += 1;
            return score;
        }

        // "Charging 18.4 W · full in 0:42 · health 80 %": the line under the tiles. English pieces,
        // translated one by one.
        internal static string Describe(SystemPower p, int percent)
        {
            if (!p.Present) return "";
            List<string> parts = new List<string>();
            double w = Math.Abs(p.RateMw) / 1000.0;
            string watts = w >= 0.05 ? w.ToString(w < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " W" : null;
            if (p.RateMw > 0)
            {
                parts.Add(watts != null ? Lang.F("Charging {0}", watts) : Lang.T("Charging"));
                if (p.SecondsToFull > 0) parts.Add(Lang.F("full in {0}", Duration(p.SecondsToFull)));
            }
            else if (!p.Online)
            {
                parts.Add(watts != null ? Lang.F("On battery {0}", watts) : Lang.T("On battery"));
                if (p.SecondsLeft > 0) parts.Add(Lang.F("{0} left", Duration(p.SecondsLeft)));
            }
            else parts.Add(percent >= 100 ? Lang.T("Plugged in, full") : Lang.T("Plugged in, not charging"));
            if (p.HealthPct > 0)
                parts.Add(Lang.F("health {0}", p.HealthPct.ToString("0", CultureInfo.CurrentCulture) + " %"));
            return string.Join(" · ", parts.ToArray());
        }

        // "L 80 % · R 75 % charging · case 40 %": a line under the tiles for earbuds read directly; with
        // the tile's "~" where the levels are rough (AirPods' steps of 10 %).
        internal static string PartsText(BatteryReading r)
        {
            string approx = r.Approx ? "~" : "";
            List<string> parts = new List<string>();
            if (r.Left.HasValue) parts.Add(Part(Lang.F("L {0}", approx + r.Left.Value + " %"), r.LeftState));
            if (r.Right.HasValue) parts.Add(Part(Lang.F("R {0}", approx + r.Right.Value + " %"), r.RightState));
            if (r.Case.HasValue)
            {
                string c = Part(Lang.F("case {0}", approx + r.Case.Value + " %"), r.CaseState);
                if (r.CaseAgeMin > 0) c += " (" + Lang.F("{0} min ago", r.CaseAgeMin) + ")";
                parts.Add(c);
            }
            return string.Join(" · ", parts.ToArray());
        }

        private static string Part(string text, ChargeState s)
        {
            if (s == ChargeState.Charging) return text + " " + Lang.T("charging");
            if (s == ChargeState.Full) return text + " " + Lang.T("charged");
            return text;
        }

        internal static string Duration(int seconds)
        {
            int m = (seconds + 30) / 60;
            return (m / 60).ToString(CultureInfo.InvariantCulture) + ":" + (m % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        // For "Report a device".
        internal EarbudBattery Earbuds { get { return _earbuds; } }
        internal VendorBattery Vendors { get { return _vendor; } }
        internal AppleBattery AirPods { get { return _airpods; } }

        public void Dispose()
        {
            _earbuds.Dispose();
            _vendor.Dispose();
            _airpods.Dispose();
            _stop = true;
            _wake.Set();
            try { _thread.Join(2000); } catch { }
        }
    }
}
