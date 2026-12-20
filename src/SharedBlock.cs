using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LoadView
{
    // One reading handed from the SYSTEM helper to the overlay through a named block of shared memory.
    //
    // Up to 3.4.0 these were small files in C:\ProgramData\LoadView\out, replaced atomically on every
    // publish. Measured in 3.5.0 on a machine with endpoint security: each publish cost ~170 file-system
    // operations, every one of them inspected by the security software's filter drivers, so the helper
    // spent about a tenth of a CPU core (9.5 %) just on handing over a temperature, and as much again for
    // TOP NET. Memory involves no file system and no filters: a publish is a copy.
    //
    // Who may do what:
    //   * create: only a process holding SeCreateGlobalPrivilege may create a section in Global\ -
    //     administrators (elevated), services and SYSTEM. A standard user cannot, so nobody without
    //     those rights can put a block of their own under this name before the helper does.
    //   * write: SYSTEM only (the DACL below).
    //   * read: signed-in (INTERACTIVE) users and administrators.
    //
    // A reader must never see half a write, and the writer must never wait for a reader. A sequence
    // number does both (a seqlock): it is odd while a write is in progress, and a reader keeps a copy
    // only if the number was even and unchanged across its copy.
    //
    //   [0]  sequence (Int64)   [8]  written at, UTC ticks (Int64)   [16] length (Int32)   [32] UTF-8 text
    internal sealed class SharedBlock : IDisposable
    {
        public const int Size = 64 * 1024;
        private const int Header = 32;
        public const int MaxText = Size - Header;

        // Global\ in the app; the tests use Local\, which needs no privilege.
        internal static string Prefix = "Global\\";

        private const string Sddl = "D:P(A;;GA;;;SY)(A;;GR;;;BA)(A;;GR;;;IU)";

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileMappingW")]
        private static extern IntPtr CreateFileMapping(IntPtr file, ref SecurityAttributes sa, uint protect,
            uint sizeHigh, uint sizeLow, string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenFileMappingW")]
        private static extern IntPtr OpenFileMapping(uint access, bool inherit, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offHigh, uint offLow, UIntPtr bytes);
        [DllImport("kernel32.dll")]
        private static extern bool UnmapViewOfFile(IntPtr view);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true,
            EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW")]
        private static extern bool SddlToSd(string sddl, uint revision, out IntPtr sd, IntPtr size);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr p);

        private const uint PageReadWrite = 0x04;
        private const uint MapWrite = 0x02, MapRead = 0x04;

        private IntPtr _mapping, _view;
        private readonly bool _writer;

        private SharedBlock(IntPtr mapping, IntPtr view, bool writer)
        {
            _mapping = mapping; _view = view; _writer = writer;
        }

        // The helper's side. Null, with the Win32 error, when it cannot: then the reading is simply not
        // published, as when a file write failed.
        public static SharedBlock Create(string name, out int error)
        {
            error = 0;
            IntPtr sd;
            if (!SddlToSd(Sddl, 1, out sd, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return null; }
            try
            {
                SecurityAttributes sa;
                sa.Length = Marshal.SizeOf(typeof(SecurityAttributes));
                sa.Descriptor = sd;
                sa.Inherit = 0;
                // An existing block of this name is the one an earlier helper made, still held open by
                // the overlay; carrying on in it keeps the overlay's view valid.
                IntPtr m = CreateFileMapping(new IntPtr(-1), ref sa, PageReadWrite, 0, Size, Prefix + name);
                if (m == IntPtr.Zero) { error = Marshal.GetLastWin32Error(); return null; }
                IntPtr v = MapViewOfFile(m, MapWrite, 0, 0, new UIntPtr((uint)Size));
                if (v == IntPtr.Zero) { error = Marshal.GetLastWin32Error(); CloseHandle(m); return null; }
                return new SharedBlock(m, v, true);
            }
            finally { LocalFree(sd); }
        }

        // The overlay's side. Null while the helper has not made it yet.
        public static SharedBlock Open(string name)
        {
            IntPtr m = OpenFileMapping(MapRead, false, Prefix + name);
            if (m == IntPtr.Zero) return null;
            IntPtr v = MapViewOfFile(m, MapRead, 0, 0, new UIntPtr((uint)Size));
            if (v == IntPtr.Zero) { CloseHandle(m); return null; }
            return new SharedBlock(m, v, false);
        }

        // False when the text does not fit (nothing is written then).
        public bool Write(string text)
        {
            if (!_writer || _view == IntPtr.Zero) return false;
            byte[] b = Encoding.UTF8.GetBytes(text ?? "");
            if (b.Length > MaxText) return false;
            long seq = Marshal.ReadInt64(_view, 0);
            if ((seq & 1) != 0) seq++;                  // a writer that died mid-write: start clean
            Marshal.WriteInt64(_view, 0, seq + 1);      // odd: being written
            Thread.MemoryBarrier();
            Marshal.WriteInt64(_view, 8, DateTime.UtcNow.Ticks);
            Marshal.WriteInt32(_view, 16, b.Length);
            Marshal.Copy(b, 0, new IntPtr(_view.ToInt64() + Header), b.Length);
            Thread.MemoryBarrier();
            Marshal.WriteInt64(_view, 0, seq + 2);      // even: done
            return true;
        }

        // The latest text and when it was written; null (and MinValue) when there is none yet or no
        // consistent copy could be had.
        public string Read(out DateTime whenUtc)
        {
            whenUtc = DateTime.MinValue;
            if (_view == IntPtr.Zero) return null;
            for (int attempt = 0; attempt < 50; attempt++)
            {
                long s1 = Marshal.ReadInt64(_view, 0);
                if ((s1 & 1) != 0) { Thread.Sleep(0); continue; }
                Thread.MemoryBarrier();
                long ticks = Marshal.ReadInt64(_view, 8);
                int len = Marshal.ReadInt32(_view, 16);
                byte[] b = null;
                if (len >= 0 && len <= MaxText)
                {
                    b = new byte[len];
                    Marshal.Copy(new IntPtr(_view.ToInt64() + Header), b, 0, len);
                }
                Thread.MemoryBarrier();
                if (Marshal.ReadInt64(_view, 0) != s1) continue;   // written meanwhile: once more

                if (s1 == 0 || b == null || ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return null;
                whenUtc = new DateTime(ticks, DateTimeKind.Utc);
                return Encoding.UTF8.GetString(b);
            }
            return null;
        }

        public void Dispose()
        {
            if (_view != IntPtr.Zero) { UnmapViewOfFile(_view); _view = IntPtr.Zero; }
            if (_mapping != IntPtr.Zero) { CloseHandle(_mapping); _mapping = IntPtr.Zero; }
        }
    }
}
