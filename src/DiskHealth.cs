using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LoadView
{
    // One drive's own account of its health, as it gave it at one look. Every figure is the drive's
    // own; -1 where it reported none. Never changed once handed over: TempProvider's thread makes it,
    // the overlay only reads it.
    internal sealed class DiskHealthReading
    {
        public string Id = "";          // "disk:<serial>", the same id as the drive's temperature tile
        public string Label = "";       // "C:", "C: D:", "Disk 1" - as the temperature tile says it
        public string Model = "";
        public bool Nvme;               // NVMe health log; false: ATA device statistics / SMART status
        public int Critical = -1;       // NVMe "critical warning" byte, a bit field
        public int Spare = -1;          // NVMe available spare, %
        public int SpareMin = -1;       // ...and the drive's own threshold for it, %
        public int Wear = -1;           // share of the rated endurance used, %; NVMe counts on past 100
        public double Written = -1;     // bytes the computer has written to it, and read from it
        public double ReadBytes = -1;
        public long Hours = -1;         // power-on hours
        public long UnsafeShutdowns = -1;
        public long Errors = -1;        // NVMe media and data integrity errors; ATA reported uncorrectable errors
        public int Smart = -1;          // ATA SMART status: 1 = the drive expects to fail, 0 = it does not
        // A spun-down hard disk is not asked (that would spin it up): these are its figures from the
        // last time it was awake (see DiskTemp.ReadHealth).
        public bool Asleep;

        public bool Failing { get { return Smart == 1; } }

        internal DiskHealthReading Copy() { return (DiskHealthReading)MemberwiseClone(); }
    }

    // How a line looks: dim, orange for wear (time to plan a replacement), red for a fault the drive
    // reports or errors that have just risen.
    internal enum DiskHealthLevel { Fine, Worn, Fault }

    // Settings -> Drives & processes -> Drive health: which drives get a line under DRIVES.
    internal enum DiskHealthShow { Off, Problems, Always }

    // What is wrong, if anything, by the drive's own account. Errors is the exception: a rising error
    // count is judged against what LoadView saw before (see DiskHealthMemory), not by the drive.
    [Flags]
    internal enum DiskIssue
    {
        None = 0,
        ReadOnly = 1,       // NVMe: the media has been made read-only
        Failing = 2,        // ATA: SMART predicts a failure
        Degraded = 4,       // NVMe: reliability degraded by media or internal errors
        BackupFailed = 8,   // NVMe: the power-loss protection (volatile memory backup) has failed
        Critical = 16,      // NVMe: any other critical warning bit
        Spare = 32,         // NVMe: available spare below the drive's own threshold (its bit 0)
        WornOut = 64,       // 100 % of the rated endurance used (comes with Worn)
        Worn = 128,         // 90 % or more of it
        Errors = 256        // more media / uncorrectable errors than a week before
    }

    // A drive's health line under DRIVES, ready to draw: the left part ("C:  wear 22 %"), then the
    // details for the right edge, longest first - the panel takes the first that fits - and the hover text.
    internal struct DiskHealthLine
    {
        public string Id;
        public string Left;
        public string[] Right;
        public DiskHealthLevel Level;
        public string Tip;
    }

    // SSD (and disk) health, read from the drive itself and - like the temperatures in DiskTemp -
    // deliberately without administrator rights.
    //
    // NVMe: the SMART / Health Information log (log page 02h) through IOCTL_STORAGE_QUERY_PROPERTY with
    // StorageDeviceProtocolSpecificProperty. That IOCTL is FILE_ANY_ACCESS, so the same zero-access
    // handle DiskTemp uses is enough; measured on a Micron 2450 as a standard user, it gave the critical
    // warning, spare, percentage used, data units written, power-on hours and media errors. The adapter
    // variant is the fallback some drivers answer instead.
    //
    // SATA: the same query with ProtocolTypeAta asks for an ATA log page (READ LOG EXT), here the
    // Device Statistics log (04h) - a standard one, unlike the SMART attributes, whose meaning varies by
    // maker. Pages 01h (hours, sectors written and read), 04h (uncorrectable errors) and 07h (percentage
    // used). Windows' own AHCI driver (storahci) turns the query into READ LOG EXT with the log address
    // from ProtocolDataRequestValue and the page from ProtocolDataRequestSubValue, for the device and not
    // the adapter; other SATA drivers (Intel RST, a maker's own) may not pass it on, and then the drive
    // simply has no health line. No SATA drive was at hand to try it on. Each page's header must name the
    // page asked for, so an answer that means something else is never taken for one. Plus the SMART
    // status (IOCTL_STORAGE_PREDICT_FAILURE, also FILE_ANY_ACCESS), which is what Windows' own "a hard
    // disk problem" warning is built on - taken from the temperature read where that has just asked.
    //
    // A spinning hard disk that has spun down is not asked anything at all (see DiskTemp): any of these
    // questions would spin it up again.
    //
    // Everything sent is a read: the two log reads and the SMART status. No write, no vendor command, and
    // drives behind USB bridges are not asked at all - a bridge is where an answer is least to be trusted.
    internal static class DiskHealth
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inSize,
            byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        // The figures move by the month (a percent of wear takes weeks of heavy use), so at start and
        // every 15 minutes is plenty - and costs one IOCTL per drive.
        public const double EverySec = 15 * 60;
        // Wear at which the line turns orange and the notification is told. 100 % is the maker's rated
        // endurance reached - not a failure, but past it the drive runs on borrowed time.
        public const int WornPct = 90;
        // A rise in the error count stays red on the line for this long, then it is history.
        public const double ErrorsFreshDays = 7;

        // The last readings the overlay took in, for the Settings page to say which drives report their
        // health. Null until a first read; UI thread.
        internal static DiskHealthReading[] Latest;

        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x002D1100;
        private const int StorageAccessAlignmentProperty = 6;
        private const int StorageAdapterProtocolSpecificProperty = 49;
        private const int StorageDeviceProtocolSpecificProperty = 50;
        private const int ProtocolTypeAta = 2, ProtocolTypeNvme = 3;
        private const int NVMeDataTypeLogPage = 2, AtaDataTypeLogPage = 2;
        private const int NvmeHealthLog = 0x02;
        private const int AtaDeviceStatistics = 0x04;
        // STORAGE_PROPERTY_QUERY up to AdditionalParameters, and STORAGE_PROTOCOL_SPECIFIC_DATA.
        private const int QueryHeader = 8;
        private const int ProtocolData = 40;
        // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version and Size, then the protocol data.
        private const int DescriptorSize = 8 + ProtocolData;
        internal const int LogBytes = 512;

        // STORAGE_BUS_TYPE values that matter here.
        internal const int BusUnknown = 0, BusScsi = 1, BusAta = 3, BusRaid = 8, BusSata = 11, BusNvme = 17;

        // Which questions a drive on this bus is asked. NVMe: the NVMe log. SATA: the ATA log and the SMART
        // status. RAID (Intel RST and its VMD mode report even a single drive as RAID), SCSI and unknown -
        // some vendor NVMe drivers say one of those: both logs, whose answers are checked, but not the SMART
        // status, which a RAID driver may answer for the array. USB, card readers, virtual disks: nothing.
        internal static void Plan(int bus, out bool nvme, out bool ata, out bool smart)
        {
            nvme = bus == BusNvme || bus == BusRaid || bus == BusScsi || bus == BusUnknown;
            ata = bus == BusSata || bus == BusAta || bus == BusRaid || bus == BusUnknown;
            smart = bus == BusSata || bus == BusAta;
        }

        // ---------- reading ----------

        // One drive, through a handle opened with no access rights. Null when it reports nothing worth a
        // line; error is the last Windows error code, for the log. smart: the SMART status the temperature
        // read has just had from the same drive (1 failing, 0 not, -1 none), so that it is not asked twice.
        internal static DiskHealthReading Read(IntPtr h, int bus, int smartStatus, out int error)
        {
            error = 0;
            bool nvme, ata, smart;
            Plan(bus, out nvme, out ata, out smart);
            DiskHealthReading r = new DiskHealthReading();
            bool any = false;
            byte[] o = new byte[DescriptorSize + LogBytes];
            int at;

            // The adapter's answer only for a drive on its own NVMe controller: behind RAID (RST/VMD) the
            // adapter is the one in front of several drives, and its answer could be another drive's.
            if (nvme && (QueryLog(h, StorageDeviceProtocolSpecificProperty, ProtocolTypeNvme, NVMeDataTypeLogPage,
                             NvmeHealthLog, 0, o, out at, ref error)
                         || (bus == BusNvme && QueryLog(h, StorageAdapterProtocolSpecificProperty, ProtocolTypeNvme,
                             NVMeDataTypeLogPage, NvmeHealthLog, 0, o, out at, ref error))))
            {
                any = ParseNvme(o, at, r);
                r.Nvme = any;
            }

            if (!any && ata)
            {
                int sector = LogicalSector(h);
                foreach (int page in new int[] { 1, 4, 7 })
                {
                    // Page 1 is in every drive that has the log at all: without it, nothing else is asked.
                    if (!QueryLog(h, StorageDeviceProtocolSpecificProperty, ProtocolTypeAta, AtaDataTypeLogPage,
                            AtaDeviceStatistics, page, o, out at, ref error))
                    {
                        if (page == 1) break;
                        continue;
                    }
                    if (ParseAtaPage(o, at, page, sector, r)) any = true;
                    else if (page == 1) break;
                }
            }

            // Fine on its own is no reason for a line (there would be nothing else on it); failing is.
            if (smart)
            {
                int status = smartStatus;
                bool failing;
                if (status < 0 && TryPredictFailure(h, out failing, ref error)) status = failing ? 1 : 0;
                r.Smart = status;
                if (status == 1) any = true;
            }
            return any ? r : null;
        }

        private static bool QueryLog(IntPtr h, int property, int protocol, int dataType, int value, int subValue,
            byte[] o, out int at, ref int error)
        {
            at = -1;
            try
            {
                // STORAGE_PROPERTY_QUERY { PropertyId, QueryType, AdditionalParameters = STORAGE_PROTOCOL_SPECIFIC_DATA }
                byte[] inb = new byte[QueryHeader + ProtocolData + LogBytes];
                WriteInt(inb, 0, property);
                WriteInt(inb, 4, 0);                       // PropertyStandardQuery
                WriteInt(inb, 8, protocol);
                WriteInt(inb, 12, dataType);
                WriteInt(inb, 16, value);                  // NVMe: log page id; ATA: log address
                WriteInt(inb, 20, subValue);               // NVMe: offset into the log; ATA: page number
                WriteInt(inb, 24, ProtocolData);           // ProtocolDataOffset: right after this structure
                WriteInt(inb, 28, LogBytes);               // ProtocolDataLength
                Array.Clear(o, 0, o.Length);
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, inb, inb.Length, o, o.Length, out ret, IntPtr.Zero))
                {
                    error = Marshal.GetLastWin32Error();
                    return false;
                }
                return Reply(o, ret, protocol == ProtocolTypeNvme, out at);
            }
            catch (Exception) { return false; }
        }

        // The answer is a STORAGE_PROTOCOL_DATA_DESCRIPTOR { Version, Size, STORAGE_PROTOCOL_SPECIFIC_DATA }
        // with the data ProtocolDataOffset bytes past the start of that last part, and the data must be whole
        // inside what came back. at = where the 512 bytes of the log start.
        //
        // An NVMe answer is also checked the way Microsoft's own sample checks it (Version and Size), as that
        // is the one check the data itself does not make up for. An ATA page carries its own number and
        // revision in its header, which ParseAtaPage insists on; the descriptor's are left alone there, since
        // the AHCI path was not seen on this machine and a stricter check could only lose a good answer.
        internal static bool Reply(byte[] o, int ret, bool checkVersion, out int at)
        {
            at = -1;
            if (o == null || ret < DescriptorSize || ret > o.Length) return false;
            if (checkVersion && (ReadUInt(o, 0) != DescriptorSize || ReadUInt(o, 4) != DescriptorSize)) return false;
            long offset = ReadUInt(o, 8 + 16), length = ReadUInt(o, 8 + 20);
            if (offset < ProtocolData || length < LogBytes) return false;
            long start = 8 + offset;
            if (start + LogBytes > ret) return false;
            at = (int)start;
            return true;
        }

        // The SMART status: STORAGE_PREDICT_FAILURE { ULONG PredictFailure; BYTE VendorSpecific[512]; }.
        private static bool TryPredictFailure(IntPtr h, out bool failing, ref int error)
        {
            failing = false;
            try
            {
                byte[] o = new byte[4 + 512];
                int ret;
                if (!DeviceIoControl(h, IOCTL_STORAGE_PREDICT_FAILURE, null, 0, o, o.Length, out ret, IntPtr.Zero))
                {
                    error = Marshal.GetLastWin32Error();
                    return false;
                }
                if (ret < 4) return false;
                failing = ReadUInt(o, 0) != 0;
                return true;
            }
            catch (Exception) { return false; }
        }

        // The size of the sectors the ATA statistics count (STORAGE_ACCESS_ALIGNMENT_DESCRIPTOR); 512 when
        // Windows does not say.
        private static int LogicalSector(IntPtr h)
        {
            try
            {
                byte[] inb = new byte[12];
                WriteInt(inb, 0, StorageAccessAlignmentProperty);
                byte[] o = new byte[64];
                int ret;
                if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, inb, inb.Length, o, o.Length, out ret, IntPtr.Zero)
                    && ret >= 20)
                {
                    uint n = ReadUInt(o, 16);
                    if (n >= 512 && n <= 65536 && (n & (n - 1)) == 0) return (int)n;
                }
            }
            catch (Exception) { }
            return 512;
        }

        // ---------- the drive's own words ----------

        // NVMe SMART / Health Information (log page 02h, NVMe 1.4 figure 194), little-endian:
        //   0 critical warning, 1-2 composite temperature (K), 3 available spare (%), 4 its threshold (%),
        //   5 percentage used, 32 data units read, 48 data units written (128-bit, units of 1000 x 512
        //   bytes), 128 power-on hours, 144 unsafe shutdowns, 160 media and data integrity errors (all
        //   128-bit). False for something that is not a health log: all zero, or a spare past 100 %.
        internal static bool ParseNvme(byte[] b, int at, DiskHealthReading r)
        {
            if (b == null || at < 0 || at + LogBytes > b.Length) return false;
            bool blank = true;
            for (int i = 0; i < LogBytes && blank; i++) if (b[at + i] != 0) blank = false;
            if (blank) return false;
            int kelvin = b[at + 1] | (b[at + 2] << 8);
            int spare = b[at + 3], spareMin = b[at + 4];
            if (spare > 100 || spareMin > 100) return false;
            if (kelvin != 0 && (kelvin < 200 || kelvin > 450)) return false;

            r.Critical = b[at];
            r.Spare = spare;
            r.SpareMin = spareMin;
            r.Wear = b[at + 5];
            r.ReadBytes = U128(b, at + 32) * 512000.0;
            r.Written = U128(b, at + 48) * 512000.0;
            r.Hours = Counter(b, at + 128);
            r.UnsafeShutdowns = Counter(b, at + 144);
            r.Errors = Counter(b, at + 160);
            return true;
        }

        // One page of the ATA Device Statistics log (ACS-4 9.5). The first quadword is the header: revision
        // (word, 0001h) and the page number (byte 2). Each statistic is a quadword whose top bits say
        // whether it is supported (63) and holds a valid value (62); the value is in the low bits.
        //   page 01h  General:            16 power-on hours (32 bits), 24 logical sectors written (48),
        //                                 40 logical sectors read (48)
        //   page 04h  General errors:      8 number of reported uncorrectable errors (32)
        //   page 07h  Solid state device:  8 percentage used endurance indicator (8)
        // True when the page was the one asked for and gave at least one figure.
        internal static bool ParseAtaPage(byte[] b, int at, int page, int sectorBytes, DiskHealthReading r)
        {
            if (b == null || at < 0 || at + LogBytes > b.Length) return false;
            int revision = b[at] | (b[at + 1] << 8);
            if (revision == 0 || b[at + 2] != page) return false;
            if (sectorBytes <= 0) sectorBytes = 512;
            bool any = false;
            ulong v;
            switch (page)
            {
                case 1:
                    if (Stat(b, at + 16, out v)) { r.Hours = (long)(v & 0xFFFFFFFFUL); any = true; }
                    if (Stat(b, at + 24, out v)) { r.Written = (v & 0xFFFFFFFFFFFFUL) * (double)sectorBytes; any = true; }
                    if (Stat(b, at + 40, out v)) { r.ReadBytes = (v & 0xFFFFFFFFFFFFUL) * (double)sectorBytes; any = true; }
                    break;
                case 4:
                    if (Stat(b, at + 8, out v)) { r.Errors = (long)(v & 0xFFFFFFFFUL); any = true; }
                    break;
                case 7:
                    if (Stat(b, at + 8, out v)) { r.Wear = (int)(v & 0xFFUL); any = true; }
                    break;
            }
            return any;
        }

        private static bool Stat(byte[] b, int at, out ulong value)
        {
            value = U64(b, at);
            const ulong Supported = 1UL << 63, Valid = 1UL << 62;
            return (value & Supported) != 0 && (value & Valid) != 0;
        }

        // ---------- judging ----------

        // What the drive itself says is wrong. Low spare is the drive's own verdict (critical-warning bit
        // 0), not LoadView's sum with its figures, which the hover text shows. Bit 1 - a temperature past
        // the drive's limit - is left out on purpose: it is over once the drive cools, and the temperature
        // has a tile, a red highlight and a notification of its own.
        internal static DiskIssue Issues(DiskHealthReading r)
        {
            DiskIssue i = DiskIssue.None;
            if (r == null) return i;
            if (r.Critical > 0)
            {
                if ((r.Critical & 0x01) != 0) i |= DiskIssue.Spare;
                if ((r.Critical & 0x04) != 0) i |= DiskIssue.Degraded;
                if ((r.Critical & 0x08) != 0) i |= DiskIssue.ReadOnly;
                if ((r.Critical & 0x10) != 0) i |= DiskIssue.BackupFailed;
                if ((r.Critical & 0xE0) != 0) i |= DiskIssue.Critical;
            }
            if (r.Wear >= 100) i |= DiskIssue.WornOut | DiskIssue.Worn;
            else if (r.Wear >= WornPct) i |= DiskIssue.Worn;
            if (r.Failing) i |= DiskIssue.Failing;
            return i;
        }

        // Wear alone is orange - a replacement to plan, not a fault; anything else the drive reports, and
        // errors that have just risen, are red.
        internal static DiskHealthLevel LevelOf(DiskIssue issues)
        {
            if ((issues & ~(DiskIssue.Worn | DiskIssue.WornOut)) != DiskIssue.None) return DiskHealthLevel.Fault;
            return issues != DiskIssue.None ? DiskHealthLevel.Worn : DiskHealthLevel.Fine;
        }

        // What one reading says about the problem a token names: 1 it is there, 0 it is not, -1 the reading
        // does not have the figure it is judged on (a partial answer: the critical-warning byte, the wear or
        // the SMART status missing this time). A told problem is dropped only on a 0, never on a -1.
        internal static int State(DiskHealthReading r, string token)
        {
            int bits = 0;
            switch (token)
            {
                case "spare": bits = 0x01; break;
                case "degraded": bits = 0x04; break;
                case "readonly": bits = 0x08; break;
                case "backup": bits = 0x10; break;
                case "critical": bits = 0xE0; break;
                case "wear90": return r.Wear < 0 ? -1 : (r.Wear >= WornPct ? 1 : 0);
                case "wear100": return r.Wear < 0 ? -1 : (r.Wear >= 100 ? 1 : 0);
                case "failing": return r.Smart < 0 ? -1 : (r.Smart == 1 ? 1 : 0);
                default: return -1;
            }
            return r.Critical < 0 ? -1 : ((r.Critical & bits) != 0 ? 1 : 0);
        }

        // The problems of an earlier set that this reading cannot tell about: they stand as they were.
        internal static string Carry(DiskHealthReading r, string earlier)
        {
            if (string.IsNullOrEmpty(earlier)) return "";   // the usual case, every 2 s: nothing to carry
            List<string> keep = new List<string>();
            foreach (string t in Split(earlier)) if (State(r, t) < 0) keep.Add(t);
            return Normalize(string.Join("+", keep.ToArray()));
        }

        // What was told, less what this reading reports fine again: should that come back, it is news.
        internal static string Without(DiskHealthReading r, string told)
        {
            if (string.IsNullOrEmpty(told)) return "";
            List<string> keep = new List<string>();
            foreach (string t in Split(told)) if (State(r, t) != 0) keep.Add(t);
            return Normalize(string.Join("+", keep.ToArray()));
        }

        // The problems this reading reports, plus those of the earlier set it cannot tell about.
        internal static string SignatureOf(DiskHealthReading r, string earlier)
        {
            return Union(Signature(Issues(r)), Carry(r, earlier));
        }

        // The worst first: what the line shows when there is room for one thing.
        private static readonly DiskIssue[] Severity =
        {
            DiskIssue.ReadOnly, DiskIssue.Failing, DiskIssue.Degraded, DiskIssue.BackupFailed, DiskIssue.Critical,
            DiskIssue.Spare, DiskIssue.WornOut, DiskIssue.Errors, DiskIssue.Worn
        };

        private static readonly string[] Tokens =
            { "readonly", "failing", "degraded", "backup", "critical", "spare", "wear100", "errors", "wear90" };

        // A stable name for a set of problems ("spare+wear90"), for remembering what has been told. The
        // error count has a rule of its own and is never part of it.
        internal static string Signature(DiskIssue issues)
        {
            if ((issues & ~DiskIssue.Errors) == DiskIssue.None) return "";
            List<string> parts = new List<string>();
            for (int i = 0; i < Severity.Length; i++)
                if (Severity[i] != DiskIssue.Errors && (issues & Severity[i]) != 0) parts.Add(Tokens[i]);
            return string.Join("+", parts.ToArray());
        }

        // Every problem in sig has been told already (it is in told).
        internal static bool Covers(string told, string sig)
        {
            List<string> have = Split(told);
            foreach (string t in Split(sig)) if (!have.Contains(t)) return false;
            return true;
        }

        // Both sets as one, in the fixed order, so the same set is always the same string.
        internal static string Union(string a, string b)
        {
            if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b)) return "";
            List<string> all = Split(a);
            foreach (string t in Split(b)) if (!all.Contains(t)) all.Add(t);
            return Normalize(string.Join("+", all.ToArray()));
        }

        // Known tokens only, each once, worst first.
        internal static string Normalize(string sig)
        {
            List<string> have = Split(sig), parts = new List<string>();
            foreach (string t in Tokens) if (have.Contains(t)) parts.Add(t);
            return string.Join("+", parts.ToArray());
        }

        private static List<string> Split(string sig)
        {
            List<string> l = new List<string>();
            if (string.IsNullOrEmpty(sig)) return l;
            foreach (string t in sig.Split('+')) if (t.Length > 0 && !l.Contains(t)) l.Add(t);
            return l;
        }

        // ---------- words ----------

        // "C: (Micron 2450 NVMe 256GB)", as the notifications name a disk (see Notifier.SensorName).
        internal static string Name(DiskHealthReading r)
        {
            string label = r.Label ?? "";
            if (!string.IsNullOrEmpty(r.Model) && r.Model != label) return label + " (" + r.Model + ")";
            return label;
        }

        // Number and unit joined by a no-break space, as in the notifications.
        internal static string Pct(int v) { return v.ToString(CultureInfo.InvariantCulture) + "\u00A0%"; }

        // Bytes written in the maker's decimal units, which is how endurance is rated ("150 TBW"): 51.7 TB.
        internal static string Bytes(double b)
        {
            if (b >= 1e15) return (b / 1e12).ToString("0", CultureInfo.InvariantCulture) + "\u00A0TB";
            if (b >= 1e12) return (b / 1e12).ToString("0.0", CultureInfo.InvariantCulture) + "\u00A0TB";
            return (b / 1e9).ToString("0", CultureInfo.InvariantCulture) + "\u00A0GB";
        }

        // Grouped by threes with a no-break space, the same in every language: "3 210 h". A comma or a dot
        // there would read as a decimal point in half the languages LoadView speaks.
        internal static string Count(long n)
        {
            string s = n.ToString(CultureInfo.InvariantCulture);
            if (s.Length <= 4) return s;   // 2024 h reads fine
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (i > 0 && (s.Length - i) % 3 == 0) sb.Append('\u00A0');
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        internal static string HoursText(long h) { return Count(h) + "\u00A0h"; }

        // The short word for the one problem the line has room for.
        private static string Short(DiskIssue i, DiskHealthReading r, long added)
        {
            switch (i)
            {
                case DiskIssue.ReadOnly: return Lang.T("read-only");
                case DiskIssue.Failing: return Lang.T("failure predicted");
                case DiskIssue.Degraded: return Lang.T("reliability degraded");
                case DiskIssue.BackupFailed: return Lang.T("power-loss protection failed");
                case DiskIssue.Critical: return Lang.T("critical warning");
                case DiskIssue.Spare: return Lang.F("spare {0}", Pct(Math.Max(0, r.Spare)));
                case DiskIssue.Errors:
                    return Lang.F(r.Nvme ? "media errors +{0}" : "uncorrectable errors +{0}", Count(added));
            }
            return Lang.F("wear {0}", Pct(r.Wear));
        }

        // The same, as part of a sentence, for the notification and the hover text.
        private static string Long(DiskIssue i, DiskHealthReading r)
        {
            switch (i)
            {
                case DiskIssue.ReadOnly: return Lang.T("the drive has switched itself to read-only");
                case DiskIssue.Failing: return Lang.T("the drive predicts its own failure (SMART)");
                case DiskIssue.Degraded: return Lang.T("the drive reports degraded reliability");
                case DiskIssue.BackupFailed: return Lang.T("the drive's power-loss protection has failed");
                case DiskIssue.Critical: return Lang.F("the drive reports a critical warning (code {0})",
                    "0x" + Math.Max(0, r.Critical).ToString("X2", CultureInfo.InvariantCulture));
                case DiskIssue.Spare: return Lang.F("only {0} of its spare blocks left; the drive's own limit is {1}",
                    Pct(Math.Max(0, r.Spare)), Pct(Math.Max(0, r.SpareMin)));
            }
            return Lang.F("{0} of its rated endurance used", Pct(r.Wear));
        }

        private static List<DiskIssue> Listed(DiskIssue issues)
        {
            List<DiskIssue> l = new List<DiskIssue>();
            foreach (DiskIssue i in Severity)
                if ((issues & i) != 0 && i != DiskIssue.Errors && !(i == DiskIssue.Worn && (issues & DiskIssue.WornOut) != 0))
                    l.Add(i);
            return l;
        }

        // "Drive health": what the drive says is wrong, and what to do about it - only wear: plan a
        // replacement; anything else: back up now. A drive in real trouble reports several things at once;
        // when the sentences would not fit in a balloon, the short words do, and failing that the letter
        // stands in for the model.
        internal static string WarningText(DiskHealthReading r)
        {
            DiskIssue issues = Issues(r);
            List<string> full = new List<string>(), brief = new List<string>();
            foreach (DiskIssue i in Listed(issues)) { full.Add(Long(i, r)); brief.Add(Short(i, r, 0)); }
            bool wearOnly = (issues & ~(DiskIssue.Worn | DiskIssue.WornOut)) == DiskIssue.None;
            string tail = " " + Lang.T(wearOnly ? "Plan a replacement, and keep a backup." : "Back up what matters now.");
            string text = Lang.F("{0}: {1}.", Name(r), string.Join("; ", full.ToArray())) + tail;
            if (text.Length > AlertEngine.MaxText)
                text = Lang.F("{0}: {1}.", Name(r), string.Join(", ", brief.ToArray())) + tail;
            if (text.Length > AlertEngine.MaxText)
                text = Lang.F("{0}: {1}.", r.Label ?? "", string.Join(", ", brief.ToArray())) + tail;
            return text;
        }

        internal static string ErrorsText(DiskHealthReading r, long was)
        {
            return Lang.F(r.Nvme ? "{0}: media errors rose to {1} (from {2}). Back up what matters now."
                                 : "{0}: uncorrectable errors rose to {1} (from {2}). Back up what matters now.",
                Name(r), Count(r.Errors), Count(was));
        }

        // The line under DRIVES and its hover text. added > 0: the error count rose within the last week
        // (see DiskHealthMemory.Added).
        internal static DiskHealthLine Line(DiskHealthReading r, long added)
        {
            DiskIssue issues = Issues(r);
            if (added > 0) issues |= DiskIssue.Errors;
            DiskHealthLine line = new DiskHealthLine();
            line.Id = r.Id;
            line.Level = LevelOf(issues);
            string status;
            List<string> details;
            Parts(r, issues, added, out status, out details);
            line.Left = (r.Label ?? "") + "  " + status;
            List<string> right = new List<string>();
            for (int n = details.Count; n > 0; n--) right.Add(string.Join("  ·  ", details.GetRange(0, n).ToArray()));
            line.Right = right.ToArray();
            line.Tip = Tip(r, issues, added);
            return line;
        }

        // The same figures in one run of text, for the Settings page: "wear 22 %, 51.8 TB written, 10 580 h".
        internal static string Summary(DiskHealthReading r, long added)
        {
            DiskIssue issues = Issues(r);
            if (added > 0) issues |= DiskIssue.Errors;
            string status;
            List<string> details;
            Parts(r, issues, added, out status, out details);
            details.Insert(0, status);
            details.RemoveAll(delegate(string s) { return s.Length == 0; });
            return string.Join(", ", details.ToArray());
        }

        // What leads (the worst problem, or the wear, or else the first figure) and what follows it.
        private static void Parts(DiskHealthReading r, DiskIssue issues, long added, out string status, out List<string> details)
        {
            status = null;
            foreach (DiskIssue i in Severity) if ((issues & i) != 0) { status = Short(i, r, added); break; }
            if (status == null && r.Wear >= 0) status = Lang.F("wear {0}", Pct(r.Wear));
            details = new List<string>();
            if (r.Written >= 0) details.Add(Lang.F("{0} written", Bytes(r.Written)));
            if (r.Hours >= 0) details.Add(HoursText(r.Hours));
            if (status == null && details.Count > 0) { status = details[0]; details.RemoveAt(0); }
            if (status == null) status = "";
        }

        // Everything the drive said, one fact a line.
        internal static string Tip(DiskHealthReading r, DiskIssue issues, long added)
        {
            List<string> l = new List<string>();
            l.Add(string.IsNullOrEmpty(r.Model) ? (r.Label ?? "") : r.Model + "  (" + r.Label + ")");
            if (r.Wear >= 0) l.Add(Lang.F("Wear: {0} of the rated endurance", Pct(r.Wear)));
            if (r.Spare >= 0)
                l.Add(r.SpareMin > 0 ? Lang.F("Spare blocks: {0} (the drive warns below {1})", Pct(r.Spare), Pct(r.SpareMin))
                                     : Lang.F("Spare blocks: {0}", Pct(r.Spare)));
            if (r.Written >= 0 && r.ReadBytes >= 0)
                l.Add(Lang.F("Written: {0}   Read: {1}", Bytes(r.Written), Bytes(r.ReadBytes)));
            else if (r.Written >= 0) l.Add(Lang.F("Written: {0}", Bytes(r.Written)));
            if (r.Hours >= 0) l.Add(Lang.F("Power-on time: {0}", HoursText(r.Hours)));
            if (r.UnsafeShutdowns >= 0) l.Add(Lang.F("Unsafe shutdowns: {0}", Count(r.UnsafeShutdowns)));
            if (r.Errors >= 0)
            {
                string e = Lang.F(r.Nvme ? "Media errors: {0}" : "Uncorrectable errors: {0}", Count(r.Errors));
                if (added > 0) e += "  " + Lang.F("(+{0} recently)", Count(added));
                l.Add(e);
            }
            if (r.Critical > 0 && (r.Critical & 0x02) != 0)
                l.Add(Lang.T("At the last reading the drive was hotter than its own limit."));
            List<DiskIssue> listed = Listed(issues);
            if (listed.Count == 0 && (issues & DiskIssue.Errors) == 0) l.Add(Lang.T("The drive reports no problems."));
            foreach (DiskIssue i in listed) l.Add(Lang.F("Warning: {0}", Long(i, r)));
            l.Add(Lang.T(r.Asleep ? "The disk has spun down: these are its figures from before it did."
                                  : "Read from the drive at start, then every 15 minutes."));
            return string.Join("\n", l.ToArray());
        }

        // ---------- bytes ----------

        private static double U128(byte[] b, int at)
        {
            return U64(b, at) + U64(b, at + 8) * 18446744073709551616.0;
        }

        // A 128-bit counter as a count; one past what a long holds is not a real count anyway.
        private static long Counter(byte[] b, int at)
        {
            ulong lo = U64(b, at), hi = U64(b, at + 8);
            return hi != 0 || lo > long.MaxValue ? long.MaxValue : (long)lo;
        }

        private static ulong U64(byte[] b, int at)
        {
            return ReadUInt(b, at) | ((ulong)ReadUInt(b, at + 4) << 32);
        }

        private static uint ReadUInt(byte[] b, int at)
        {
            return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        }

        private static void WriteInt(byte[] b, int at, int v)
        {
            b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16); b[at + 3] = (byte)(v >> 24);
        }
    }

    // What LoadView last saw of each drive's error count and what it has told about the drive, kept in
    // %APPDATA%\LoadView\diskhealth.ini so that starting LoadView again is not news: a worn drive stays worn,
    // and a notification at every logon would only teach the user to ignore it. A small text file of its
    // own rather than settings.ini, which is preferences (and defaults.ini, which travels to other PCs).
    // Written only when something in it changes - in practice, almost never.
    //
    // UI thread only: the overlay feeds it readings, the notification rules read and update it.
    internal sealed class DiskHealthMemory
    {
        private sealed class Entry
        {
            public long Seen = -1;                      // the error count at the last reading
            public long Base = -1;                      // ...before the latest rise
            public long Told = -1;                      // ...when the New drive errors rule last told it
            public DateTime RoseUtc = DateTime.MinValue;
            public string Warned = "";                  // the problems told (DiskHealth.Signature)
        }

        private readonly string _path;   // null: kept in memory only
        private readonly Dictionary<string, Entry> _byId = new Dictionary<string, Entry>(StringComparer.Ordinal);

        public DiskHealthMemory(string path)
        {
            _path = path;
            Load();
        }

        public static DiskHealthMemory ForUser()
        {
            if (PathForTest != null) return new DiskHealthMemory(PathForTest);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LoadView");
            return new DiskHealthMemory(Path.Combine(dir, "diskhealth.ini"));
        }

        // Set by the test harness before anything builds an overlay, so that no test ever touches the
        // user's own file.
        internal static string PathForTest;

        // A new reading of every drive. watched: the New drive errors rule is on, so a rise waits to be told;
        // off, what has been told follows what is seen, so switching the rule on later does not report old
        // news. The first sight of a drive is never news either: errors it had before are history.
        public void Observe(DiskHealthReading[] all, DateTime nowUtc, bool watched)
        {
            if (all == null) return;
            bool changed = false;
            foreach (DiskHealthReading r in all)
            {
                if (r == null || r.Errors < 0 || string.IsNullOrEmpty(r.Id)) continue;
                Entry e = Get(r.Id);
                if (e.Seen < 0)
                {
                    e.Seen = e.Base = e.Told = r.Errors;
                    changed = true;
                    continue;
                }
                if (r.Errors > e.Seen)
                {
                    // A rise after a quiet week starts a new episode: "+N" counts from before it.
                    if (e.RoseUtc == DateTime.MinValue || (nowUtc - e.RoseUtc).TotalDays >= DiskHealth.ErrorsFreshDays
                        || nowUtc < e.RoseUtc)
                        e.Base = e.Seen;
                    e.RoseUtc = nowUtc;
                    e.Seen = r.Errors;
                    changed = true;
                }
                else if (r.Errors < e.Seen)
                {
                    // A count that went back: the drive was reset or replaced by one with the same serial.
                    e.Seen = e.Base = r.Errors;
                    if (e.Told > r.Errors) e.Told = r.Errors;
                    e.RoseUtc = DateTime.MinValue;
                    changed = true;
                }
                if (!watched && e.Told != e.Seen) { e.Told = e.Seen; changed = true; }
            }
            if (changed) Save();
        }

        // How many errors the drive has added in its latest rise, while that was less than a week ago.
        public long Added(string id, DateTime nowUtc)
        {
            Entry e;
            if (id == null || !_byId.TryGetValue(id, out e) || e.RoseUtc == DateTime.MinValue) return 0;
            double days = (nowUtc - e.RoseUtc).TotalDays;
            if (days < 0 || days >= DiskHealth.ErrorsFreshDays) return 0;
            return Math.Max(0, e.Seen - e.Base);
        }

        public long Told(string id)
        {
            Entry e;
            return id != null && _byId.TryGetValue(id, out e) ? e.Told : -1;
        }

        public void SetTold(string id, long count)
        {
            Entry e = Get(id);
            if (e.Told == count) return;
            e.Told = count;
            Save();
        }

        public string Warned(string id)
        {
            Entry e;
            return id != null && _byId.TryGetValue(id, out e) ? e.Warned : "";
        }

        public void SetWarned(string id, string sig)
        {
            Entry e = Get(id);
            sig = sig ?? "";
            if (e.Warned == sig) return;
            e.Warned = sig;
            Save();
        }

        private Entry Get(string id)
        {
            Entry e;
            if (!_byId.TryGetValue(id, out e)) { e = new Entry(); _byId[id] = e; }
            return e;
        }

        // One line a drive: "disk:<serial>=seen;base;told;rose;warned". Anything unreadable is skipped.
        private void Load()
        {
            if (_path == null) return;
            try
            {
                if (!File.Exists(_path)) return;
                foreach (string line in File.ReadAllLines(_path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    string[] f = line.Substring(eq + 1).Split(';');
                    if (f.Length < 5) continue;
                    // A count that does not read takes the whole line with it: half an entry could turn
                    // old errors into news.
                    Entry e = new Entry();
                    if (!long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Seen)
                        || !long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Base)
                        || !long.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Told))
                        continue;
                    DateTime t;
                    if (DateTime.TryParseExact(f[3], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                        e.RoseUtc = DateTime.SpecifyKind(t, DateTimeKind.Utc);
                    e.Warned = DiskHealth.Normalize(f[4].Trim());
                    _byId[line.Substring(0, eq).Trim()] = e;
                }
            }
            catch (Exception ex) { Log.Write("drive health memory", ex); }
        }

        private void Save()
        {
            if (_path == null) return;
            try
            {
                List<string> l = new List<string>();
                l.Add("# LoadView: each drive's error count as last seen and what has been told about it, so that a "
                    + "restart is not news. Safe to delete.");
                foreach (KeyValuePair<string, Entry> p in _byId)
                {
                    Entry e = p.Value;
                    l.Add(p.Key + "=" + e.Seen.ToString(CultureInfo.InvariantCulture) + ";"
                        + e.Base.ToString(CultureInfo.InvariantCulture) + ";"
                        + e.Told.ToString(CultureInfo.InvariantCulture) + ";"
                        + (e.RoseUtc == DateTime.MinValue ? "" : e.RoseUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
                        + ";" + e.Warned);
                }
                string dir = Path.GetDirectoryName(_path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                // Whole or not at all: a crash or a full disk halfway through leaves the old file, not a
                // truncated one that would make old errors news again.
                string tmp = _path + ".tmp";
                File.WriteAllLines(tmp, l.ToArray());
                if (!File.Exists(_path)) File.Move(tmp, _path);
                else
                {
                    try { File.Replace(tmp, _path, null); }
                    catch (Exception) { File.Copy(tmp, _path, true); File.Delete(tmp); }   // a volume that cannot
                }
            }
            catch (Exception ex) { Log.Write("drive health memory", ex); }
        }
    }
}
