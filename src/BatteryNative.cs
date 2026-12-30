using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LoadView
{
    // Device enumeration shared by the battery readers: SetupAPI over a device class or enumerator,
    // and the unified device properties (the same ones Device Manager shows on its Details tab).
    internal static class DevEnum
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DEVPROPKEY
        {
            public Guid fmtid; public int pid;
            public DEVPROPKEY(string g, int p) { fmtid = new Guid(g); pid = p; }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr cls, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int idx, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devinfo, ref Guid cls, int idx, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, ref SP_DEVINFO_DATA dev);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int req);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out int type, byte[] buf, int size, out int req, int flags);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        private const int DIGCF_PRESENT = 2, DIGCF_ALLCLASSES = 4, DIGCF_DEVICEINTERFACE = 0x10;
        private static readonly IntPtr Invalid = new IntPtr(-1);

        internal static bool Usable { get { return !NativeGuard.Blocked("setupapi.dll"); } }

        internal delegate void NodeVisitor(IntPtr set, ref SP_DEVINFO_DATA dev, string instanceId);
        internal delegate void InterfaceVisitor(IntPtr set, ref SP_DEVINFO_DATA dev, string path);

        // Every present device node created by one bus enumerator ("BTHENUM"), whatever its class.
        internal static void Nodes(string enumerator, NodeVisitor visit)
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == Invalid) return;
            try
            {
                StringBuilder sb = new StringBuilder(512);
                for (int i = 0; ; i++)
                {
                    SP_DEVINFO_DATA d = new SP_DEVINFO_DATA(); d.cbSize = Marshal.SizeOf(d);
                    if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;
                    int req;
                    if (!SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req)) continue;
                    visit(set, ref d, sb.ToString());
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        // Every present interface of one interface class, with its path and its device node.
        internal static void Interfaces(Guid cls, InterfaceVisitor visit)
        {
            IntPtr set = SetupDiGetClassDevsW(ref cls, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == Invalid) return;
            try
            {
                for (int i = 0; ; i++)
                {
                    SP_DEVICE_INTERFACE_DATA d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cls, i, ref d)) break;
                    SP_DEVINFO_DATA dev = new SP_DEVINFO_DATA(); dev.cbSize = Marshal.SizeOf(dev);
                    int req;
                    SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out req, ref dev);
                    if (req <= 0 || req > 4096) continue;
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize is the fixed part (8 on x64, 6 on
                        // x86), the path follows the DWORD.
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, req, out req, ref dev))
                            visit(set, ref dev, Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        // 512 bytes holds almost every property; a longer one (a GPU's list of child devices with a
        // few monitors and software components on it, say) is read again at the size Windows asks for.
        internal static byte[] Prop(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            int type, req;
            byte[] buf = new byte[512];
            if (!SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out req, 0))
            {
                if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || req <= buf.Length || req > 65536) return null;
                buf = new byte[req];
                if (!SetupDiGetDevicePropertyW(set, ref d, ref key, out type, buf, buf.Length, out req, 0)) return null;
            }
            if (req < buf.Length) Array.Resize(ref buf, req);
            return buf;
        }

        private const int ErrorInsufficientBuffer = 122;

        internal static string PropString(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            byte[] b = Prop(set, ref d, key);
            if (b == null) return null;
            string s = Encoding.Unicode.GetString(b);
            int nul = s.IndexOf('\0');
            if (nul >= 0) s = s.Substring(0, nul);
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        internal static Guid PropGuid(IntPtr set, ref SP_DEVINFO_DATA d, DEVPROPKEY key)
        {
            byte[] b = Prop(set, ref d, key);
            return b != null && b.Length >= 16 ? new Guid(Sub(b, 16)) : Guid.Empty;
        }

        private static byte[] Sub(byte[] b, int n) { byte[] r = new byte[n]; Array.Copy(b, r, n); return r; }

        internal static readonly DEVPROPKEY FriendlyName = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        internal static readonly DEVPROPKEY DeviceDesc = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        internal static readonly DEVPROPKEY ContainerId = new DEVPROPKEY("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
        // Set by the Bluetooth stack on a device's root node: 0 when it is paired but not connected.
        internal static readonly DEVPROPKEY IsConnected = new DEVPROPKEY("83da6326-97a6-4088-9453-a1923f573b29", 15);
        // The level Windows shows in Settings -> Bluetooth & devices (a byte, 0..100).
        internal static readonly DEVPROPKEY BluetoothBattery = new DEVPROPKEY("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);
        internal static readonly DEVPROPKEY BluetoothClassOfDevice = new DEVPROPKEY("2bd67d8b-8beb-48d5-87e0-6cda3428040a", 10);
        // The device's Device ID record on its own node: who numbers the vendor (1 = Bluetooth SIG), the
        // vendor and the product.
        internal static readonly DEVPROPKEY BluetoothVidSource = new DEVPROPKEY("2bd67d8b-8beb-48d5-87e0-6cda3428040a", 6);
        internal static readonly DEVPROPKEY BluetoothVid = new DEVPROPKEY("2bd67d8b-8beb-48d5-87e0-6cda3428040a", 7);
        internal static readonly DEVPROPKEY BluetoothPid = new DEVPROPKEY("2bd67d8b-8beb-48d5-87e0-6cda3428040a", 8);
    }

    // The computer's own battery (or batteries - some laptops have two, and a UPS on USB shows up
    // the same way): the percentage as the tray icon shows it, plus the charge rate, time left and
    // wear the battery driver knows about.
    internal static class SystemBattery
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int ret, IntPtr ov);

        private static readonly Guid BatteryClass = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        private const uint IoctlQueryTag = 0x294040, IoctlQueryInfo = 0x294044, IoctlQueryStatus = 0x29404C;
        private const uint CapacityRelative = 0x40000000;
        private const uint PowerOnline = 1, PowerCharging = 4;

        // The battery interfaces change only when a battery is added or removed: listed again every
        // few minutes, not on every read.
        private static List<string> _paths;
        private static DateTime _listedUtc = DateTime.MinValue;

        internal struct Cell { public uint Caps, Design, Full, Capacity, State; public int Rate; }

        // Mains or battery, and whether energy saver (battery saver on Windows 10) is on: one cheap call
        // with no device behind it, so the CPU's "limited" badge asks it every tick it is read.
        // ACLineStatus 0 is battery (1 mains, 255 unknown - a desktop); SystemStatusFlag 1 is the saver.
        public static bool PowerStatus(out bool onBattery, out bool saver)
        {
            onBattery = false; saver = false;
            SYSTEM_POWER_STATUS s;
            if (!GetSystemPowerStatus(out s)) return false;
            onBattery = s.ACLineStatus == 0;
            saver = s.SystemStatusFlag == 1;
            return true;
        }

        // Battery saver on (Windows 10 and later): what does not have to run that often, should not.
        public static bool SaverOn()
        {
            bool onBattery, saver;
            return PowerStatus(out onBattery, out saver) && saver;
        }

        public static bool Read(out BatteryReading reading, out SystemPower power)
        {
            reading = new BatteryReading();
            power = new SystemPower();
            power.SecondsLeft = power.SecondsToFull = -1;
            power.HealthPct = -1;

            SYSTEM_POWER_STATUS sps;
            bool haveSps = GetSystemPowerStatus(out sps);
            bool spsBattery = haveSps && sps.BatteryFlag != 128 && sps.BatteryFlag != 255 && sps.BatteryLifePercent <= 100;

            List<Cell> cells = new List<Cell>();
            if (DevEnum.Usable)
            {
                if (_paths == null || (DateTime.UtcNow - _listedUtc).TotalMinutes >= 5)
                {
                    List<string> p = new List<string>();
                    DevEnum.Interfaces(BatteryClass, delegate(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string path) { p.Add(path); });
                    _paths = p;
                    _listedUtc = DateTime.UtcNow;
                }
                foreach (string path in _paths)
                {
                    Cell c;
                    if (Query(path, out c)) cells.Add(c);
                    else _listedUtc = DateTime.MinValue;   // gone or changed: list again next time
                }
            }
            if (!spsBattery && cells.Count == 0) return false;
            return Combine(spsBattery, sps.ACLineStatus == 1, sps.BatteryLifePercent, (sps.BatteryFlag & 8) != 0,
                sps.BatteryLifeTime, cells, out reading, out power);
        }

        // Pure: what the reading and the detail line are, from what Windows reported. Tested.
        internal static bool Combine(bool spsBattery, bool acOnline, int spsPercent, bool spsCharging, int lifeTimeSec,
            List<Cell> cells, out BatteryReading reading, out SystemPower power)
        {
            reading = new BatteryReading();
            power = new SystemPower();
            power.SecondsLeft = power.SecondsToFull = -1;
            power.HealthPct = -1;
            if (!spsBattery && cells.Count == 0) return false;

            long cap = 0, full = 0, design = 0, rate = 0;
            bool absolute = cells.Count > 0, rateKnown = false, online = acOnline, charging = spsCharging;
            foreach (Cell c in cells)
            {
                if ((c.Caps & CapacityRelative) != 0) absolute = false;
                if (c.Capacity != 0xFFFFFFFF) cap += c.Capacity;
                if (c.Full != 0xFFFFFFFF) full += c.Full;
                if (c.Design != 0xFFFFFFFF) design += c.Design;
                if (c.Rate != int.MinValue) { rate += c.Rate; rateKnown = true; }
                if ((c.State & PowerOnline) != 0) online = true;
                if ((c.State & PowerCharging) != 0) charging = true;
            }

            int pct;
            if (spsBattery) pct = spsPercent;
            else if (full > 0) pct = (int)Math.Round(100.0 * cap / full);
            else return false;
            if (pct < 0) pct = 0; else if (pct > 100) pct = 100;

            reading.Id = "sys";
            reading.Name = "Battery";
            reading.Kind = BatteryKind.System;
            reading.Percent = pct;
            reading.Source = "Windows";
            reading.State = charging ? ChargeState.Charging
                : online ? (pct >= 100 ? ChargeState.Full : ChargeState.Plugged)
                : ChargeState.Discharging;

            power.Present = true;
            power.Online = online;
            if (absolute && rateKnown && Math.Abs(rate) < 1000000) power.RateMw = (int)rate;
            if (!online && lifeTimeSec > 0) power.SecondsLeft = lifeTimeSec;
            if (charging && power.RateMw > 0 && absolute && full > cap)
                power.SecondsToFull = (int)((full - cap) * 3600L / power.RateMw);
            if (absolute && design > 0 && full > 0)
                power.HealthPct = Math.Min(100.0, 100.0 * full / design);
            return true;
        }

        private static bool Query(string path, out Cell c)
        {
            c = new Cell();
            using (SafeFileHandle h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                int ret;
                byte[] tag = new byte[4];
                if (!DeviceIoControl(h, IoctlQueryTag, new byte[4], 4, tag, 4, out ret, IntPtr.Zero)) return false;
                uint t = BitConverter.ToUInt32(tag, 0);
                if (t == 0) return false;

                byte[] q = new byte[12];
                Array.Copy(tag, q, 4);                    // InformationLevel 0 = BatteryInformation
                byte[] info = new byte[36];
                if (!DeviceIoControl(h, IoctlQueryInfo, q, 12, info, 36, out ret, IntPtr.Zero) || ret < 36) return false;
                c.Caps = BitConverter.ToUInt32(info, 0);
                c.Design = BitConverter.ToUInt32(info, 12);
                c.Full = BitConverter.ToUInt32(info, 16);

                byte[] wait = new byte[20];
                Array.Copy(tag, wait, 4);                 // timeout 0: answer now
                byte[] st = new byte[16];
                if (!DeviceIoControl(h, IoctlQueryStatus, wait, 20, st, 16, out ret, IntPtr.Zero) || ret < 16) return false;
                c.State = BitConverter.ToUInt32(st, 0);
                c.Capacity = BitConverter.ToUInt32(st, 4);
                c.Rate = BitConverter.ToInt32(st, 12);
                return true;
            }
        }
    }

    // Bluetooth devices, grouped the way Settings shows them (one entry per device, by its container
    // ID): headphones report their level through the hands-free profile, and Windows keeps it as a
    // device property; Bluetooth LE devices have a Battery Service that Windows reads for us.
    internal static class BluetoothBattery
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("BluetoothApis.dll")]
        private static extern int BluetoothGATTGetCharacteristics(SafeFileHandle h, IntPtr service, ushort count, byte[] buf, out ushort actual, uint flags);
        [DllImport("BluetoothApis.dll")]
        private static extern int BluetoothGATTGetCharacteristicValue(SafeFileHandle h, byte[] characteristic, uint size, byte[] value, out ushort required, uint flags);

        private static readonly Guid BatteryService = new Guid("0000180F-0000-1000-8000-00805F9B34FB");
        private const ushort BatteryLevel = 0x2A19;
        private const int CharSize = 36;   // BTH_LE_GATT_CHARACTERISTIC on x64 and x86

        // One paired device, as the Bluetooth stack's device nodes describe it (grouped by container).
        internal sealed class BtDevice
        {
            public Guid Container;
            public string Name;
            public bool Root, Connected, ConnectedKnown, Le;
            public int Battery = -1;             // Windows' own level (hands-free profile or GATT)
            public uint Cod;                     // class of device
            public ulong Address;                // classic devices only; never shown or reported
            // The services Windows found on it: one child node per service record, named after its UUID.
            public readonly HashSet<Guid> Services = new HashSet<Guid>();
            public int DidVendor = -1, DidProduct = -1;   // Device ID record (_VID&0001vvvv_PID&pppp)
            // Where the Device ID came from, the surer the higher: 1 a hands-free bypass service's ID,
            // 2 another service's ID, 3 the device's own properties.
            public int DidRank;
        }

        // A Device ID found somewhere: kept if it comes from a surer place than the one already there.
        internal static void OfferDid(BtDevice g, int vendor, int product, int rank)
        {
            if (rank <= g.DidRank) return;
            g.DidVendor = vendor;
            g.DidProduct = product;
            g.DidRank = rank;
        }

        // BTHENUM\{service}_VID&0001vvvv_PID&pppp\... (Bluetooth SIG numbering only). The hands-free
        // service may be listed as _HCIBYPASS_VID&... when its audio bypasses the host; that one counts
        // for less, in case a driver puts the adapter's own numbers there.
        internal static bool ParseDid(string instanceId, out int vendor, out int product, out bool bypass)
        {
            vendor = product = -1;
            bypass = false;
            Match did = Regex.Match(instanceId ?? "", @"(_HCIBYPASS)?_VID&0001([0-9A-F]{4})_PID&([0-9A-F]{4})", RegexOptions.IgnoreCase);
            if (!did.Success) return false;
            bypass = did.Groups[1].Success;
            vendor = Convert.ToInt32(did.Groups[2].Value, 16);
            product = Convert.ToInt32(did.Groups[3].Value, 16);
            return true;
        }

        // The device's own Device ID properties: a byte for the source, 16 bits each for vendor and
        // product. Only the Bluetooth SIG's numbering (source 1), as in the services' IDs.
        internal static bool DidFromProps(byte[] source, byte[] vid, byte[] pid, out int vendor, out int product)
        {
            vendor = product = -1;
            if (source == null || source.Length < 1 || source[0] != 1 || vid == null || vid.Length < 2 || pid == null || pid.Length < 2)
                return false;
            vendor = BitConverter.ToUInt16(vid, 0);
            product = BitConverter.ToUInt16(pid, 0);
            return true;
        }

        public static List<BatteryReading> Read() { return Read(null); }

        // With earbuds read directly (EarbudBattery), their buds and case replace Windows' one value.
        public static List<BatteryReading> Read(EarbudBattery earbuds)
        {
            List<BatteryReading> list = new List<BatteryReading>();
            if (!DevEnum.Usable) return list;
            return ToReadings(Devices(), earbuds);
        }

        internal static List<BatteryReading> ToReadings(List<BtDevice> devices, EarbudBattery earbuds)
        {
            return ToReadings(devices, earbuds, null);
        }

        // AirPods and Beats heard by AppleBattery: each bud and the case, in steps of 10 %.
        internal static List<BatteryReading> ToReadings(List<BtDevice> devices, EarbudBattery earbuds, AppleBattery apple)
        {
            List<BatteryReading> list = new List<BatteryReading>();
            foreach (BtDevice g in devices)
            {
                // Paired but switched off: Windows keeps the last level it saw, which is not news.
                if (!g.Root || string.IsNullOrEmpty(g.Name)) continue;
                if (g.ConnectedKnown && !g.Connected) continue;
                EarbudBattery.Result e = earbuds != null ? earbuds.Get(g.Container) : null;
                int caseAge = 0;
                bool heard = false;
                if (e == null && apple != null)
                {
                    e = apple.Get(g.Container, out caseAge);
                    heard = e != null;
                }
                if (g.Battery < 0 && e == null) continue;
                BatteryReading r = new BatteryReading();
                r.Id = "bt:" + g.Container.ToString("D");
                r.Name = g.Name;
                r.Kind = KindOf(g.Cod, g.Name);
                r.Percent = Math.Max(0, g.Battery);
                r.State = ChargeState.Unknown;
                r.Source = "Bluetooth";
                if (e != null) Apply(e, ref r);
                if (heard)
                {
                    r.Approx = true;           // tens of per cent
                    r.CaseAgeMin = caseAge;
                }
                list.Add(r);
            }
            return list;
        }

        // The buds and the case; the tile shows the weaker bud (the one that runs out first, and of two
        // at the same level the one not charging), or the single battery of headphones.
        internal static void Apply(EarbudBattery.Result e, ref BatteryReading r)
        {
            r.Source = e.Protocol ?? r.Source;
            if (e.Single.HasValue)
            {
                r.Percent = e.Single.Value;
                r.State = e.SingleState;
            }
            else if (e.Left.HasValue || e.Right.HasValue)
            {
                r.Left = e.Left; r.LeftState = e.LeftState;
                r.Right = e.Right; r.RightState = e.RightState;
                bool useLeft = e.Left.HasValue && (!e.Right.HasValue || e.Left.Value < e.Right.Value
                    || (e.Left.Value == e.Right.Value && e.LeftState != ChargeState.Charging));
                r.Percent = useLeft ? e.Left.Value : e.Right.Value;
                r.State = useLeft ? e.LeftState : e.RightState;
            }
            if (e.Case.HasValue) { r.Case = e.Case; r.CaseState = e.CaseState; }
            if (r.Kind == BatteryKind.Other && (e.Left.HasValue || e.Right.HasValue)) r.Kind = BatteryKind.Headset;
        }

        // For "Report a device": every paired Bluetooth device, without its address.
        internal static List<string> ReportLines()
        {
            List<string> lines = new List<string>();
            if (!DevEnum.Usable) return lines;
            foreach (BtDevice g in Devices())
            {
                if (!g.Root || string.IsNullOrEmpty(g.Name)) continue;
                lines.Add(ReportLine(g));
            }
            lines.Sort(StringComparer.OrdinalIgnoreCase);
            return lines;
        }

        internal static string ReportLine(BtDevice g)
        {
            string s = "\"" + DeviceReport.Mask(g.Name) + "\"  " + (g.ConnectedKnown ? (g.Connected ? "connected" : "not connected") : "connection unknown")
                + "  class 0x" + g.Cod.ToString("X6") + "  " + (g.Le ? "LE" : "classic")
                + "  battery " + (g.Battery >= 0 ? g.Battery + " %" : "-");
            if (g.DidVendor >= 0) s += "  device ID " + g.DidVendor.ToString("X4") + ":" + g.DidProduct.ToString("X4");
            return s;
        }

        internal static List<BtDevice> Devices()
        {
            Dictionary<Guid, BtDevice> groups = new Dictionary<Guid, BtDevice>();
            foreach (string en in new string[] { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" })
                DevEnum.Nodes(en, delegate(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string id)
                {
                    Guid cont = DevEnum.PropGuid(set, ref d, DevEnum.ContainerId);
                    if (cont == Guid.Empty) return;
                    BtDevice g;
                    if (!groups.TryGetValue(cont, out g)) { g = new BtDevice(); g.Container = cont; groups[cont] = g; }
                    string up = id.ToUpperInvariant();
                    if (up.StartsWith(@"BTHENUM\DEV_", StringComparison.Ordinal) || up.StartsWith(@"BTHLE\DEV_", StringComparison.Ordinal))
                    {
                        g.Root = true;
                        g.Le = up.StartsWith(@"BTHLE\", StringComparison.Ordinal);
                        if (!g.Le) g.Address = AddressOf(up);
                        g.Name = DevEnum.PropString(set, ref d, DevEnum.FriendlyName) ?? DevEnum.PropString(set, ref d, DevEnum.DeviceDesc);
                        byte[] conn = DevEnum.Prop(set, ref d, DevEnum.IsConnected);
                        if (conn != null && conn.Length >= 1) { g.ConnectedKnown = true; g.Connected = conn[0] != 0; }
                        byte[] cod = DevEnum.Prop(set, ref d, DevEnum.BluetoothClassOfDevice);
                        if (cod != null && cod.Length >= 4) g.Cod = BitConverter.ToUInt32(cod, 0);
                        int vid, pid;
                        if (DidFromProps(DevEnum.Prop(set, ref d, DevEnum.BluetoothVidSource), DevEnum.Prop(set, ref d, DevEnum.BluetoothVid),
                                DevEnum.Prop(set, ref d, DevEnum.BluetoothPid), out vid, out pid))
                            OfferDid(g, vid, pid, 3);
                    }
                    else if (up.StartsWith(@"BTHENUM\{", StringComparison.Ordinal))
                    {
                        // BTHENUM\{<service UUID>}_VID&0001vvvv_PID&pppp\...  or  ..._LOCALMFG&...
                        int close = up.IndexOf('}');
                        Guid svc;
                        if (close > 9 && Guid.TryParse(up.Substring(8, close - 7), out svc)) g.Services.Add(svc);
                        int vid, pid;
                        bool bypass;
                        if (ParseDid(up, out vid, out pid, out bypass)) OfferDid(g, vid, pid, bypass ? 1 : 2);
                    }
                    byte[] b = DevEnum.Prop(set, ref d, DevEnum.BluetoothBattery);
                    if (b != null && b.Length >= 1 && b[0] <= 100) g.Battery = b[0];
                });

            if (!NativeGuard.Blocked("BluetoothApis.dll"))
            {
                try
                {
                    DevEnum.Interfaces(BatteryService, delegate(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string path)
                    {
                        Guid cont = DevEnum.PropGuid(set, ref d, DevEnum.ContainerId);
                        BtDevice g;
                        if (cont == Guid.Empty || !groups.TryGetValue(cont, out g) || g.Battery >= 0) return;
                        int level = GattLevel(path);
                        if (level >= 0) g.Battery = level;
                    });
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            }
            return new List<BtDevice>(groups.Values);
        }

        // BTHENUM\DEV_AABBCCDDEEFF\... -> 0xAABBCCDDEEFF; 0 when it is not there.
        internal static ulong AddressOf(string instanceId)
        {
            Match m = Regex.Match(instanceId ?? "", @"^BTHENUM\\DEV_([0-9A-F]{12})(\\|$)", RegexOptions.IgnoreCase);
            return m.Success ? Convert.ToUInt64(m.Groups[1].Value, 16) : 0;
        }

        private static int GattLevel(string path)
        {
            using (SafeFileHandle h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return -1;
                ushort n;
                BluetoothGATTGetCharacteristics(h, IntPtr.Zero, 0, null, out n, 0);
                if (n == 0 || n > 64) return -1;
                byte[] chars = new byte[CharSize * n];
                if (BluetoothGATTGetCharacteristics(h, IntPtr.Zero, n, chars, out n, 0) != 0) return -1;
                for (int i = 0; i < n; i++)
                {
                    byte[] ch = new byte[CharSize];
                    Array.Copy(chars, i * CharSize, ch, 0, CharSize);
                    bool isShort = ch[4] != 0, readable = ch[29] != 0;
                    if (!isShort || !readable || BitConverter.ToUInt16(ch, 8) != BatteryLevel) continue;
                    byte[] val = new byte[16];
                    ushort need;
                    // Flags 0: Windows answers from what it already has where it can, rather than
                    // waking the device for every read.
                    if (BluetoothGATTGetCharacteristicValue(h, ch, (uint)val.Length, val, out need, 0) != 0) continue;
                    if (BitConverter.ToInt32(val, 0) >= 1 && val[4] <= 100) return val[4];
                }
            }
            return -1;
        }

        // From the Bluetooth class of device where there is one, from the name otherwise.
        internal static BatteryKind KindOf(uint cod, string name)
        {
            uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
            if (major == 0x04) return BatteryKind.Headset;
            if (major == 0x05)
            {
                uint low = minor & 0x0F, high = (minor >> 4) & 0x03;
                if (low == 0x01 || low == 0x02) return BatteryKind.Gamepad;
                if (high == 0x02) return BatteryKind.Mouse;
                if (high == 0x01 || high == 0x03) return BatteryKind.Keyboard;
            }
            return KindFromName(name);
        }

        internal static BatteryKind KindFromName(string name)
        {
            string l = (name ?? "").ToLowerInvariant();
            if (l.Contains("mouse") || l.Contains("mx master") || l.Contains("mx anywhere") || l.Contains("trackball"))
                return BatteryKind.Mouse;
            if (l.Contains("keyboard") || l.Contains("keys")) return BatteryKind.Keyboard;
            if (l.Contains("controller") || l.Contains("gamepad") || l.Contains("dualsense") || l.Contains("dualshock"))
                return BatteryKind.Gamepad;
            if (l.Contains("headset") || l.Contains("headphone") || l.Contains("buds") || l.Contains("airpods")
                || l.Contains("earbud") || l.Contains("momentum") || l.Contains("wh-") || l.Contains("wf-"))
                return BatteryKind.Headset;
            return BatteryKind.Other;
        }
    }

    // Xbox controllers through XInput, which reports a level (empty / low / medium / full) rather
    // than a percentage - shown as an approximate one.
    internal static class XInputBattery
    {
        [DllImport("xinput1_4.dll")]
        private static extern int XInputGetBatteryInformation(int user, byte devType, byte[] info);

        private static bool _missing;

        public static List<BatteryReading> Read()
        {
            List<BatteryReading> list = new List<BatteryReading>();
            if (_missing || NativeGuard.Blocked("xinput1_4.dll")) return list;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    byte[] b = new byte[2];
                    if (XInputGetBatteryInformation(i, 0, b) != 0) continue;
                    int pct = Level(b[0], b[1]);
                    if (pct < 0) continue;
                    BatteryReading r = new BatteryReading();
                    r.Id = "xinput:" + i;
                    r.Name = "Xbox controller " + (i + 1);
                    r.Kind = BatteryKind.Gamepad;
                    r.Percent = pct;
                    r.Approx = true;
                    r.State = ChargeState.Unknown;
                    r.Source = "XInput";
                    list.Add(r);
                }
            }
            catch (DllNotFoundException) { _missing = true; }
            catch (EntryPointNotFoundException) { _missing = true; }
            return list;
        }

        // Only batteries (alkaline, NiMH): a wired controller has none to show.
        internal static int Level(byte type, byte level)
        {
            if (type != 2 && type != 3) return -1;
            switch (level)
            {
                case 0: return 5;
                case 1: return 30;
                case 2: return 65;
                case 3: return 100;
            }
            return -1;
        }
    }

    // One HID top-level collection: what it is and how big its reports are. Opened with no access
    // rights at all for this, which Windows allows even for the mouse and keyboard it holds itself.
    internal sealed class HidInfo
    {
        public string Path;
        public ushort Vid, Pid;
        public string Product = "";
        public ushort UsagePage, Usage;
        public int InLen, OutLen, FeatLen;
        public string Physical;              // the same for every collection of one device interface
        public int Interface = -1;           // the USB interface number (mi_XX in the path); -1 if none
        public string Iface = "";            // "mi_02&col03": interface and collection, from the path
        public Guid Container;               // every collection of one physical device shares it
        public bool Bluetooth;               // HID over Bluetooth (classic or LE), not USB
        public int BatteryReportId = -1;     // a standard battery value, and in which report
        public bool BatteryInFeature;
        public ushort BatteryPage, BatteryUsage, BatteryLink;
        public int BatteryMin, BatteryMax;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(SafeFileHandle h, byte[] attrs);
        [DllImport("hid.dll")] private static extern bool HidD_GetProductString(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] internal static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] internal static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr pp, byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetSpecificValueCaps(int type, ushort page, ushort link, ushort usage, byte[] caps, ref ushort len, IntPtr pp);

        internal const int HidpStatusSuccess = 0x00110000;
        internal const int HidpInput = 0, HidpFeature = 2;
        private const int ValueCapsSize = 72;

        internal static bool Usable
        {
            get { return DevEnum.Usable && !NativeGuard.Blocked("hid.dll"); }
        }

        // Battery Strength (Generic Device Controls) and Relative State of Charge (Battery System).
        private static readonly ushort[][] BatteryUsages = { new ushort[] { 0x06, 0x20 }, new ushort[] { 0x85, 0x64 } };

        public static List<HidInfo> Enumerate()
        {
            List<HidInfo> list = new List<HidInfo>();
            if (!Usable) return list;
            Guid g;
            HidD_GetHidGuid(out g);
            List<string> paths = new List<string>();
            Dictionary<string, Guid> containers = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            DevEnum.Interfaces(g, delegate(IntPtr set, ref DevEnum.SP_DEVINFO_DATA d, string path)
            {
                paths.Add(path);
                containers[path] = DevEnum.PropGuid(set, ref d, DevEnum.ContainerId);
            });
            // Listing the paths is cheap; opening every collection and parsing its descriptor is
            // what costs (tens of ms for two dozen). A collection's description never changes while
            // its path exists, so only new paths are opened.
            lock (_cache)
            {
                Dictionary<string, HidInfo> next = new Dictionary<string, HidInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    HidInfo hi;
                    if (!_cache.TryGetValue(path, out hi)) hi = Describe(path);
                    if (hi == null) continue;
                    Guid c;
                    if (containers.TryGetValue(path, out c)) hi.Container = c;
                    next[path] = hi;
                    list.Add(hi);
                }
                _cache.Clear();
                foreach (KeyValuePair<string, HidInfo> e in next) _cache[e.Key] = e.Value;
            }
            return list;
        }

        private static readonly Dictionary<string, HidInfo> _cache = new Dictionary<string, HidInfo>(StringComparer.OrdinalIgnoreCase);

        private static HidInfo Describe(string path)
        {
            using (SafeFileHandle h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                HidInfo hi = new HidInfo();
                hi.Path = path;
                hi.Physical = PhysicalKey(path);
                string lower = path.ToLowerInvariant();
                Match mi = Regex.Match(lower, "[&#]mi_([0-9a-f]{2})");
                if (mi.Success) hi.Interface = Convert.ToInt32(mi.Groups[1].Value, 16);
                hi.Iface = IfaceOf(path);
                hi.Bluetooth = lower.Contains("{00001124-") || lower.Contains("{00001812-");
                byte[] attrs = new byte[12];
                BitConverter.GetBytes(12).CopyTo(attrs, 0);
                if (!HidD_GetAttributes(h, attrs)) return null;
                hi.Vid = BitConverter.ToUInt16(attrs, 4);
                hi.Pid = BitConverter.ToUInt16(attrs, 6);
                byte[] ps = new byte[256];
                if (HidD_GetProductString(h, ps, ps.Length))
                {
                    string s = Encoding.Unicode.GetString(ps);
                    int nul = s.IndexOf('\0');
                    hi.Product = (nul >= 0 ? s.Substring(0, nul) : s).Trim();
                }
                IntPtr pp;
                if (!HidD_GetPreparsedData(h, out pp)) return hi;
                try
                {
                    byte[] caps = new byte[64];
                    if (HidP_GetCaps(pp, caps) != HidpStatusSuccess) return hi;
                    hi.Usage = BitConverter.ToUInt16(caps, 0);
                    hi.UsagePage = BitConverter.ToUInt16(caps, 2);
                    hi.InLen = BitConverter.ToUInt16(caps, 4);
                    hi.OutLen = BitConverter.ToUInt16(caps, 6);
                    hi.FeatLen = BitConverter.ToUInt16(caps, 8);
                    // A UPS (power device pages) is already the system battery: Windows' HID battery
                    // driver hands it to the battery class.
                    if (hi.UsagePage == 0x84 || hi.UsagePage == 0x85) return hi;
                    foreach (int type in new int[] { HidpFeature, HidpInput })
                    {
                        int len = type == HidpFeature ? hi.FeatLen : hi.InLen;
                        if (len < 2) continue;
                        foreach (ushort[] pu in BatteryUsages)
                        {
                            byte[] vc = new byte[ValueCapsSize * 8];
                            ushort n = 8;
                            if (HidP_GetSpecificValueCaps(type, pu[0], 0, pu[1], vc, ref n, pp) != HidpStatusSuccess || n == 0) continue;
                            if (vc[15] == 0) continue;   // IsAbsolute
                            hi.BatteryReportId = vc[2];
                            hi.BatteryInFeature = type == HidpFeature;
                            hi.BatteryPage = pu[0];
                            hi.BatteryUsage = pu[1];
                            hi.BatteryLink = BitConverter.ToUInt16(vc, 6);
                            hi.BatteryMin = BitConverter.ToInt32(vc, 40);
                            hi.BatteryMax = BitConverter.ToInt32(vc, 44);
                            return hi;
                        }
                    }
                }
                finally { HidD_FreePreparsedData(pp); }
                return hi;
            }
        }

        // "\\?\hid#vid_1d57&pid_fa60&mi_02&col03#..." -> "mi_02&col03": the interface and the
        // collection, which some makers' protocols live on one particular combination of.
        internal static string IfaceOf(string path)
        {
            string[] parts = (path ?? "").ToLowerInvariant().Split('#');
            if (parts.Length < 2) return "";
            List<string> keep = new List<string>();
            foreach (string t in parts[1].Split('&'))
                if (Regex.IsMatch(t, "^(mi_|col)[0-9a-f]{2}$")) keep.Add(t);
            return string.Join("&", keep.ToArray());
        }

        // "\\?\hid#vid_046d&pid_c539&mi_02&col02#8&2a0d2b4b&0&0001#{guid}" -> the part every
        // collection of that interface shares: without "&col02" and without the last "&0001".
        internal static string PhysicalKey(string path)
        {
            string[] parts = (path ?? "").ToLowerInvariant().Split('#');
            if (parts.Length < 3) return (path ?? "").ToLowerInvariant();
            string a = Regex.Replace(parts[1], "&col[0-9a-f]+", "");
            string b = parts[2];
            int amp = b.LastIndexOf('&');
            if (amp > 0) b = b.Substring(0, amp);
            return a + "#" + b;
        }
    }

    // A HID collection opened for reports in both directions, with timeouts: a device that does not
    // answer must not hold up the reader for ever.
    internal sealed class HidChannel : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out int n, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
        [DllImport("hid.dll")] private static extern bool HidD_FlushQueue(SafeFileHandle h);

        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, FlagOverlapped = 0x40000000;
        private const int ErrorIoPending = 997;

        private readonly SafeFileHandle _h;
        private readonly ManualResetEvent _done = new ManualResetEvent(false);

        private HidChannel(SafeFileHandle h) { _h = h; }

        public static HidChannel Open(string path, bool write)
        {
            SafeFileHandle h = HidInfo.CreateFileW(path, GenericRead | (write ? GenericWrite : 0), 3, IntPtr.Zero, 3,
                FlagOverlapped, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new HidChannel(h);
        }

        public void Flush() { HidD_FlushQueue(_h); }

        public bool Write(byte[] report, int timeoutMs) { return Io(false, report, timeoutMs) == report.Length; }

        // Bytes read, or -1 when nothing came in time.
        public int Read(byte[] buf, int timeoutMs) { return Io(true, buf, timeoutMs); }

        private int Io(bool read, byte[] buf, int timeoutMs)
        {
            // OVERLAPPED: Internal, InternalHigh, Offset/OffsetHigh (or Pointer), hEvent.
            int size = 2 * IntPtr.Size + 8 + IntPtr.Size;
            IntPtr ov = Marshal.AllocHGlobal(size);
            GCHandle pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(ov, i, 0);
                Marshal.WriteIntPtr(ov, 2 * IntPtr.Size + 8, _done.SafeWaitHandle.DangerousGetHandle());
                _done.Reset();
                bool ok = read ? ReadFile(_h, pin.AddrOfPinnedObject(), buf.Length, IntPtr.Zero, ov)
                               : WriteFile(_h, pin.AddrOfPinnedObject(), buf.Length, IntPtr.Zero, ov);
                int n;
                if (!ok)
                {
                    if (Marshal.GetLastWin32Error() != ErrorIoPending) return -1;
                    if (!_done.WaitOne(Math.Max(1, timeoutMs)))
                    {
                        // The buffer stays pinned until the cancelled request has really finished.
                        CancelIoEx(_h, ov);
                        GetOverlappedResult(_h, ov, out n, true);
                        return -1;
                    }
                }
                return GetOverlappedResult(_h, ov, out n, false) ? n : -1;
            }
            finally
            {
                pin.Free();
                Marshal.FreeHGlobal(ov);
            }
        }

        public void Dispose()
        {
            _h.Dispose();
            _done.Close();
        }
    }

    // Devices that report a standard HID battery value - some Bluetooth keyboards, some 2.4 GHz
    // receivers. Most gaming receivers do not; their makers use their own commands instead (see
    // LogitechBattery for the one LoadView speaks).
    internal static class HidBattery
    {
        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pp, byte[] report, int len);

        public static List<BatteryReading> Read(List<HidInfo> all)
        {
            List<BatteryReading> list = new List<BatteryReading>();
            HashSet<string> done = new HashSet<string>();
            foreach (HidInfo hi in all)
            {
                if (hi.BatteryReportId < 0 || hi.Product.Length == 0 || done.Contains(hi.Physical)) continue;
                int pct = ReadOne(hi);
                if (pct < 0) continue;
                done.Add(hi.Physical);
                BatteryReading r = new BatteryReading();
                r.Id = "hid:" + hi.Vid.ToString("x4") + ":" + hi.Pid.ToString("x4") + ":" + BatteryReading.IdPart(hi.Product);
                r.Name = hi.Product;
                r.Kind = KindOf(all, hi);
                r.Percent = pct;
                r.State = ChargeState.Unknown;
                r.Source = "HID";
                list.Add(r);
            }
            return list;
        }

        [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);

        private static int ReadOne(HidInfo hi)
        {
            // Read/write where Windows allows it (some devices want it for feature reports), else
            // read-only. Feature reports go through a plain handle: HidD_GetFeature is synchronous.
            using (SafeFileHandle meta = Open(hi.Path, 0xC0000000) ?? Open(hi.Path, 0x80000000) ?? Open(hi.Path, 0))
            {
                if (meta == null) return -1;
                IntPtr pp;
                if (!HidInfo.HidD_GetPreparsedData(meta, out pp)) return -1;
                try
                {
                    int type = hi.BatteryInFeature ? HidInfo.HidpFeature : HidInfo.HidpInput;
                    byte[] report = new byte[hi.BatteryInFeature ? hi.FeatLen : hi.InLen];
                    report[0] = (byte)hi.BatteryReportId;
                    if (hi.BatteryInFeature)
                    {
                        if (!HidD_GetFeature(meta, report, report.Length)) return -1;
                    }
                    else
                    {
                        // One short, passive wait for the next input report; a quiet device is left
                        // alone rather than waited for.
                        HidChannel ch = HidChannel.Open(hi.Path, false);
                        if (ch == null) return -1;
                        int n;
                        using (ch) n = ch.Read(report, 100);
                        if (n < 2 || report[0] != hi.BatteryReportId) return -1;
                    }
                    uint value;
                    if (HidP_GetUsageValue(type, hi.BatteryPage, hi.BatteryLink, hi.BatteryUsage, out value, pp, report, report.Length)
                        != HidInfo.HidpStatusSuccess) return -1;
                    return Scale(value, hi.BatteryMin, hi.BatteryMax, hi.BatteryPage == 0x85);
                }
                finally { HidInfo.HidD_FreePreparsedData(pp); }
            }
        }

        private static SafeFileHandle Open(string path, uint access)
        {
            SafeFileHandle h = HidInfo.CreateFileW(path, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            h.Dispose();
            return null;
        }

        // Battery Strength is a value in the descriptor's logical range; Relative State of Charge
        // is already a percentage.
        internal static int Scale(uint raw, int min, int max, bool alreadyPercent)
        {
            if (min != 0 || max <= 0 || max > 65535 || raw > (uint)max) return -1;
            if (alreadyPercent) return raw <= 100 ? (int)raw : -1;
            return (int)((raw * 100 + (uint)max / 2) / (uint)max);
        }

        // What the device is, from its other collections: a mouse, a keyboard, a game controller.
        private static BatteryKind KindOf(List<HidInfo> all, HidInfo hi)
        {
            foreach (HidInfo o in all)
            {
                if (o.Physical != hi.Physical || o.UsagePage != 1) continue;
                if (o.Usage == 2) return BatteryKind.Mouse;
                if (o.Usage == 6) return BatteryKind.Keyboard;
                if (o.Usage == 4 || o.Usage == 5) return BatteryKind.Gamepad;
            }
            return BluetoothBattery.KindFromName(hi.Product);
        }
    }
}
