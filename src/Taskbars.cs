using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LoadView
{
    // One taskbar as it is now, and the display it is on.
    internal sealed class TaskbarInfo
    {
        public IntPtr Handle;
        public bool Main;            // Shell_TrayWnd, the one with the notification area
        public Rectangle Bounds;     // the taskbar
        public Rectangle Monitor;    // its display
        public string Path = "";     // the monitor's device path: stays the same across restarts and
                                     // renumbering while it is plugged into the same port
        public string Name = "";     // the monitor's own name ("DELL U2723QE"), if it gives one
        public bool BuiltIn;         // a laptop's own screen
    }

    // The taskbars Windows has: the main one, and one per other display when "Show my taskbar on all
    // displays" is on (Shell_SecondaryTrayWnd; those have a clock at their end but no notification area).
    internal static class Taskbars
    {
        // Main first, then the others left to right, top to bottom. Empty while Explorer is not running.
        public static List<TaskbarInfo> Find()
        {
            List<TaskbarInfo> list = new List<TaskbarInfo>();
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main == IntPtr.Zero) return list;
            Dictionary<string, MonitorName> names = Monitors();
            list.Add(Describe(main, true, names));
            List<TaskbarInfo> more = new List<TaskbarInfo>();
            IntPtr prev = IntPtr.Zero;
            for (int guard = 0; guard < 32; guard++)
            {
                IntPtr h = FindWindowEx(IntPtr.Zero, prev, "Shell_SecondaryTrayWnd", null);
                if (h == IntPtr.Zero) break;
                more.Add(Describe(h, false, names));
                prev = h;
            }
            more.Sort(delegate(TaskbarInfo a, TaskbarInfo b)
            {
                int c = a.Monitor.Left.CompareTo(b.Monitor.Left);
                return c != 0 ? c : a.Monitor.Top.CompareTo(b.Monitor.Top);
            });
            list.AddRange(more);
            return list;
        }

        // A cheap fingerprint of the taskbars - which windows, on which display, how big - so Find, which
        // asks the display driver for device paths and names, only runs again when something actually
        // changed: a display added, removed or moved, a resolution or scaling change, Explorer restarted,
        // the setting for taskbars on all displays switched. Not where a taskbar is on its display: an
        // auto-hidden one slides in and out, and that changes none of the above.
        public static long Key()
        {
            long k = 17;
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            k = Mix(k, main);
            IntPtr prev = IntPtr.Zero;
            for (int guard = 0; guard < 32; guard++)
            {
                IntPtr h = FindWindowEx(IntPtr.Zero, prev, "Shell_SecondaryTrayWnd", null);
                if (h == IntPtr.Zero) break;
                k = Mix(k, h);
                prev = h;
            }
            return k;
        }

        private static long Mix(long k, IntPtr h)
        {
            k = k * 31 + h.ToInt64();
            RECT r;
            if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return k;
            k = (k * 31 + (r.R - r.L)) * 31 + (r.B - r.T);
            IntPtr mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            MONITORINFOEX mi = new MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            k = k * 31 + mon.ToInt64();
            if (GetMonitorInfo(mon, ref mi))
                k = (((k * 31 + mi.rcMonitor.L) * 31 + mi.rcMonitor.T) * 31 + mi.rcMonitor.R) * 31 + mi.rcMonitor.B;
            return k;
        }

        private static TaskbarInfo Describe(IntPtr h, bool main, Dictionary<string, MonitorName> names)
        {
            TaskbarInfo t = new TaskbarInfo();
            t.Handle = h;
            t.Main = main;
            RECT r;
            if (GetWindowRect(h, out r)) t.Bounds = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            MONITORINFOEX mi = new MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            if (GetMonitorInfo(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST), ref mi))
            {
                t.Monitor = Rectangle.FromLTRB(mi.rcMonitor.L, mi.rcMonitor.T, mi.rcMonitor.R, mi.rcMonitor.B);
                t.Path = MonitorPath(mi.szDevice);
                MonitorName m;
                if (t.Path.Length > 0 && names.TryGetValue(t.Path.ToLowerInvariant(), out m))
                {
                    t.Name = m.Name;
                    t.BuiltIn = m.BuiltIn;
                }
            }
            return t;
        }

        // What the display configuration says about each active monitor, by its device path: the name
        // it gives itself (from its EDID) and whether it is a laptop's own screen. Windows' own numbers
        // are not used: the Settings app numbers displays differently from the \\.\DISPLAYn names, so a
        // number would only mislead.
        private sealed class MonitorName { public string Name = ""; public bool BuiltIn; }

        private static Dictionary<string, MonitorName> Monitors()
        {
            Dictionary<string, MonitorName> map = new Dictionary<string, MonitorName>();
            IntPtr paths = IntPtr.Zero, modes = IntPtr.Zero, name = IntPtr.Zero;
            try
            {
                uint np, nm;
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0 || np == 0 || np > 64 || nm > 256) return map;
                paths = Marshal.AllocHGlobal((int)np * PathSize);
                modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * ModeSize);
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return map;
                name = Marshal.AllocHGlobal(TargetNameSize);
                for (int i = 0; i < np; i++)
                {
                    // DISPLAYCONFIG_PATH_INFO: the target's adapter LUID and id follow the 20-byte source part.
                    IntPtr path = new IntPtr(paths.ToInt64() + i * PathSize);
                    for (int b = 0; b < TargetNameSize; b += 4) Marshal.WriteInt32(name, b, 0);
                    Marshal.WriteInt32(name, 0, DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME);
                    Marshal.WriteInt32(name, 4, TargetNameSize);
                    Marshal.WriteInt64(name, 8, Marshal.ReadInt64(path, 20));    // adapterId
                    Marshal.WriteInt32(name, 16, Marshal.ReadInt32(path, 28));   // id
                    if (DisplayConfigGetDeviceInfo(name) != 0) continue;
                    // DISPLAYCONFIG_TARGET_DEVICE_NAME: outputTechnology at 24, the friendly name (64
                    // characters) at 36, the device path (128) at 164.
                    MonitorName m = new MonitorName();
                    int tech = Marshal.ReadInt32(name, 24);
                    m.BuiltIn = tech == OUTPUT_INTERNAL || tech == OUTPUT_LVDS || tech == OUTPUT_DP_EMBEDDED || tech == OUTPUT_UDI_EMBEDDED;
                    m.Name = (Marshal.PtrToStringUni(new IntPtr(name.ToInt64() + 36)) ?? "").Trim();
                    string dev = Marshal.PtrToStringUni(new IntPtr(name.ToInt64() + 164)) ?? "";
                    if (dev.Length > 0) map[dev.ToLowerInvariant()] = m;
                }
            }
            catch (Exception ex) { Log.Write("taskbar displays: names", ex); }
            finally
            {
                if (paths != IntPtr.Zero) Marshal.FreeHGlobal(paths);
                if (modes != IntPtr.Zero) Marshal.FreeHGlobal(modes);
                if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
            }
            return map;
        }

        // The device path of the (first active) monitor on that output, e.g.
        // \\?\DISPLAY#DELA107#4&1aacac5a&1&UID4145#{e6f07b5f-...}: the model code and the port it is on.
        private static string MonitorPath(string device)
        {
            if (string.IsNullOrEmpty(device)) return "";
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    if (!EnumDisplayDevices(device, i, ref dd, EDD_GET_DEVICE_INTERFACE_NAME)) break;
                    if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0 && !string.IsNullOrEmpty(dd.DeviceID)) return dd.DeviceID;
                }
            }
            catch (Exception ex) { Log.Write("taskbar displays", ex); }
            return "";
        }

        // "DELL U2723QE · above", "Built-in display · above", "1920×1080 · on the left": the monitor's own
        // name - or, without one, its resolution - and where it is from the main display: what tells two
        // monitors apart at a glance. A name longer than a list can show (only a driver's own can be; the
        // monitor's own has 13 characters at most) is cut short.
        public static string Label(TaskbarInfo t, TaskbarInfo main)
        {
            string name = t.Name ?? "";
            if (name.Length > 16) name = name.Substring(0, 15).TrimEnd() + "…";
            if (t.BuiltIn) name = Lang.T("Built-in display");
            string s = name.Length > 0 ? name : Resolution(t.Monitor);
            string where = main != null ? Direction(t.Monitor, main.Monitor) : null;
            return where != null ? s + " · " + Lang.T(where) : s;
        }

        public static string Resolution(Rectangle r)
        {
            return r.Width.ToString(CultureInfo.InvariantCulture) + "×" + r.Height.ToString(CultureInfo.InvariantCulture);
        }

        // English: which side of the main display it is on, by the larger of the two offsets.
        internal static string Direction(Rectangle r, Rectangle main)
        {
            if (r == main || main.IsEmpty) return null;
            long dx = ((long)r.Left + r.Right) - ((long)main.Left + main.Right);
            long dy = ((long)r.Top + r.Bottom) - ((long)main.Top + main.Bottom);
            if (dx == 0 && dy == 0) return null;
            if (Math.Abs(dy) > Math.Abs(dx)) return dy < 0 ? "above" : "below";
            return dx < 0 ? "on the left" : "on the right";
        }

        // ---- interop ----

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint QDC_ONLY_ACTIVE_PATHS = 2;
        private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
        // DISPLAYCONFIG_OUTPUT_TECHNOLOGY values that mean a laptop's own panel.
        private const int OUTPUT_INTERNAL = unchecked((int)0x80000000), OUTPUT_LVDS = 6, OUTPUT_DP_EMBEDDED = 11, OUTPUT_UDI_EMBEDDED = 13;
        private const int PathSize = 72, ModeSize = 64, TargetNameSize = 420;   // the structures' sizes
        private const int EDD_GET_DEVICE_INTERFACE_NAME = 1;
        private const int DISPLAY_DEVICE_ACTIVE = 1;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX mi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, int index, ref DISPLAY_DEVICE dd, int flags);
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, IntPtr pathArray, ref uint modes, IntPtr modeArray, IntPtr topology);
        [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(IntPtr packet);
    }

    // Settings > Taskbar > Which display: the main taskbar, every taskbar, or the one on a particular display.
    // Immutable, so Settings.Clone can share it.
    //
    // A particular display is remembered by its monitor's device path and, in case that changes (the
    // same monitor on another port or dock), by where it was. If neither turns up, the meter goes on the
    // main taskbar and the Settings page says so; the choice is kept for when the display is back.
    internal sealed class MeterDisplay
    {
        public static readonly MeterDisplay Main = new MeterDisplay(true, false, "", Rectangle.Empty);
        public static readonly MeterDisplay All = new MeterDisplay(false, true, "", Rectangle.Empty);

        public readonly bool IsMain, IsAll;
        public readonly string Path;
        public readonly Rectangle Bounds;

        private MeterDisplay(bool main, bool all, string path, Rectangle bounds)
        {
            IsMain = main; IsAll = all; Path = path ?? ""; Bounds = bounds;
        }

        public bool IsOne { get { return !IsMain && !IsAll; } }

        public static MeterDisplay Of(TaskbarInfo t) { return new MeterDisplay(false, false, t.Path, t.Monitor); }

        // The taskbar this choice means right now: null when a particular display is not there.
        public TaskbarInfo Pick(List<TaskbarInfo> bars)
        {
            if (bars == null || bars.Count == 0) return null;
            if (!IsOne) return bars[0];
            if (Path.Length > 0)
                foreach (TaskbarInfo t in bars) if (string.Equals(t.Path, Path, StringComparison.OrdinalIgnoreCase)) return t;
            if (!Bounds.IsEmpty)
                foreach (TaskbarInfo t in bars) if (t.Monitor == Bounds) return t;
            return null;
        }

        public bool SameAs(MeterDisplay o)
        {
            return o != null && IsMain == o.IsMain && IsAll == o.IsAll
                && string.Equals(Path, o.Path, StringComparison.OrdinalIgnoreCase) && Bounds == o.Bounds;
        }

        // settings.ini: "main", "all", or "<device path>@x,y,width,height".
        public string Save()
        {
            if (IsMain) return "main";
            if (IsAll) return "all";
            return Path + "@" + string.Join(",", new string[] { I(Bounds.X), I(Bounds.Y), I(Bounds.Width), I(Bounds.Height) });
        }

        private static string I(int v) { return v.ToString(CultureInfo.InvariantCulture); }

        public static MeterDisplay Parse(string s)
        {
            string v = (s ?? "").Trim();
            if (v.Length == 0 || v.Equals("main", StringComparison.OrdinalIgnoreCase)) return Main;
            if (v.Equals("all", StringComparison.OrdinalIgnoreCase)) return All;
            int at = v.LastIndexOf('@');
            if (at < 0) return Main;
            string[] p = v.Substring(at + 1).Split(',');
            int x, y, w, h;
            Rectangle b = Rectangle.Empty;
            if (p.Length == 4 && int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
                && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y)
                && int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out w)
                && int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out h)
                && w > 0 && h > 0)
                b = new Rectangle(x, y, w, h);
            string path = v.Substring(0, at).Trim();
            if (path.Length == 0 && b.IsEmpty) return Main;
            return new MeterDisplay(false, false, path, b);
        }
    }
}
