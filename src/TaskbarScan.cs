using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LoadView
{
    // What one look at a taskbar found. Made on a worker thread and only read after that, so it never
    // changes once built.
    internal sealed class TaskbarContent
    {
        public readonly bool Known;            // where the buttons are is known (false: Windows would not say)
        public readonly Size Taskbar;          // the taskbar's size at the time; a different size means stale
        public readonly Rectangle[] Buttons;   // relative to the taskbar's top-left corner
        public readonly bool EndKnown;         // End was looked for (a taskbar without a notification area)
        public readonly Rectangle End;         // what sits at its far end - the clock - relative; Empty: nothing
        public readonly Rectangle Group;       // Windows 11: the row of Start and the apps, relative; Empty: not known
        public readonly double Ms;             // how long the look took

        public TaskbarContent(bool known, Size taskbar, Rectangle[] buttons, bool endKnown, Rectangle end, double ms)
            : this(known, taskbar, buttons, endKnown, end, Rectangle.Empty, ms) { }

        public TaskbarContent(bool known, Size taskbar, Rectangle[] buttons, bool endKnown, Rectangle end, Rectangle group, double ms)
        {
            Known = known; Taskbar = taskbar; Buttons = buttons ?? new Rectangle[0];
            EndKnown = endKnown; End = end; Group = group; Ms = ms;
        }

        // The same buttons in the same places (to tell when an animation has settled).
        public bool SameAs(TaskbarContent o)
        {
            if (o == null || o.Known != Known || o.Taskbar != Taskbar || o.Buttons.Length != Buttons.Length || o.End != End) return false;
            for (int i = 0; i < Buttons.Length; i++) if (Buttons[i] != o.Buttons[i]) return false;
            return true;
        }
    }

    // Finds out where a taskbar's buttons are, so the meter can keep off them.
    //
    // The Windows 11 taskbar draws its buttons with XAML inside one big window, so the window tree says
    // nothing about them; UI Automation - the accessibility interface screen readers use - does. Only
    // reading is involved: the taskbar is asked for the bounding rectangles of its items, nothing more.
    // On Windows 10 the buttons are items of an ordinary toolbar, and UI Automation reads those as well.
    //
    // The asking happens on a thread-pool thread, never on the UI thread, for two reasons. It is a call
    // into Explorer, which can be busy, and the UI thread must not wait on that (the meter's own window
    // can live inside the taskbar, sharing its input queue). And UI Automation can, while answering, ask
    // windows of the asking process about themselves - which would deadlock on a waiting UI thread.
    //
    // One look at a time, whichever taskbar asked: Explorer's taskbars share one thread anyway. The
    // taskbar's item list is found once (a few tens of milliseconds) and kept; a look then asks only for
    // its items and their neighbours. A search of the whole taskbar every time costs about ten times as
    // much, which is why the list is kept - and given back once no meter is in a taskbar any more.
    internal static class TaskbarScan
    {
        private static readonly object Gate = new object();
        private static readonly List<IntPtr> Order = new List<IntPtr>();
        private static readonly Dictionary<IntPtr, Action<TaskbarContent>> Waiting = new Dictionary<IntPtr, Action<TaskbarContent>>();
        private static bool _running;
        private static volatile bool _forget;
        // What to give back once the looks waiting are done: one taskbar's kept elements, or (Zero)
        // everything, the automation object included. _holding: there is something to give back.
        private static readonly List<IntPtr> Releases = new List<IntPtr>();
        private static volatile bool _holding;

        // Statistics, for the cost measurement in the tests.
        private static long _looks;
        private static long _ticks;
        public static long Looks { get { return Interlocked.Read(ref _looks); } }
        public static double TotalMs { get { return Interlocked.Read(ref _ticks) * 1000.0 / Stopwatch.Frequency; } }

        // Only ever touched by the one worker running at a time.
        private static IUIAutomation _uia;
        private static bool _noUia;
        private static IUIAutomationCondition _any, _buttons, _isFrame;
        private static IUIAutomationCacheRequest _cache;
        private static readonly Dictionary<IntPtr, Frame> Frames = new Dictionary<IntPtr, Frame>();

        // A Windows 11 taskbar's item list (and the pane around it, whose other children are the clock and
        // the tray icons), kept between looks. Valid while the XAML host window it was found in is.
        private sealed class Frame
        {
            public IntPtr Host;
            public IUIAutomationElement Items;
            public IUIAutomationElement Site;
        }

        // Look at a taskbar; done gets the answer on a worker thread. Asking again before the look has
        // started just replaces the callback.
        public static void Request(IntPtr taskbar, Action<TaskbarContent> done)
        {
            if (taskbar == IntPtr.Zero || done == null) return;
            lock (Gate)
            {
                if (!Waiting.ContainsKey(taskbar)) Order.Add(taskbar);
                Waiting[taskbar] = done;
                if (_running) return;
                _running = true;
            }
            bool queued = false;
            try { queued = ThreadPool.QueueUserWorkItem(Work); }
            finally { if (!queued) lock (Gate) _running = false; }
        }

        // Explorer restarted: every element found so far belongs to the old taskbar.
        public static void Forget() { _forget = true; }

        // The meter left that taskbar (Zero: every taskbar, as when it is switched off): what was kept
        // for it is given back - on the worker, where it was made.
        public static void Release(IntPtr bar)
        {
            if (!_holding) return;
            lock (Gate)
            {
                if (!Releases.Contains(bar)) Releases.Add(bar);
                if (_running) return;
                _running = true;
            }
            bool queued = false;
            try { queued = ThreadPool.QueueUserWorkItem(Work); }
            finally { if (!queued) lock (Gate) _running = false; }
        }

        private static void Work(object unused)
        {
            while (true)
            {
                IntPtr bar;
                Action<TaskbarContent> done;
                List<IntPtr> give = null;
                lock (Gate)
                {
                    if (Order.Count == 0 && Releases.Count > 0) { give = new List<IntPtr>(Releases); Releases.Clear(); }
                }
                if (give != null) { GiveBack(give); continue; }
                lock (Gate)
                {
                    if (Order.Count == 0) { _running = false; return; }
                    bar = Order[0];
                    Order.RemoveAt(0);
                    done = Waiting[bar];
                    Waiting.Remove(bar);
                }
                TaskbarContent c;
                long t0 = Stopwatch.GetTimestamp();
                try { c = Look(bar); }
                catch (Exception ex)
                {
                    Log.Write("taskbar scan", ex);
                    DropFrame(bar);
                    c = new TaskbarContent(false, Size.Empty, null, false, Rectangle.Empty, 0);
                }
                Interlocked.Increment(ref _looks);
                Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - t0);
                try { done(c); }
                catch (Exception ex) { Log.Write("taskbar scan result", ex); }
            }
        }

        private static TaskbarContent Look(IntPtr bar)
        {
            Stopwatch sw = Stopwatch.StartNew();
            if (_forget)
            {
                _forget = false;
                foreach (IntPtr k in new List<IntPtr>(Frames.Keys)) DropFrame(k);
            }
            foreach (IntPtr k in new List<IntPtr>(Frames.Keys)) if (!IsWindow(k)) DropFrame(k);

            RECT r;
            if (!GetWindowRect(bar, out r)) return new TaskbarContent(false, Size.Empty, null, false, Rectangle.Empty, 0);
            Rectangle tb = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
            List<Rectangle> found = new List<Rectangle>();
            IntPtr host = FindWindowEx(bar, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            // Without a notification area (another display's taskbar) the clock marks the end: on Windows
            // 10 a window of its own (ClockButton), on 11 an item beside the XAML list.
            bool wantEnd = FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null) == IntPtr.Zero;
            bool endKnown = false;
            Rectangle end = Rectangle.Empty, group = Rectangle.Empty;
            Sort(tb, Children(bar), wantEnd && host == IntPtr.Zero, found, ref endKnown, ref end);

            bool known = false;
            if (Start())
            {
                if (host != IntPtr.Zero) known = Xaml(bar, host, tb, found, wantEnd, ref endKnown, ref end, ref group);
                if (!known) known = Classic(bar, tb, found);
            }

            Rectangle[] rel = new Rectangle[found.Count];
            for (int i = 0; i < rel.Length; i++) { Rectangle f = found[i]; f.Offset(-tb.Left, -tb.Top); rel[i] = f; }
            Array.Sort(rel, delegate(Rectangle a, Rectangle b) { return a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Top.CompareTo(b.Top); });
            if (!end.IsEmpty) end.Offset(-tb.Left, -tb.Top);
            if (!group.IsEmpty) group.Offset(-tb.Left, -tb.Top);
            return new TaskbarContent(known, tb.Size, rel, endKnown, end, group, sw.Elapsed.TotalMilliseconds);
        }

        private static bool Start()
        {
            if (_uia != null) return true;
            if (_noUia) return false;
            try
            {
                _holding = true;
                _uia = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(Uia.ClsidCUIAutomation, true));
                Check(_uia.CreateTrueCondition(out _any));
                Check(_uia.CreatePropertyCondition(Uia.ControlType, Uia.ButtonType, out _buttons));
                Check(_uia.CreatePropertyCondition(Uia.AutomationId, "TaskbarFrame", out _isFrame));
                Check(_uia.CreateCacheRequest(out _cache));
                Check(_cache.AddProperty(Uia.BoundingRectangle));
                Check(_cache.AddProperty(Uia.IsOffscreen));
                Check(_cache.SetAutomationElementMode(0));   // the values only: no live link back into Explorer
                return true;
            }
            catch (Exception ex)
            {
                // No UI Automation on this system (it is part of every Windows since 7, but a stripped
                // install could lack it): the meter keeps its old place beside the notification area.
                Log.Write("taskbar scan: UI Automation is not available", ex);
                _uia = null;
                _noUia = true;
                return false;
            }
        }

        // Windows 11: the items of the TaskbarFrame - Start, search, task view, widgets, every app.
        private static bool Xaml(IntPtr bar, IntPtr host, Rectangle tb, List<Rectangle> found, bool wantEnd,
            ref bool endKnown, ref Rectangle end, ref Rectangle group)
        {
            Frame f;
            if (Frames.TryGetValue(bar, out f) && f.Host != host) { DropFrame(bar); f = null; }
            IUIAutomationElementArray items = null;
            for (int attempt = 0; attempt < 2 && items == null; attempt++)
            {
                bool kept = f != null;
                if (f == null)
                {
                    f = FindFrame(host);
                    if (f == null) return false;
                    Frames[bar] = f;
                }
                int count = 0;
                if (f.Items.FindAllBuildCache(Uia.TreeScopeChildren, _any, _cache, out items) < 0 || items == null
                    || items.GetLength(out count) < 0 || count == 0)
                {
                    // The kept list is gone (Explorer rebuilt its taskbar) - or answers with nothing at all,
                    // which a live one never does (Start is always there): find it once more, straight away.
                    Release(items);
                    items = null;
                    DropFrame(bar);
                    f = null;
                    if (!kept) return false;
                }
            }
            if (items == null) return false;
            int before = found.Count;
            Collect(items, tb, found);
            for (int i = before; i < found.Count; i++) group = group.IsEmpty ? found[i] : Rectangle.Union(group, found[i]);
            // Beside the item list: the tray's buttons and the clock - and whatever else a Windows build
            // puts there. All of them are kept clear of; the ones at the end are past the notification
            // area anyway. Without a notification area, the first of those in the far half is the end.
            if (f.Site != null)
            {
                IUIAutomationElementArray tail;
                if (f.Site.FindAllBuildCache(Uia.TreeScopeChildren, _buttons, _cache, out tail) >= 0 && tail != null)
                {
                    List<Rectangle> beside = new List<Rectangle>();
                    Collect(tail, tb, beside);
                    found.AddRange(beside);
                    if (wantEnd)
                    {
                        endKnown = true;
                        bool vertical = tb.Height > tb.Width;
                        foreach (Rectangle c in beside)
                        {
                            bool far = vertical ? c.Top >= tb.Top + tb.Height / 2 : c.Left >= tb.Left + tb.Width / 2;
                            if (far && (end.IsEmpty || (vertical ? c.Top < end.Top : c.Left < end.Left))) end = c;
                        }
                    }
                }
            }
            return true;
        }

        private static Frame FindFrame(IntPtr host)
        {
            // The pane the XAML input site window stands for holds the TaskbarFrame and, beside it, the
            // tray's buttons; looking among its children is cheap. Failing that, the whole XAML host.
            IntPtr site = FindWindowEx(host, IntPtr.Zero, "Windows.UI.Input.InputSite.WindowClass", null);
            IUIAutomationElement root;
            if (_uia.ElementFromHandle(site != IntPtr.Zero ? site : host, out root) < 0 || root == null) return null;
            IUIAutomationElementArray a;
            if (root.FindAll(site != IntPtr.Zero ? Uia.TreeScopeChildren : Uia.TreeScopeDescendants, _isFrame, out a) < 0 || a == null)
            {
                Release(root);
                return null;
            }
            int n;
            IUIAutomationElement items = null;
            if (a.GetLength(out n) >= 0 && n > 0) a.GetElement(0, out items);
            Release(a);
            if (items == null) { Release(root); return null; }
            Frame f = new Frame();
            f.Host = host;
            f.Items = items;
            f.Site = site != IntPtr.Zero ? root : null;
            if (f.Site == null) Release(root);
            return f;
        }

        // Windows 10 (or a Windows 10 style taskbar on 11): the task list is a toolbar window, and its
        // buttons are its children.
        private static bool Classic(IntPtr bar, Rectangle tb, List<Rectangle> found)
        {
            IntPtr list = IntPtr.Zero;
            IntPtr rebar = FindWindowEx(bar, IntPtr.Zero, "ReBarWindow32", null);
            if (rebar != IntPtr.Zero) list = FindWindowEx(FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null), IntPtr.Zero, "MSTaskListWClass", null);
            if (list == IntPtr.Zero) list = FindWindowEx(FindWindowEx(bar, IntPtr.Zero, "WorkerW", null), IntPtr.Zero, "MSTaskListWClass", null);
            if (list == IntPtr.Zero || !IsWindowVisible(list)) return false;
            IUIAutomationElement e;
            if (_uia.ElementFromHandle(list, out e) < 0 || e == null) return false;
            try
            {
                IUIAutomationElementArray items;
                if (e.FindAllBuildCache(Uia.TreeScopeChildren, _any, _cache, out items) < 0 || items == null) return false;
                Collect(items, tb, found);
                return true;
            }
            finally { Release(e); }
        }

        // One of the taskbar's own child windows (or a band of its ReBar), as Sort needs it.
        internal struct Child
        {
            public string Class;
            public Rectangle Bounds;
            public bool Visible, Own, InRebar;

            public Child(string cls, Rectangle bounds, bool visible, bool own, bool inRebar)
            {
                Class = cls; Bounds = bounds; Visible = visible; Own = own; InRebar = inRebar;
            }
        }

        private static readonly uint OwnPid = CurrentPid();

        private static uint CurrentPid() { using (Process p = Process.GetCurrentProcess()) return (uint)p.Id; }

        private static List<Child> Children(IntPtr bar)
        {
            List<Child> kids = new List<Child>();
            IntPtr c = GetWindow(bar, GW_CHILD);
            for (int guard = 0; c != IntPtr.Zero && guard < 64; guard++, c = GetWindow(c, GW_HWNDNEXT))
            {
                kids.Add(Describe(c, false));
                if (kids[kids.Count - 1].Class != "ReBarWindow32") continue;
                IntPtr b = GetWindow(c, GW_CHILD);
                for (int g2 = 0; b != IntPtr.Zero && g2 < 32; g2++, b = GetWindow(b, GW_HWNDNEXT)) kids.Add(Describe(b, true));
            }
            return kids;
        }

        private static Child Describe(IntPtr h, bool inRebar)
        {
            RECT r;
            Rectangle b = GetWindowRect(h, out r) ? Rectangle.FromLTRB(r.L, r.T, r.R, r.B) : Rectangle.Empty;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            return new Child(ClassOf(h), b, IsWindowVisible(h), pid == OwnPid, inRebar);
        }

        // The taskbar's own child windows that take room - on Windows 10 the Start button, the search
        // box, task view and any toolbars (the ReBar's bands other than the task list, which is measured
        // button by button); on 11 these are hidden or empty and add nothing. Not the meter itself, nor
        // the containers that span the whole taskbar. With clockIsEnd (Windows 10, another display's
        // taskbar) its ClockButton is not something to keep clear of but the end to sit beside.
        internal static void Sort(Rectangle tb, List<Child> kids, bool clockIsEnd, List<Rectangle> found,
            ref bool endKnown, ref Rectangle end)
        {
            if (clockIsEnd) endKnown = true;   // no clock found: nothing at the end
            foreach (Child k in kids)
            {
                if (!k.Visible || k.Own || k.Class == "ReBarWindow32") continue;
                if (k.InRebar ? k.Class == "MSTaskSwWClass"
                    : (k.Class == "TrayNotifyWnd" || k.Class == "WorkerW" || k.Class == "Windows.UI.Composition.DesktopWindowContentBridge"
                       || k.Class == "Windows.UI.Core.CoreWindow")) continue;
                Rectangle w = Rectangle.Intersect(tb, k.Bounds);
                if (w.Width <= 0 || w.Height <= 0) continue;
                if (clockIsEnd && !k.InRebar && k.Class == "ClockButton") { end = w; continue; }
                found.Add(w);
            }
        }

        private static void Collect(IUIAutomationElementArray arr, Rectangle tb, List<Rectangle> found)
        {
            try
            {
                int n;
                if (arr.GetLength(out n) < 0) return;
                for (int i = 0; i < n && i < 512; i++)
                {
                    IUIAutomationElement e;
                    if (arr.GetElement(i, out e) < 0 || e == null) continue;
                    try
                    {
                        object off, rect;
                        if (e.GetCachedPropertyValue(Uia.IsOffscreen, out off) >= 0 && off is bool && (bool)off) continue;
                        if (e.GetCachedPropertyValue(Uia.BoundingRectangle, out rect) < 0) continue;
                        double[] d = rect as double[];
                        if (d == null || d.Length < 4 || !(d[2] > 0) || !(d[3] > 0)) continue;
                        Rectangle b = Rectangle.Intersect(tb, new Rectangle((int)Math.Floor(d[0]), (int)Math.Floor(d[1]),
                            (int)Math.Ceiling(d[2]), (int)Math.Ceiling(d[3])));
                        if (b.Width > 0 && b.Height > 0) found.Add(b);
                    }
                    finally { Release(e); }
                }
            }
            finally { Release(arr); }
        }

        // On the worker: what Release asked to give back.
        private static void GiveBack(List<IntPtr> bars)
        {
            try
            {
                bool all = bars.Contains(IntPtr.Zero);
                foreach (IntPtr k in new List<IntPtr>(Frames.Keys)) if (all || bars.Contains(k)) DropFrame(k);
                if (!all) return;
                Release(_any); Release(_buttons); Release(_isFrame); Release(_cache); Release(_uia);
                _any = _buttons = _isFrame = null;
                _cache = null;
                _uia = null;
                _holding = false;
            }
            catch (Exception ex) { Log.Write("taskbar scan release", ex); }
        }

        private static void DropFrame(IntPtr bar)
        {
            Frame f;
            if (!Frames.TryGetValue(bar, out f)) return;
            Frames.Remove(bar);
            Release(f.Items);
            Release(f.Site);
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            catch { }
        }

        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        private static string ClassOf(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        // ---- interop ----

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

        private const uint GW_HWNDNEXT = 2, GW_CHILD = 5;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    }
}
