using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace LoadView
{
    // Runs as SYSTEM via the scheduled task ("LoadView.exe --temp-helper"), started on demand by
    // the overlay, and exits once the overlay's heartbeat stops changing for 8 s of awake time - or
    // the overlay takes it away. Sleep and hibernation do not count (see HeartbeatWatch): up to
    // 4.1.2 a resume after days asleep made the heartbeat look days old and the helper quit. It does
    // what the overlay asks for through the flags in in\ (see TempIpc), each on its own:
    //
    //  * the CPU temperature: reflection-loads the LibreHardwareMonitor library that the elevated
    //    setup staged (so the normal build needs no extra reference) and reads the true package
    //    temperature, which requires SYSTEM/admin since it goes through the PawnIO device - plus,
    //    when asked, the chipset and fans;
    //  * TOP NET: counts each program's network traffic from Windows' event tracing (NetTrace),
    //    which only an administrator may start.
    //
    // Both are published to the unprivileged overlay through TempIpc, and both follow the flags
    // while running, so switching one on or off takes effect within a pass.
    //
    // This process is fully privileged, so it treats everything around it as untrusted: it verifies
    // that the folders it loads code from are admin-only, never downloads anything itself, never
    // writes into the folder the unprivileged side can write, and looks at what is there only by
    // metadata, through handles that do not follow links.
    internal static class DriverTempHelper
    {
        // After a trace that would not start, or one that ended by itself, wait this long before the
        // next try: a refusal is not going to change from one pass to the next, and each try is logged.
        private const double NetRetrySec = 60;

        // No process-wide mutex on purpose: a Global\ name is creatable by any interactive user, who
        // could either squat it (leaving this helper to exit instantly, killing the feature) or
        // create it with a DACL denying SYSTEM. Single-instancing is the task's
        // MultipleInstancesPolicy=IgnoreNew instead.
        public static void Run(string[] argv)
        {
            try { RunCore(argv); }
            catch (Exception ex)
            { TempIpc.HelperLog("helper fatal: " + ex.GetType().Name + " " + ex.Message); }
        }

        private static void RunCore(string[] argv)
        {
            // System32 alone for native DLLs loaded by name, before any assembly is loaded (Program.Main
            // did the same; this keeps it so whatever ran in between).
            Elevation.HardenDllSearch();
            // Not a line - not even this one - into a log whose folders are not LoadView's own: a SYSTEM
            // append there could be redirected (a removal that could not delete the task leaves it
            // runnable while C:\ProgramData\LoadView may be made again by anybody). Nothing to do then.
            if (!TempIpc.LogFoldersSafe()) return;
            TempIpc.HelperLog("helper start (running as " + CurrentIdentity() + ")");

            // Fail closed rather than trust that setup got the ACLs right: if a non-admin can write
            // where this privileged process runs from, it must not run.
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!SecureDir.IsAdminOnly(exeDir))
            { TempIpc.HelperLog("helper: exe folder is not admin-only -> refusing to run"); return; }
            // ... nor while anything that could have been loaded with these rights sits next to it.
            string planted = Elevation.PlantedBesideSelf();
            if (planted != null)
            { TempIpc.HelperLog("helper: " + planted + " sits next to the exe -> refusing to run"); return; }

            SensorReader sensors = null;
            bool sensorsFailed = false;          // tried and could not: not again in this run
            NetTrace net = null;
            double netRetryAt = 0;               // awake time
            int netError = 0;                    // why the last start failed, until one succeeds
            Stopwatch netWindow = new Stopwatch();
            int netPasses = 0;
            HeartbeatWatch beat = new HeartbeatWatch(HeartbeatWatch.LimitSec, AwakeClock.Now());
            try
            {
                while (true)
                {
                    long stamp = TempIpc.HeartbeatStamp();
                    if (!beat.Alive(stamp, AwakeClock.Now()))
                    {
                        TempIpc.HelperLog(stamp < 0 ? "heartbeat removed -> exit"
                            : "no heartbeat for " + HeartbeatWatch.LimitSec.ToString("0", CultureInfo.InvariantCulture)
                              + " s of awake time -> exit");
                        break;
                    }

                    bool wantTemp = TempIpc.FlagSet(TempIpc.TempFlagPath());
                    bool wantNet = TempIpc.FlagSet(TempIpc.NetFlagPath());

                    // ---- CPU temperature (+ chipset and fans) ----
                    if (wantTemp && sensors == null && !sensorsFailed)
                    {
                        sensors = SensorReader.Open();
                        sensorsFailed = sensors == null;
                    }
                    else if (!wantTemp && sensors != null)
                    {
                        sensors.Dispose();
                        sensors = null;
                        TempIpc.HelperLog("temperature no longer requested -> sensors closed");
                    }
                    if (sensors != null) sensors.Pass();

                    // ---- TOP NET ----
                    if (wantNet && net == null && AwakeClock.Now() >= netRetryAt)
                    {
                        int err;
                        net = NetTrace.Start(out err);
                        if (net == null)
                        {
                            TempIpc.HelperLog("network trace could not start: error " + err);
                            netError = err;
                            netRetryAt = AwakeClock.Now() + NetRetrySec;
                        }
                        else
                        {
                            netError = 0;
                            TempIpc.HelperLog("network trace started (session \"" + NetTrace.SessionName + "\")");
                            netWindow.Reset();
                            netWindow.Start();
                            netPasses = 0;
                        }
                    }
                    else if (!wantNet && net != null)
                    {
                        StopNet(net);
                        net = null;
                    }
                    // Waiting to try again: keep saying why, on every pass, or the overlay would take
                    // the old answer for a helper that has gone quiet.
                    if (wantNet && net == null && netError != 0) TempIpc.WriteNetError(netError);

                    PublishNet(ref net, netWindow, ref netPasses, ref netRetryAt);

                    // 500 ms granularity, not 100: each check is one file-metadata look, and this
                    // is a SYSTEM process polling for the whole session. Four checks per 2 s cycle
                    // still notices a closed overlay well inside the 8 s staleness budget.
                    //
                    // The network is published every second rather than every two, half way through
                    // too: TOP NET is about right now, and two-second windows read every two seconds
                    // left it up to four seconds behind the NET graph next to it.
                    for (int i = 0; i < 4; i++)
                    {
                        Thread.Sleep(500);
                        if (!beat.Alive(TempIpc.HeartbeatStamp(), AwakeClock.Now())) break;   // the loop's top says why
                        if (i == 1) PublishNet(ref net, netWindow, ref netPasses, ref netRetryAt);
                    }
                }
            }
            finally
            {
                if (sensors != null) sensors.Dispose();
                if (net != null) StopNet(net);
                TempIpc.HelperLog("helper stopped");
            }
        }

        // What the trace counted since the last call, as rates; or, if the trace has ended by itself,
        // let it go and try a new one later.
        private static void PublishNet(ref NetTrace net, Stopwatch window, ref int passes, ref double retryAt)
        {
            if (net == null) return;
            if (!net.Running)
            {
                TempIpc.HelperLog("network trace ended by itself (ProcessTrace "
                    + net.ProcessTraceResult + ") -> trying again in " + NetRetrySec + " s");
                StopNet(net);
                net = null;
                retryAt = AwakeClock.Now() + NetRetrySec;
                return;
            }
            Dictionary<int, long[]> counted = net.Take();
            double secs = window.Elapsed.TotalSeconds;
            window.Reset();
            window.Start();
            TempIpc.WriteNet(counted, secs);
            // Once, a few passes in: proof the events arrive, and whether any are lost.
            if (++passes == 10)
                TempIpc.HelperLog("network trace: " + net.Events + " events so far, "
                    + counted.Count + " programs in the last "
                    + secs.ToString("0.0", CultureInfo.InvariantCulture) + " s, "
                    + net.LostSoFar() + " lost");
        }

        private static void StopNet(NetTrace net)
        {
            long events = net.Events;
            net.Dispose();
            TempIpc.HelperLog("network trace stopped: " + events + " events, " + net.EventsLost + " lost");
        }

        // The sensor library, open while the temperature is wanted.
        private sealed class SensorReader : IDisposable
        {
            private ResolveEventHandler _resolver;
            private object _computer;
            private Type _computerType;
            private PropertyInfo _hardwareProp;
            private bool _wide;
            private int _idle;
            private bool _logged;
            private int _errors;

            public static SensorReader Open()
            {
                string libDir = TempIpc.LibDir();
                // The same rule as for the exe: code is loaded only from a folder no user can write.
                if (!SecureDir.IsAdminOnly(libDir))
                { TempIpc.HelperLog("helper: lib folder is not admin-only -> not loading the sensor library"); return null; }

                // Provisioning belongs to the elevated setup. A SYSTEM process must not download a
                // zip and load the DLLs it extracts.
                if (!TempIpc.LibraryReady())
                { TempIpc.HelperLog("helper: sensor library missing -> run setup again"); return null; }

                SensorReader r = new SensorReader();
                r._resolver = delegate(object s, ResolveEventArgs e)
                {
                    try
                    {
                        string name = new AssemblyName(e.Name).Name + ".dll";
                        string path = Path.Combine(libDir, name);
                        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
                    }
                    catch { return null; }
                };
                AppDomain.CurrentDomain.AssemblyResolve += r._resolver;

                try
                {
                    Assembly lhm = Assembly.LoadFrom(TempIpc.LhmDllPath());
                    r._computerType = lhm.GetType("LibreHardwareMonitor.Hardware.Computer");
                    if (r._computerType == null)
                    { TempIpc.HelperLog("Computer type not found"); r.Dispose(); return null; }

                    r._computer = Activator.CreateInstance(r._computerType);
                    r._computerType.GetProperty("IsCpuEnabled").SetValue(r._computer, true, null);

                    // Chipset temperatures and fan speeds live on the SuperIO / embedded controller,
                    // and getting at them means letting the library probe those chips — which on some
                    // boards involves writing to their registers. That is a bigger step than reading
                    // the CPU's temperature register, so it has its own switch and is off unless asked
                    // for.
                    r._wide = WideSensorsRequested();
                    if (r._wide)
                    {
                        // Motherboard and its controller only. Storage is deliberately NOT enabled:
                        // the overlay reads disk temperatures itself with no driver and no elevation,
                        // and measuring showed the library reporting the same NVMe drive again with
                        // worse labels ("Composite Te" against "C:"), so this would only duplicate
                        // tiles while giving a privileged process more to touch.
                        SetIfPresent(r._computerType, r._computer, "IsMotherboardEnabled");
                        SetIfPresent(r._computerType, r._computer, "IsControllerEnabled");
                    }
                    r._computerType.GetMethod("Open", Type.EmptyTypes).Invoke(r._computer, null);
                    TempIpc.HelperLog("LHM opened" + (r._wide ? " (chipset + fan sensors enabled)" : ""));

                    r._hardwareProp = r._computerType.GetProperty("Hardware");
                    return r;
                }
                catch (Exception ex)
                {
                    TempIpc.HelperLog("sensor library: " + ex.GetType().Name + " " + ex.Message);
                    r.Dispose();
                    return null;
                }
            }

            public void Pass()
            {
                // Chipset + fan readings, published alongside the CPU temperature.
                if (_wide)
                {
                    try
                    {
                        SensorReading[] w = ReadWideSensors(_hardwareProp, _computer, !_logged);
                        LogDropped(w);
                        TempIpc.WriteSensors(w);
                    }
                    catch (Exception ex) { TempIpc.HelperLog("wide sensors: " + ex.Message); }
                }

                try
                {
                    double c; bool fromPackage;
                    // Collect the sensor inventory on the first pass only — it is fixed for the
                    // life of the process, and it is what proves which sensor the value came from.
                    System.Text.StringBuilder inv = _logged ? null : new System.Text.StringBuilder();
                    if (TryReadCpu(_hardwareProp, _computer, out c, out fromPackage, inv))
                    {
                        TempIpc.WriteCpuTemp(c);
                        if (!_logged)
                        {
                            TempIpc.HelperLog("CPU temperature sensors: " + inv);
                            TempIpc.HelperLog("first CPU temp " + c.ToString("0.0", CultureInfo.InvariantCulture)
                                + (fromPackage ? " (package sensor)" : " (fallback: hottest sensor)"));
                            _logged = true;
                        }
                        _idle = 0;
                    }
                    else if (++_idle == 3)
                    {
                        // Reaching this as SYSTEM means the sensor really isn't exposed — as a
                        // medium-integrity process it just meant the PawnIO device was denied.
                        TempIpc.HelperLog("no CPU temperature sensor found (identity "
                            + CurrentIdentity() + ", PawnIO device open failed?)");
                    }
                }
                catch (Exception ex)
                { if (++_errors <= 5) TempIpc.HelperLog("CPU temperature: " + ex.Message); }
            }

            public void Dispose()
            {
                try
                {
                    if (_computer != null && _computerType != null)
                        _computerType.GetMethod("Close", Type.EmptyTypes).Invoke(_computer, null);
                }
                catch { }
                _computer = null;
                if (_resolver != null)
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= _resolver;
                    _resolver = null;
                }
            }
        }

        // A sensor that answered on an earlier pass but not on this one. The library reports a
        // sensor's Value as null when a read does not land — another program polling the same SuperIO
        // chip is enough — and this is what used to take a fan tile off the screen for a couple of
        // seconds. The overlay now keeps the last reading, so this is only here to say how often it
        // happens on a given board, and it is capped so a chip that never answers cannot fill the log.
        private static readonly System.Collections.Generic.List<string> _seenIds =
            new System.Collections.Generic.List<string>();
        private static int _dropLogs;

        private static void LogDropped(SensorReading[] now)
        {
            System.Text.StringBuilder missing = null;
            for (int i = 0; i < _seenIds.Count; i++)
            {
                bool here = false;
                for (int j = 0; j < now.Length; j++)
                    if (now[j].Id == _seenIds[i]) { here = true; break; }
                if (here) continue;
                if (missing == null) missing = new System.Text.StringBuilder();
                else missing.Append(", ");
                missing.Append(_seenIds[i]);
            }

            if (missing != null && _dropLogs < 10)
            {
                _dropLogs++;
                TempIpc.HelperLog("sensor read came back empty for: " + missing
                    + (_dropLogs == 10 ? " (not logging this again)" : ""));
            }

            for (int j = 0; j < now.Length; j++)
                if (!string.IsNullOrEmpty(now[j].Id) && !_seenIds.Contains(now[j].Id))
                    _seenIds.Add(now[j].Id);
        }

        // The overlay asks for the wider probing by dropping a marker file into in\ — the only folder
        // it may write. A file rather than a command line because the scheduled task's arguments are
        // fixed (and must stay fixed: an argument a user could influence is an argument into a SYSTEM
        // process). Its presence is the whole message; nothing inside it is read.
        private static bool WideSensorsRequested()
        {
            return TempIpc.FlagSet(TempIpc.WideSensorsFlagPath());
        }

        private static void SetIfPresent(Type t, object o, string property)
        {
            try
            {
                PropertyInfo p = t.GetProperty(property);
                if (p != null && p.CanWrite) p.SetValue(o, true, null);
                else TempIpc.HelperLog("helper: " + property + " not available in this library version");
            }
            catch (Exception ex) { TempIpc.HelperLog("helper: " + property + ": " + ex.Message); }
        }

        // Every temperature and fan reading outside the CPU: motherboard / SuperIO / embedded
        // controller (chipset, VRM, board sensors) and storage. The CPU keeps its own dedicated
        // channel, so it is skipped here to avoid publishing it twice.
        private static SensorReading[] ReadWideSensors(PropertyInfo hardwareProp, object computer, bool logInventory)
        {
            List<SensorReading> list = new List<SensorReading>();
            System.Text.StringBuilder inv = logInventory ? new System.Text.StringBuilder() : null;

            IEnumerable hardware = (IEnumerable)hardwareProp.GetValue(computer, null);
            foreach (object hw in hardware)
            {
                Type ht = hw.GetType();
                object hwTypeObj = ht.GetProperty("HardwareType").GetValue(hw, null);
                string hwType = hwTypeObj == null ? "" : hwTypeObj.ToString();
                if (hwType == "Cpu") continue;

                ht.GetMethod("Update", Type.EmptyTypes).Invoke(hw, null);
                string hwName = "";
                object nm = ht.GetProperty("Name").GetValue(hw, null);
                if (nm != null) hwName = nm.ToString();

                Collect(hw, ht, hwType, hwName, list, inv);

                // Fans often hang off a sub-device (a Cooler under the motherboard), so one level of
                // SubHardware is walked too.
                try
                {
                    object subObj = ht.GetProperty("SubHardware") != null
                        ? ht.GetProperty("SubHardware").GetValue(hw, null) : null;
                    if (subObj is IEnumerable)
                    {
                        foreach (object sub in (IEnumerable)subObj)
                        {
                            Type st = sub.GetType();
                            st.GetMethod("Update", Type.EmptyTypes).Invoke(sub, null);
                            string subName = "";
                            object snm = st.GetProperty("Name").GetValue(sub, null);
                            if (snm != null) subName = snm.ToString();
                            Collect(sub, st, hwType, subName, list, inv);
                        }
                    }
                }
                catch (Exception ex) { TempIpc.HelperLog("subhardware: " + ex.Message); }
            }

            if (inv != null)
                TempIpc.HelperLog("chipset/fan sensors: " + (inv.Length == 0 ? "(none exposed)" : inv.ToString()));
            return list.ToArray();
        }

        private static void Collect(object hw, Type ht, string hwType, string hwName,
            List<SensorReading> list, System.Text.StringBuilder inv)
        {
            IEnumerable sensors = (IEnumerable)ht.GetProperty("Sensors").GetValue(hw, null);
            foreach (object se in sensors)
            {
                Type st = se.GetType();
                object stObj = st.GetProperty("SensorType").GetValue(se, null);
                string kind = stObj == null ? "" : stObj.ToString();
                if (kind != "Temperature" && kind != "Fan") continue;

                object val = st.GetProperty("Value").GetValue(se, null);
                if (val == null) continue;
                double v = Convert.ToDouble(val, CultureInfo.InvariantCulture);

                string name = "";
                object no = st.GetProperty("Name").GetValue(se, null);
                if (no != null) name = no.ToString();

                // Identifier is stable across reboots (e.g. /lpc/nct6797d/fan/1), which is what the
                // user's tile selection is stored against.
                string id = "";
                object idObj = st.GetProperty("Identifier") != null
                    ? st.GetProperty("Identifier").GetValue(se, null) : null;
                if (idObj != null) id = idObj.ToString();
                if (id.Length == 0) id = hwType + "/" + hwName + "/" + kind + "/" + name;

                if (inv != null)
                {
                    if (inv.Length > 0) inv.Append(", ");
                    inv.Append(hwType).Append(':').Append(name).Append('=')
                       .Append(v.ToString("0.#", CultureInfo.InvariantCulture));
                }

                if (kind == "Temperature")
                {
                    if (v <= 0 || v >= 150) continue;
                    // Not readings: thermal headroom, and the drive's own alarm thresholds. Measured
                    // on this machine, the library offered "Warning Temperature=82" and "Critical
                    // Temperature=84" as temperature sensors, which as a tile would look exactly like
                    // a component running at 84 degrees.
                    if (IsNotAReading(name)) continue;
                }
                else if (v < 0 || v > 20000) continue;

                SensorReading r;
                r.Id = id;
                r.Label = ShortLabel(name, hwName);
                r.Detail = hwName + " - " + name;
                r.Kind = kind == "Fan" ? SensorKind.Fan : SensorKind.Temperature;
                r.Value = v;
                list.Add(r);
            }
        }

        // A sensor whose name says it is a limit or a delta, not a current value.
        private static readonly string[] NotReadings =
            { "Distance", "Warning", "Critical", "Threshold", "Limit" };

        private static bool IsNotAReading(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < NotReadings.Length; i++)
                if (name.IndexOf(NotReadings[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // Tiles are small, so a sensor called "Temperature #2" on an "NCT6797D" is better shown as
        // something short and recognisable.
        //
        // Cutting at 12 characters was not enough: a board offering "System Fan #1", "#2" and "#3"
        // gave "System Fan #" three times, which the tile then clipped to "Syste..." three times -
        // three fans no one could tell apart. So the trailing number is kept whatever else goes, the
        // words that carry no information on a tile sitting under a "FANS (RPM)" heading are dropped,
        // and the long ones are compressed: "System Fan #1" -> "Sys 1", "CPU Fan" -> "CPU",
        // "Chassis Fan #2" -> "Case 2", "Temperature #2" -> "Temp 2".
        private static string ShortLabel(string sensorName, string hardwareName)
        {
            string s = string.IsNullOrEmpty(sensorName) ? hardwareName : sensorName;
            if (s == null) s = "";
            s = s.Replace("Temperature", "Temp").Trim();

            // The index is the only thing telling otherwise identical sensors apart, so it survives.
            int i = s.Length;
            while (i > 0 && char.IsDigit(s[i - 1])) i--;
            string num = s.Substring(i);

            string body = s.Substring(0, i).Replace("#", " ").Trim();
            body = body.Replace("System", "Sys").Replace("Chassis", "Case")
                       .Replace("Auxiliary", "Aux").Trim();
            // "Fan" is what the whole section is called; keep it only when it is all there is.
            if (body.Length > 3 && body.EndsWith("Fan", StringComparison.OrdinalIgnoreCase))
                body = body.Substring(0, body.Length - 3).Trim();
            if (body.Length > 10) body = body.Substring(0, 10).Trim();

            if (body.Length == 0) return num.Length > 0 ? "Sensor " + num : "Sensor";
            return num.Length > 0 ? body + " " + num : body;
        }

        private static string CurrentIdentity()
        {
            try { return System.Security.Principal.WindowsIdentity.GetCurrent().Name; }
            catch { return "?"; }
        }

        // Prefer the CPU package sensor (Intel "CPU Package" / AMD "Core (Tctl/Tdie)"), else the
        // hottest CPU temperature sensor.
        //
        // Pass an `inventory` to have every CPU temperature sensor recorded name=value. Because the
        // fallback silently reports the hottest sensor, a plausible-looking number is not evidence
        // that the package sensor was the one read — the inventory is what distinguishes the two,
        // and it is the only way to tell without a second sensor tool for comparison.
        private static bool TryReadCpu(PropertyInfo hardwareProp, object computer, out double celsius,
            out bool fromPackage, System.Text.StringBuilder inventory)
        {
            celsius = 0; fromPackage = false;
            double pkg = double.NaN, best = double.MinValue;
            IEnumerable hardware = (IEnumerable)hardwareProp.GetValue(computer, null);
            foreach (object hw in hardware)
            {
                Type ht = hw.GetType();
                object hwType = ht.GetProperty("HardwareType").GetValue(hw, null);
                if (hwType == null || hwType.ToString() != "Cpu") continue;
                ht.GetMethod("Update", Type.EmptyTypes).Invoke(hw, null);

                IEnumerable sensors = (IEnumerable)ht.GetProperty("Sensors").GetValue(hw, null);
                foreach (object se in sensors)
                {
                    Type st = se.GetType();
                    object stype = st.GetProperty("SensorType").GetValue(se, null);
                    if (stype == null || stype.ToString() != "Temperature") continue;
                    object val = st.GetProperty("Value").GetValue(se, null); // float?
                    if (val == null) continue;
                    double v = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                    if (v <= 0 || v >= 150) continue;

                    string name = "";
                    object no = st.GetProperty("Name").GetValue(se, null);
                    if (no != null) name = no.ToString();
                    if (inventory != null)
                    {
                        if (inventory.Length > 0) inventory.Append(", ");
                        inventory.Append(name).Append('=')
                                 .Append(v.ToString("0.0", CultureInfo.InvariantCulture));
                    }
                    // "P-Core #1 Distance to TjMax" is thermal headroom, not a temperature, but LHM
                    // exposes it as a Temperature sensor (measured: 24-30 while the cores read
                    // 70-76). Left in the inventory above, kept out of the selection below, so the
                    // hottest-sensor fallback can never return a delta as if it were a reading.
                    if (name.IndexOf("Distance", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    if (name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("Tdie", StringComparison.OrdinalIgnoreCase) >= 0)
                        pkg = v;
                    if (v > best) best = v;
                }
            }
            if (!double.IsNaN(pkg)) { celsius = pkg; fromPackage = true; return true; }
            if (best > double.MinValue) { celsius = best; return true; }
            return false;
        }
    }
}
