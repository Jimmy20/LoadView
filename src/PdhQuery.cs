using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LoadView
{
    // One sampled instance of a wildcard counter (e.g. a NIC, or a GPU engine instance).
    internal struct NamedValue
    {
        public string Name;
        public double Value;
    }

    // One answer of PdhGetFormattedCounterArray copied as PDH laid it out (see PdhQuery.ReadRaw), reused
    // from tick to tick: Count items of ItemChars chars each - PDH_FMT_COUNTERVALUE_ITEM_W on x64: the
    // name's pointer, the status with its padding, the value - and after them the names, each ending in
    // a zero. Base is where the answer was, to turn a name's pointer into a place in Chars.
    internal sealed class PdhRaw
    {
        public const int ItemChars = 12;
        private const int ValueAt = 8;

        public char[] Chars = new char[0];
        public int Count;    // items
        public int Length;   // chars of Chars that are the answer
        public long Base;

        // Item i's value, as ReadArray gives it (not a number: 0).
        public double Value(int i)
        {
            double d = BitConverter.Int64BitsToDouble(Long(i * ItemChars + ValueAt));
            return double.IsNaN(d) || double.IsInfinity(d) ? 0 : d;
        }

        // Item i's name pointer, as PDH wrote it.
        public long NamePointer(int i) { return Long(i * ItemChars); }

        // Where item i's name is in Chars, and how long it is: -1 for no name (a null pointer), -2 for a
        // name that is not wholly in the copy (PDH puts them all after the items, but a pointer elsewhere
        // is then read the way ReadArray reads it).
        public int NameStart(int i, out int length)
        {
            length = 0;
            long p = NamePointer(i);
            if (p == 0) return -1;
            long off = p - Base;
            if (off < (long)Count * ItemChars * 2 || off >= (long)Length * 2 || (off & 1) != 0) return -2;
            int start = (int)(off / 2), end = start;
            while (end < Length && Chars[end] != '\0') end++;
            if (end >= Length) return -2;   // no end in the copy
            length = end - start;
            return start;
        }

        private long Long(int at)
        {
            return (long)((ulong)Chars[at] | ((ulong)Chars[at + 1] << 16) | ((ulong)Chars[at + 2] << 32) | ((ulong)Chars[at + 3] << 48));
        }
    }

    // Thin wrapper over the Windows PDH API. It deliberately uses the *English* counter
    // API (PdhAddEnglishCounter), so counter paths work regardless of the OS display
    // language (this machine is Czech). Counters that don't exist on a given machine
    // simply return IntPtr.Zero from AddCounter, so callers can degrade gracefully.
    internal sealed class PdhQuery : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_MORE_DATA = 0x800007D2;
        private const uint ERROR_SUCCESS = 0;
        private const uint PDH_CSTATUS_VALID_DATA = 0, PDH_CSTATUS_NEW_DATA = 1;

        [StructLayout(LayoutKind.Explicit)]
        private struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double doubleValue; // x64 union alignment
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE_ITEM
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string szName;
            public PDH_FMT_COUNTERVALUE FmtValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
        private static extern uint PdhOpenQuery(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
        private static extern uint PdhAddEnglishCounter(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr hQuery);

        [DllImport("pdh.dll")]
        private static extern uint PdhRemoveCounter(IntPtr hCounter);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, IntPtr lpdwType, out PDH_FMT_COUNTERVALUE pValue);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
        private static extern uint PdhGetFormattedCounterArray(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, IntPtr itemBuffer);

        private IntPtr _query;

        // Reused across ticks to avoid per-call allocations (GPU/network are read every second).
        private IntPtr _arrBuf = IntPtr.Zero;
        private int _arrBufSize;
        private int _itemSize = -1;
        private readonly List<NamedValue> _arrList = new List<NamedValue>();

        public PdhQuery()
        {
            // If pdh.dll is missing from System32 while a file of that name sits next to the exe,
            // NativeGuard blocks it: better every metric reads "n/a" than to run someone else's
            // pdh.dll. IsValid already covers that path for every caller.
            if (NativeGuard.Blocked("pdh.dll")) { _query = IntPtr.Zero; return; }
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) != ERROR_SUCCESS)
                _query = IntPtr.Zero;
        }

        public bool IsValid { get { return _query != IntPtr.Zero; } }

        // Returns a counter handle, or IntPtr.Zero if the counter isn't available here.
        public IntPtr AddCounter(string path)
        {
            if (_query == IntPtr.Zero) return IntPtr.Zero;
            IntPtr h;
            if (PdhAddEnglishCounter(_query, path, IntPtr.Zero, out h) != ERROR_SUCCESS)
                return IntPtr.Zero;
            return h;
        }

        // Takes a counter out of the query, so a reading nothing shows stops costing a Collect.
        public void RemoveCounter(IntPtr counter)
        {
            if (_query == IntPtr.Zero || counter == IntPtr.Zero) return;
            PdhRemoveCounter(counter);
        }

        public bool Collect()
        {
            if (_query == IntPtr.Zero) return false;
            return PdhCollectQueryData(_query) == ERROR_SUCCESS;
        }

        public double ReadDouble(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return 0;
            PDH_FMT_COUNTERVALUE val;
            if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, IntPtr.Zero, out val) != ERROR_SUCCESS)
                return 0;
            double d = val.doubleValue;
            if (double.IsNaN(d) || double.IsInfinity(d)) return 0;
            return d;
        }

        // Whether the last ReadArray got an answer. An empty list is otherwise the same whether there
        // was nothing to report or PDH failed, and some callers have to tell "nothing is busy" from
        // "no idea" (see MetricsSampler and the GPU engine counters).
        public bool LastArrayOk { get; private set; }

        // Like ReadDouble, but says when there is no value instead of calling it 0: a rate counter just
        // added has none until its second Collect, and for a clock speed 0 is not a reading.
        public bool TryReadDouble(IntPtr counter, out double value)
        {
            value = 0;
            if (counter == IntPtr.Zero) return false;
            PDH_FMT_COUNTERVALUE val;
            if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, IntPtr.Zero, out val) != ERROR_SUCCESS)
                return false;
            if (val.CStatus != PDH_CSTATUS_VALID_DATA && val.CStatus != PDH_CSTATUS_NEW_DATA) return false;
            double d = val.doubleValue;
            if (double.IsNaN(d) || double.IsInfinity(d)) return false;
            value = d;
            return true;
        }

        // NOTE: returns a reused list backed by a reused buffer to keep GC pressure low.
        // The caller must consume the result before the next ReadArray call (the metrics
        // sampler reads each wildcard counter and aggregates it immediately).
        public List<NamedValue> ReadArray(IntPtr counter)
        {
            _arrList.Clear();
            LastArrayOk = false;
            if (counter == IntPtr.Zero) return _arrList;
            if (_itemSize < 0) _itemSize = Marshal.SizeOf(typeof(PDH_FMT_COUNTERVALUE_ITEM));

            uint size, count;
            if (!Fetch(counter, out size, out count)) return _arrList;
            LastArrayOk = true;

            for (int i = 0; i < count; i++)
            {
                IntPtr p = new IntPtr(_arrBuf.ToInt64() + (long)i * _itemSize);
                PDH_FMT_COUNTERVALUE_ITEM item = (PDH_FMT_COUNTERVALUE_ITEM)Marshal.PtrToStructure(p, typeof(PDH_FMT_COUNTERVALUE_ITEM));
                double d = item.FmtValue.doubleValue;
                if (double.IsNaN(d) || double.IsInfinity(d)) d = 0;

                NamedValue nv;
                nv.Name = item.szName == null ? "" : item.szName;
                nv.Value = d;
                _arrList.Add(nv);
            }
            return _arrList;
        }

        // The formatted array into the reused buffer, grown when PDH asks for more. size: the bytes it
        // filled; count: the items.
        private bool Fetch(IntPtr counter, out uint size, out uint count)
        {
            size = (uint)_arrBufSize;
            uint r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, out count, _arrBuf);
            if (r == PDH_MORE_DATA)
            {
                if (_arrBuf != IntPtr.Zero) Marshal.FreeHGlobal(_arrBuf);
                _arrBuf = Marshal.AllocHGlobal((int)size);
                _arrBufSize = (int)size;
                r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, out count, _arrBuf);
            }
            return r == ERROR_SUCCESS;
        }

        // Whether ReadRaw can be used here: the item layout it reads is x64's, which is all LoadView is
        // built for (build.ps1).
        public bool RawSupported
        {
            get
            {
                if (IntPtr.Size != 8) return false;
                if (_itemSize < 0) _itemSize = Marshal.SizeOf(typeof(PDH_FMT_COUNTERVALUE_ITEM));
                return _itemSize == PdhRaw.ItemChars * 2;
            }
        }

        // Like ReadArray, for a counter with hundreds of instances read every tick (the GPU engines):
        // PDH's whole answer is copied as it is into into - the items, then the names they point at - and
        // the caller reads each name in place, where ReadArray makes a string of every one (~600 of them a
        // second here, the largest source of garbage the overlay had). Sets LastArrayOk like ReadArray;
        // false (and no items) when PDH gave no answer or the layout is not x64's (see RawSupported).
        public bool ReadRaw(IntPtr counter, PdhRaw into)
        {
            into.Count = 0;
            into.Length = 0;
            LastArrayOk = false;
            if (counter == IntPtr.Zero || !RawSupported) return false;

            uint size, count;
            if (!Fetch(counter, out size, out count)) return false;
            LastArrayOk = true;
            // On success PDH sets size to what it used; whatever it says, never past the buffer.
            int bytes = size > 0 && size <= (uint)_arrBufSize ? (int)size : _arrBufSize;
            int chars = bytes / 2;
            int items = (int)Math.Min(count, (uint)(chars / PdhRaw.ItemChars));
            if (into.Chars.Length < chars) into.Chars = new char[chars + chars / 4];
            if (chars > 0) Marshal.Copy(_arrBuf, into.Chars, 0, chars);
            into.Base = _arrBuf.ToInt64();
            into.Count = items;
            into.Length = chars;
            return true;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero)
            {
                PdhCloseQuery(_query);
                _query = IntPtr.Zero;
            }
            if (_arrBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_arrBuf);   // grown in ReadArray; nothing else releases it
                _arrBuf = IntPtr.Zero;
                _arrBufSize = 0;
            }
        }
    }
}
