using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LoadView
{
    // Where the overlay is docked. Off floats; the others hold it against that edge of its monitor.
    internal enum DockSide { Off, Left, Right, Top, Bottom }

    // A dock side, and whether the strip is also reserved (maximized windows stop at it) or the
    // overlay only sits against the edge (windows can still go underneath it).
    internal struct DockChoice
    {
        public DockSide Side;
        public bool Reserve;

        public DockChoice(DockSide side, bool reserve)
        {
            Side = side;
            Reserve = side != DockSide.Off && reserve;
        }

        public static readonly DockChoice None = new DockChoice(DockSide.Off, false);

        // Top and bottom lay the sections side by side instead of stacking them.
        public bool Horizontal { get { return Side == DockSide.Top || Side == DockSide.Bottom; } }

        public bool SameAs(DockChoice o) { return Side == o.Side && Reserve == o.Reserve; }
    }

    // The values are the shell's own ABE_* codes.
    internal enum AppBarEdge { Left = 0, Top = 1, Right = 2, Bottom = 3 }

    // Reserves a strip at an edge of a monitor, the way the taskbar reserves its own: the shell
    // shrinks that monitor's work area, so maximised windows stop at the strip instead of covering
    // it. This is the Windows "application desktop toolbar" protocol (SHAppBarMessage).
    //
    // The overlay docks to any edge: at the left or right it is a full-height column, at the top or
    // bottom it lays its sections side by side in a band as tall as a graph (a tall column reserved
    // across the whole width would leave almost nothing). The taskbar meter's thin strip uses the
    // bottom edge too.
    //
    // The idea comes from the LoadViewPlus fork by Ciberdemon; this is a fresh implementation that
    // fits the rest of the app (content-driven layout, per-display memory, DPI).
    internal sealed class AppBar : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")]
        private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
        private const uint ABM_GETTASKBARPOS = 5, ABM_ACTIVATE = 6, ABM_WINDOWPOSCHANGED = 9;

        // Notification codes arriving in wParam of CallbackMessage. (ABN_STATECHANGE is 0, which is
        // easy to mistake for the position notification.)
        public const int ABN_POSCHANGED = 1;
        public const int ABN_FULLSCREENAPP = 2;

        // One stable name: LoadView runs as a single instance.
        public static readonly int CallbackMessage = (int)RegisterWindowMessage("LoadView.AppBar");

        private IntPtr _hwnd;
        private bool _registered;
        private AppBarEdge _edge = AppBarEdge.Right;
        private int _thickness;
        private Rectangle _bounds = Rectangle.Empty;

        public bool Active { get { return _registered; } }
        public AppBarEdge Edge { get { return _edge; } }
        public Rectangle Bounds { get { return _bounds; } }

        public static AppBarEdge EdgeFor(DockSide side)
        {
            switch (side)
            {
                case DockSide.Left: return AppBarEdge.Left;
                case DockSide.Top: return AppBarEdge.Top;
                case DockSide.Bottom: return AppBarEdge.Bottom;
            }
            return AppBarEdge.Right;
        }

        // Registers (once) and claims the strip: thickness is its width on a side edge and its height
        // on the top or bottom. Calling it again re-claims with the new values. Returns the rectangle
        // the window should occupy, or Rectangle.Empty if the shell refused.
        public Rectangle Dock(IntPtr hwnd, AppBarEdge edge, int thickness, Screen screen)
        {
            if (_registered && _hwnd != hwnd) Undock();

            _hwnd = hwnd;
            _edge = edge;
            _thickness = Math.Max(8, thickness);

            if (!_registered)
            {
                APPBARDATA d = Data();
                d.uCallbackMessage = (uint)CallbackMessage;
                if (SHAppBarMessage(ABM_NEW, ref d) == UIntPtr.Zero) return Rectangle.Empty;
                _registered = true;
            }
            return Position(screen);
        }

        // (Re)claims the strip on the given monitor - called on registration and again whenever the
        // shell says the arrangement changed (taskbar moved, another bar appeared, resolution).
        public Rectangle Position(Screen screen)
        {
            if (!_registered) return Rectangle.Empty;
            Rectangle mon = screen.Bounds;

            APPBARDATA d = Data();
            d.uEdge = (uint)_edge;
            d.rc.left = mon.Left;
            d.rc.top = mon.Top;
            d.rc.right = mon.Right;
            d.rc.bottom = mon.Bottom;
            Trim(ref d.rc);

            // Ask for a strip the full length of the edge; the shell trims it around the taskbar and
            // any bar already there. It may also move the edge we sit against (a bottom strip goes up
            // above the taskbar), so the thickness is re-applied from whichever edge it left us
            // before committing.
            SHAppBarMessage(ABM_QUERYPOS, ref d);
            Trim(ref d.rc);
            SHAppBarMessage(ABM_SETPOS, ref d);

            _bounds = Rectangle.FromLTRB(d.rc.left, d.rc.top, d.rc.right, d.rc.bottom);
            return _bounds;
        }

        // Cuts the rectangle down to the strip's thickness, measured from the edge it sits against.
        private void Trim(ref RECT rc)
        {
            switch (_edge)
            {
                case AppBarEdge.Left: rc.right = rc.left + _thickness; break;
                case AppBarEdge.Right: rc.left = rc.right - _thickness; break;
                case AppBarEdge.Top: rc.bottom = rc.top + _thickness; break;
                default: rc.top = rc.bottom - _thickness; break;
            }
        }

        public void Undock()
        {
            if (!_registered) return;
            try
            {
                APPBARDATA d = Data();
                SHAppBarMessage(ABM_REMOVE, ref d);   // gives the strip back to the other windows
            }
            finally
            {
                _registered = false;
                _bounds = Rectangle.Empty;
            }
        }

        // Which edge the taskbar is on (Windows 11 only ever has it at the bottom; 10 lets it move).
        public static AppBarEdge TaskbarEdge()
        {
            APPBARDATA d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref d) == UIntPtr.Zero) return AppBarEdge.Bottom;
            return d.uEdge <= 3 ? (AppBarEdge)d.uEdge : AppBarEdge.Bottom;
        }

        // The protocol asks an appbar to report activation and moves, so the shell can keep the
        // z-order of bars (and the taskbar) consistent.
        public void Activated()
        {
            if (!_registered) return;
            APPBARDATA d = Data();
            SHAppBarMessage(ABM_ACTIVATE, ref d);
        }

        public void WindowPosChanged()
        {
            if (!_registered) return;
            APPBARDATA d = Data();
            SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref d);
        }

        private APPBARDATA Data()
        {
            APPBARDATA d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            d.hWnd = _hwnd;
            return d;
        }

        public void Dispose() { Undock(); }
    }
}
