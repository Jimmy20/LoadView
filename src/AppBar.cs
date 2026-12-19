using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LoadView
{
    internal enum ReserveSide { Off, Left, Right }

    // Reserves a strip at the left or right edge of a monitor, the way the taskbar reserves its own:
    // the shell shrinks that monitor's work area, so maximised windows stop at the overlay instead of
    // covering it. This is the Windows "application desktop toolbar" protocol (SHAppBarMessage).
    //
    // Left and right only. The overlay is a tall column; docked at the top or bottom it would reserve
    // its own height across the whole width, which on a typical monitor leaves almost nothing.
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
        private const uint ABM_ACTIVATE = 6, ABM_WINDOWPOSCHANGED = 9;
        private const uint ABE_LEFT = 0, ABE_RIGHT = 2;

        // Notification codes arriving in wParam of CallbackMessage. (ABN_STATECHANGE is 0, which is
        // easy to mistake for the position notification.)
        public const int ABN_POSCHANGED = 1;
        public const int ABN_FULLSCREENAPP = 2;

        // One stable name: LoadView runs as a single instance.
        public static readonly int CallbackMessage = (int)RegisterWindowMessage("LoadView.AppBar");

        private IntPtr _hwnd;
        private bool _registered;
        private ReserveSide _side = ReserveSide.Off;
        private int _width;
        private Rectangle _bounds = Rectangle.Empty;

        public bool Active { get { return _registered; } }
        public ReserveSide Side { get { return _side; } }
        public Rectangle Bounds { get { return _bounds; } }

        // Registers (once) and claims the strip. Returns the rectangle the window should occupy, or
        // Rectangle.Empty if the shell refused.
        public Rectangle Dock(IntPtr hwnd, ReserveSide side, int width, Screen screen)
        {
            if (side == ReserveSide.Off) { Undock(); return Rectangle.Empty; }
            if (_registered && _hwnd != hwnd) Undock();

            _hwnd = hwnd;
            _side = side;
            _width = Math.Max(40, width);

            if (!_registered)
            {
                APPBARDATA d = Data();
                d.uCallbackMessage = (uint)CallbackMessage;
                if (SHAppBarMessage(ABM_NEW, ref d) == UIntPtr.Zero)
                {
                    _side = ReserveSide.Off;
                    return Rectangle.Empty;
                }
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
            d.uEdge = _side == ReserveSide.Left ? ABE_LEFT : ABE_RIGHT;
            d.rc.top = mon.Top;
            d.rc.bottom = mon.Bottom;
            if (_side == ReserveSide.Left) { d.rc.left = mon.Left; d.rc.right = mon.Left + _width; }
            else { d.rc.right = mon.Right; d.rc.left = mon.Right - _width; }

            // Ask for a full-height strip; the shell trims it around the taskbar and any bar already
            // on that edge. It may also move the edge we sit against, so the width is re-applied from
            // whichever edge it left us before committing.
            SHAppBarMessage(ABM_QUERYPOS, ref d);
            if (_side == ReserveSide.Left) d.rc.right = d.rc.left + _width;
            else d.rc.left = d.rc.right - _width;
            SHAppBarMessage(ABM_SETPOS, ref d);

            _bounds = Rectangle.FromLTRB(d.rc.left, d.rc.top, d.rc.right, d.rc.bottom);
            return _bounds;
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
                _side = ReserveSide.Off;
                _bounds = Rectangle.Empty;
            }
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
