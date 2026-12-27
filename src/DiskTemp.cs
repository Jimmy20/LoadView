using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LoadView
{
    // Disk temperatures, and deliberately **without** the elevated helper.
    //
    // The usual way to read a drive's temperature is SMART, which needs a handle opened for read
    // access and therefore administrator rights. This does not: IOCTL_STORAGE_QUERY_PROPERTY is
    // declared FILE_ANY_ACCESS, so a handle opened with *zero* desired access is enough, and that
    // succeeds for a standard user. Measured on this machine: the query returned
    // "Version=40 Size=56 Crit=85 Warn=83 InfoCount=2" with both entries at 46 C, and the NVMe
    // SMART/health log read through the same IOCTL agreed to the degree.
    //
    // Two details worth keeping, both learned the hard way:
    //  * The entry array does NOT start at offset 16 the way the documented field list implies — on
    //    this machine it starts at 24. The header length is therefore derived as
    //    Size - InfoCount * sizeof(entry) rather than hard-coded.
    //  * Model and serial come from the same IOCTL (StorageDeviceProperty), so no WMI is involved
    //    and enumeration costs a handful of handle opens.
    //
    // A spinning hard disk that has spun down is left alone (see LeaveAlone): every question here -
    // the temperature property, SMART, the health logs - is a command the disk has to spin up for, so
    // asking every 12 s would have kept it from ever spinning down. Its tile keeps the last reading for
    // a little while and then shows a moon, as a sleeping GPU's does. SSDs have nothing to spin.
    internal sealed class DiskTemp
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr sa,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inSize,
            byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetDevicePowerState(IntPtr hDevice, out bool pfOn);

        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        private const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x002D1100;
        private const int FILE_DEVICE_DISK = 0x00000007;
        private const int StorageDeviceProperty = 0;
        private const int StorageDeviceSeekPenaltyProperty = 7;
        private const int StorageDeviceTemperatureProperty = 52;
        // A SMART status this recent from the temperature read is the health read's too (see ReadHealth).
        private const double SmartFreshSec = 60;
        private const int TempInfoSize = 16;          // sizeof(STORAGE_TEMPERATURE_INFO)
        private const int MaxDrives = 16;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_SHARE_RW = 3;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        private sealed class Disk
        {
            public int Index;
            public string Id;
            public string Label;
            public string Detail;
            public int Bus;          // STORAGE_BUS_TYPE: which health questions it is asked (see DiskHealth)
            public bool Spins;       // a spinning hard disk (it incurs a seek penalty)
            public int Smart = -1;   // the SMART status the last temperature read had (1 failing, 0 not)
            public DateTime SmartUtc = DateTime.MinValue;
            public DiskHealthReading LastHealth;   // its health when last read, for while it is spun down
        }

        private List<Disk> _disks;
        private readonly List<SensorReading> _readings = new List<SensorReading>();
        private readonly List<SensorReading> _asleep = new List<SensorReading>();
        private string _idSig = "";
        // Drives that report no health, logged once each rather than every 15 minutes.
        private readonly HashSet<string> _healthLogged = new HashSet<string>(StringComparer.Ordinal);

        // Moves on whenever a rescan finds a different set of drives, so the health of one that has just
        // been attached is read then rather than at the next quarter of an hour.
        public int Generation { get; private set; }

        // Enumerate once and then only occasionally: drives rarely come and go, and each probe is a
        // handle open. The caller decides how often (see TempProvider.Loop).
        //
        // What a drive is called and whether it spins come from Windows' own record of it (the descriptor
        // and the seek penalty), which no command to the drive is needed for; only then is an awake drive
        // asked for a temperature. A spun-down hard disk is not asked: one LoadView has read before stays
        // listed (its tile turns into a moon), one it has not is looked at once it is awake - a disk that
        // was asleep when LoadView started has no tile until then, rather than a moon for a disk that may
        // have no sensor at all.
        public void Rescan()
        {
            List<Disk> found = new List<Disk>();
            List<Disk> before = _disks ?? new List<Disk>();
            Dictionary<int, string> letters = DriveLetters();

            for (int i = 0; i < MaxDrives; i++)
            {
                IntPtr h = Open(@"\\.\PhysicalDrive" + i.ToString(CultureInfo.InvariantCulture));
                if (h == InvalidHandle) continue;
                try
                {
                    string model, serial;
                    int bus;
                    Describe(h, out model, out serial, out bus);

                    Disk d = new Disk();
                    d.Index = i;
                    d.Id = "disk:" + (serial.Length > 0 ? serial : Sanitise(model) + ":" + i);
                    d.Detail = model.Length > 0 ? model : "PhysicalDrive" + i;
                    string letter;
                    d.Label = letters.TryGetValue(i, out letter) ? letter : "Disk " + i;
                    d.Bus = bus;
                    d.Spins = Spins(h);
                    bool known = false;
                    foreach (Disk old in before)
                        if (old.Id == d.Id)
                        {
                            d.Smart = old.Smart; d.SmartUtc = old.SmartUtc; d.LastHealth = old.LastHealth;
                            known = true;
                        }

                    if (d.Spins && LeaveAlone(true, PowerState(h)))
                    {
                        if (!known) continue;   // never read: looked at once it is awake
                    }
                    else
                    {
                        double t;
                        int smart;
                        bool any = TryAnyTemperature(h, out t, out smart);
                        NoteSmart(d, smart);
                        if (!any) continue;   // no sensor at all: not worth a tile
                    }
                    found.Add(d);
                }
                finally { CloseHandle(h); }
            }
            _disks = found;

            StringBuilder sig = new StringBuilder();
            foreach (Disk d in found) sig.Append(d.Id).Append('|').Append(d.Label).Append(';');
            if (sig.ToString() != _idSig) { _idSig = sig.ToString(); Generation++; }
        }

        // Each drive's health (see DiskHealth), through the same zero-access handle as its temperature.
        // Rarely: TempProvider asks at start and every 15 minutes. A drive that reports nothing - behind a
        // USB bridge, or a RAID driver that does not pass the query on - is simply left out. A spun-down
        // hard disk is not asked: its last reading stands in, marked as such, so its line and what has been
        // told about it stay put rather than coming and going with the disk's sleep.
        public DiskHealthReading[] ReadHealth()
        {
            if (_disks == null) Rescan();
            List<DiskHealthReading> list = new List<DiskHealthReading>();
            DateTime now = DateTime.UtcNow;
            foreach (Disk d in _disks)
            {
                IntPtr h = Open(@"\\.\PhysicalDrive" + d.Index.ToString(CultureInfo.InvariantCulture));
                if (h == InvalidHandle) continue;
                try
                {
                    if (d.Spins && LeaveAlone(true, PowerState(h)))
                    {
                        if (d.LastHealth == null) continue;
                        DiskHealthReading kept = d.LastHealth.Copy();
                        kept.Asleep = true;
                        kept.Label = d.Label;
                        list.Add(kept);
                        continue;
                    }
                    int smart = (now - d.SmartUtc).TotalSeconds < SmartFreshSec ? d.Smart : -1;
                    int error;
                    DiskHealthReading r = DiskHealth.Read(h, d.Bus, smart, out error);
                    if (r == null)
                    {
                        d.LastHealth = null;
                        if (_healthLogged.Add(d.Id))
                            Log.Write("drive health: " + d.Detail + " (bus " + d.Bus.ToString(CultureInfo.InvariantCulture)
                                + ") reports none" + (error != 0 ? ", error " + error.ToString(CultureInfo.InvariantCulture) : ""));
                        continue;
                    }
                    r.Id = d.Id;
                    r.Label = d.Label;
                    r.Model = d.Detail;
                    d.LastHealth = r;
                    list.Add(r);
                }
                finally { CloseHandle(h); }
            }
            return list.ToArray();
        }

        // Current readings for the disks found by the last Rescan. A spun-down hard disk gets none, and
        // is listed in AsleepNow instead.
        public SensorReading[] Read()
        {
            if (_disks == null) Rescan();
            _readings.Clear();
            _asleep.Clear();
            for (int i = 0; i < _disks.Count; i++)
            {
                Disk d = _disks[i];
                IntPtr h = Open(@"\\.\PhysicalDrive" + d.Index.ToString(CultureInfo.InvariantCulture));
                if (h == InvalidHandle) continue;
                try
                {
                    if (d.Spins && LeaveAlone(true, PowerState(h)))
                    {
                        _asleep.Add(SensorReading.Asleep(d.Id, d.Label, d.Detail));
                        continue;
                    }
                    double t;
                    int smart;
                    bool ok = TryAnyTemperature(h, out t, out smart);
                    NoteSmart(d, smart);
                    if (!ok) continue;
                    SensorReading r;
                    r.Id = d.Id; r.Label = d.Label; r.Detail = d.Detail;
                    r.Kind = SensorKind.Temperature; r.Value = t;
                    _readings.Add(r);
                }
                finally { CloseHandle(h); }
            }
            return _readings.ToArray();
        }

        // The disks the last Read left alone because they had spun down, as place-holders for their tiles.
        public SensorReading[] AsleepNow() { return _asleep.ToArray(); }

        private static void NoteSmart(Disk d, int smart)
        {
            if (smart < 0) return;
            d.Smart = smart;
            d.SmartUtc = DateTime.UtcNow;
        }

        // ---------- leaving a spun-down hard disk alone ----------

        // Whether the disk is in its working state as Windows' power management sees it: 1 yes, 0 powered
        // down, -1 cannot tell. GetDevicePowerState asks Windows, not the disk - it is the call Windows
        // itself recommends for "would accessing it spin it up?" - so it is safe on a sleeping disk.
        internal static int PowerState(IntPtr h)
        {
            try
            {
                bool on;
                return GetDevicePowerState(h, out on) ? (on ? 1 : 0) : -1;
            }
            catch (Exception) { return -1; }
        }

        // A spinning disk that is powered down is not asked anything. An SSD is (it has nothing to spin up,
        // and its temperature matters most when it is busiest), and so is a disk whose state cannot be told,
        // as LoadView always did - better a reading than a tile that never comes.
        internal static bool LeaveAlone(bool spins, int power)
        {
            return spins && power == 0;
        }

        // A seek penalty is what a spinning disk has and an SSD has not (DEVICE_SEEK_PENALTY_DESCRIPTOR,
        // IncursSeekPenalty at 8). Windows answers it from what it learned of the drive when it found it.
        // Unknown counts as not spinning: asked as before.
        private static bool Spins(IntPtr h)
        {
            try
            {
                byte[] inb = new byte[12];
                WriteInt(inb, 0, StorageDeviceSeekPenaltyProperty);
                WriteInt(inb, 4, 0);
                byte[] o = new byte[16];
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, inb, inb.Length, o, o.Length, out ret, IntPtr.Zero)
                    || ret < 9)
                    return false;
                return o[8] != 0;
            }
            catch (Exception) { return false; }
        }

        // For the live check: the same questions about one drive, by number, without reading it.
        internal static bool ProbePower(int index, out bool spins, out int power)
        {
            spins = false; power = -1;
            IntPtr h = Open(@"\\.\PhysicalDrive" + index.ToString(CultureInfo.InvariantCulture));
            if (h == InvalidHandle) return false;
            try { spins = Spins(h); power = PowerState(h); return true; }
            finally { CloseHandle(h); }
        }

        private static IntPtr Open(string path)
        {
            // access = 0: enough for a query IOCTL, and the reason no elevation is needed.
            try { return CreateFileW(path, 0, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero); }
            catch { return InvalidHandle; }
        }

        // Best available source, in order. The temperature property is the clean one but in practice
        // only NVMe answers it: on a desktop with two NVMe and two SATA drives, only the NVMe pair
        // produced a tile. SATA drives keep their temperature in a SMART attribute instead.
        // smart: the SMART status, when the SMART path was taken and answered (else -1).
        private static bool TryAnyTemperature(IntPtr h, out double celsius, out int smart)
        {
            smart = -1;
            if (TryTemperature(h, out celsius)) return true;
            return TrySmartTemperature(h, out celsius, out smart);
        }

        // SMART attributes via IOCTL_STORAGE_PREDICT_FAILURE.
        //
        // The usual way to read SMART is IOCTL_ATA_PASS_THROUGH, which needs a handle opened for read
        // access and therefore administrator rights. This one is declared FILE_ANY_ACCESS like the
        // temperature property, so the same zero-access handle works and SATA drives get a tile
        // without the driver or elevation.
        //
        // VendorSpecific carries the ATA "read attributes" page: two bytes of revision, then up to 30
        // entries of 12 bytes { id, flags[2], current, worst, raw[6], reserved }. Attribute 194
        // (0xC2) is the temperature in degrees Celsius; 190 (0xBE) is the airflow sensor, used only if
        // 194 is absent.
        private const int SmartTempAttr = 194;
        private const int SmartAirflowAttr = 190;

        // The same answer carries the SMART status (PredictFailure), which the health read then need not
        // ask for again (see ReadHealth).
        private static bool TrySmartTemperature(IntPtr h, out double celsius, out int smart)
        {
            celsius = 0;
            smart = -1;
            try
            {
                // STORAGE_PREDICT_FAILURE { ULONG PredictFailure; BYTE VendorSpecific[512]; }
                byte[] o = new byte[516];
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_PREDICT_FAILURE, null, 0, o, o.Length,
                        out ret, IntPtr.Zero))
                    return false;
                if (ret >= 4) smart = ReadUInt(o, 0) != 0 ? 1 : 0;
                if (ret < 6 + 12) return false;

                int table = 4 + 2;                 // past PredictFailure, past the revision word
                double airflow = -1;
                for (int i = 0; i < 30; i++)
                {
                    int at = table + i * 12;
                    if (at + 12 > ret) break;
                    int id = o[at];
                    if (id == 0) continue;         // empty slot
                    double raw = o[at + 5];        // first raw byte holds the value for both attrs
                    if (raw <= 0 || raw >= 120) continue;
                    if (id == SmartTempAttr) { celsius = raw; return true; }
                    if (id == SmartAirflowAttr && airflow < 0) airflow = raw;
                }
                if (airflow > 0) { celsius = airflow; return true; }
            }
            catch { }
            return false;
        }

        private static bool TryTemperature(IntPtr h, out double celsius)
        {
            celsius = 0;
            try
            {
                byte[] inb = new byte[12];
                WriteInt(inb, 0, StorageDeviceTemperatureProperty);
                WriteInt(inb, 4, 0);                      // PropertyStandardQuery
                byte[] o = new byte[512];
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, inb, inb.Length, o, o.Length,
                        out ret, IntPtr.Zero) || ret < 16)
                    return false;

                int size = (int)ReadUInt(o, 4);
                int count = ReadUShort(o, 12);
                if (count < 1 || size < 16 || size > ret) return false;

                // The array's offset is whatever is left once the entries are accounted for; the
                // documented 16-byte header is not what the driver actually returns.
                int header = size - count * TempInfoSize;
                if (header < 16 || header > 64) return false;

                double best = double.MinValue;
                for (int i = 0; i < count; i++)
                {
                    int at = header + i * TempInfoSize;
                    if (at + 4 > ret) break;
                    double t = ReadShort(o, at + 2);
                    if (t > 0 && t < 120 && t > best) best = t;   // 0 = "this sensor has nothing"
                }
                if (best == double.MinValue) return false;
                celsius = best;
                return true;
            }
            catch { return false; }
        }

        // Model + serial from STORAGE_DEVICE_DESCRIPTOR: offsets into the same buffer, ASCII, NUL
        // terminated. Both may be absent, which the caller handles. And the bus the drive hangs on
        // (BusType, at 28): NVMe, SATA, USB... - 0, unknown, when the descriptor does not say.
        private static void Describe(IntPtr h, out string model, out string serial, out int bus)
        {
            model = ""; serial = ""; bus = 0;
            try
            {
                byte[] inb = new byte[12];
                WriteInt(inb, 0, StorageDeviceProperty);
                WriteInt(inb, 4, 0);
                byte[] o = new byte[1024];
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, inb, inb.Length, o, o.Length,
                        out ret, IntPtr.Zero) || ret < 36)
                    return;

                string vendor = AsciiAt(o, (int)ReadUInt(o, 12), ret);
                string product = AsciiAt(o, (int)ReadUInt(o, 16), ret);
                serial = Sanitise(AsciiAt(o, (int)ReadUInt(o, 24), ret));
                model = (vendor + " " + product).Trim();
                bus = (int)ReadUInt(o, 28);
            }
            catch { }
        }

        // Physical drive number -> the drive letters living on it, so a tile can say "C:" instead of
        // "Disk 0".
        //
        // IOCTL_STORAGE_GET_DEVICE_NUMBER rather than VOLUME_GET_VOLUME_DISK_EXTENTS, and the
        // DeviceType check is the entire point: a cloud-storage drive (Google Drive mounts one, and
        // reports itself as Fixed) answered the extents query in a way that read as "disk 0", so its
        // letter was labelled onto the boot SSD's tile -- reported from a machine whose C: tile read
        // "C: F:". A virtual file system is not FILE_DEVICE_DISK, so it is now rejected outright.
        private static Dictionary<int, string> DriveLetters()
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            try
            {
                foreach (System.IO.DriveInfo di in System.IO.DriveInfo.GetDrives())
                {
                    if (di.DriveType != System.IO.DriveType.Fixed) continue;
                    string root = di.Name.TrimEnd('\\');           // "C:"
                    IntPtr h = Open(@"\\.\" + root);
                    if (h == InvalidHandle) continue;
                    try
                    {
                        // STORAGE_DEVICE_NUMBER { DEVICE_TYPE DeviceType; ULONG DeviceNumber;
                        //                         ULONG PartitionNumber; }
                        byte[] o = new byte[32];
                        int ret;
                        if (!DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0,
                                o, o.Length, out ret, IntPtr.Zero) || ret < 12)
                            continue;
                        if ((int)ReadUInt(o, 0) != FILE_DEVICE_DISK) continue;   // not a real disk volume
                        int disk = (int)ReadUInt(o, 4);
                        if (disk < 0 || disk >= MaxDrives) continue;
                        string cur;
                        map[disk] = map.TryGetValue(disk, out cur) ? cur + " " + root : root;
                    }
                    finally { CloseHandle(h); }
                }
            }
            catch { }
            return map;
        }

        private static string AsciiAt(byte[] b, int offset, int limit)
        {
            if (offset <= 0 || offset >= limit) return "";
            int end = offset;
            while (end < limit && b[end] != 0) end++;
            try { return Encoding.ASCII.GetString(b, offset, end - offset).Trim(); }
            catch { return ""; }
        }

        // Serials arrive padded, spaced and occasionally with punctuation; keep it to something that
        // is safe in an ini value and stable across reboots.
        private static string Sanitise(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                    sb.Append(c);
            }
            return sb.ToString();
        }

        private static void WriteInt(byte[] b, int at, int v)
        {
            b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16); b[at + 3] = (byte)(v >> 24);
        }
        private static uint ReadUInt(byte[] b, int at)
        {
            return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        }
        private static int ReadUShort(byte[] b, int at) { return b[at] | (b[at + 1] << 8); }
        private static int ReadShort(byte[] b, int at)
        {
            int v = b[at] | (b[at + 1] << 8);
            return v > 32767 ? v - 65536 : v;
        }
    }
}
