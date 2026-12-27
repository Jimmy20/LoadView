using System;
using System.Collections.Generic;

namespace LoadView
{
    // Where along the taskbar the meter goes (Settings > Taskbar > Position). Auto keeps it beside the
    // notification area while the buttons leave room there, and otherwise moves it to the free stretch
    // at the start of a centred taskbar (its left end; the top of a vertical one); the other two stay
    // where they are told, and shrink to fit. Left is that start, named for what it nearly always is.
    internal enum MeterPosition { Auto, Tray, Left }

    // A stretch of the taskbar along its length, in screen pixels: from Lo up to (not including) Hi.
    internal struct Span
    {
        public int Lo, Hi;
        public Span(int lo, int hi) { Lo = lo; Hi = hi; }
        public int Length { get { return Math.Max(0, Hi - Lo); } }
        public override string ToString() { return Lo + ".." + Hi; }
    }

    // The taskbar as the layout sees it: one line, with what is already on it.
    internal sealed class MeterRoom
    {
        public int Lo, Hi;                               // the taskbar itself
        public Span Tray;                                // the notification area, or the clock at the end of
                                                         // another display's taskbar; Length 0 = none known
        public List<Span> Taken = new List<Span>();      // the buttons: Start, search, the apps, ...
        public int Gap;                                  // kept clear of buttons and of the notification area
        public int Edge;                                 // kept clear of the ends of the taskbar itself
    }

    // What the layout decided.
    internal sealed class MeterFit
    {
        public bool Shown;      // false: not even one piece fits anywhere
        public int Lo;          // where the meter starts along the taskbar
        public int Length;      // and how long it is
        public int Pieces;      // how many of its pieces (text columns, pies, pairs of speeds) it shows
        public bool ByTray;     // in the stretch beside the notification area (or the clock)
        public bool AtStart;    // laid against the start of its stretch rather than its end
        public int Spare;       // what is left of its stretch beside it

        public override string ToString()
        {
            return Shown ? (Pieces + " pieces at " + Lo + "+" + Length + (ByTray ? " by the tray" : " away") + (AtStart ? ", from the start" : ""))
                         : "hidden";
        }
    }

    // Pure geometry, so it can be tested with made-up taskbars: rectangles in, a position out.
    //
    // The meter is a row of pieces that can be cut short from the end - the readings are in the order
    // the user put them, so the last ones are the ones to give up. lengths[k - 1] is how long the meter
    // is with its first k pieces.
    //
    // The decision is sticky on purpose. A centred taskbar's buttons grow from the middle outwards, and
    // where the room beside the tray is only just enough, a window opening and closing would otherwise
    // send the meter back and forth. Once placed, it stays as it is for as long as it still fits, and
    // only moves to something better once that fits with `slack` pixels to spare. Losing room, on the
    // other hand, is acted on at once: the meter must never cover a button.
    internal static class MeterLayout
    {
        private struct Choice
        {
            public int Stretch, Pieces;
            public bool Valid { get { return Pieces > 0; } }
        }

        public static MeterFit Place(MeterRoom room, int[] lengths, MeterPosition pos, MeterFit before, int slack)
        {
            if (room == null || lengths == null || lengths.Length == 0) return new MeterFit();

            // Worked out with the notification area at the high end. A taskbar laid out right to left
            // has it at the low end, and is mirrored on the way in and out.
            bool mirror = room.Tray.Length > 0 && (long)room.Tray.Lo + room.Tray.Hi < (long)room.Lo + room.Hi;
            int lo = mirror ? -room.Hi : room.Lo, hi = mirror ? -room.Lo : room.Hi;
            bool hasTray = room.Tray.Length > 0;
            int end = hasTray ? Math.Min(hi, mirror ? -room.Tray.Hi : room.Tray.Lo) : hi;

            List<Span> taken = new List<Span>();
            foreach (Span t in room.Taken)
            {
                Span m = mirror ? new Span(-t.Hi, -t.Lo) : t;
                m = new Span(Math.Max(lo, m.Lo), Math.Min(end, m.Hi));
                if (m.Length > 0) taken.Add(m);
            }
            taken.Sort(delegate(Span a, Span b) { return a.Lo.CompareTo(b.Lo); });

            // The free stretches between them, each already shrunk by the margins it needs: Gap from a
            // button or the notification area, and never closer than Edge to either end of the taskbar.
            // The last one, if it reaches the notification area, is the stretch "by the tray".
            int floor = lo + room.Edge, ceil = Math.Min(hi - room.Edge, hasTray ? end - room.Gap : hi);
            List<Span> free = new List<Span>();
            int cur = lo, trayStretch = -1;
            bool first = true;
            foreach (Span t in taken)
            {
                if (t.Lo > cur) free.Add(Within(new Span(first ? cur : cur + room.Gap, t.Lo - room.Gap), floor, ceil));
                cur = Math.Max(cur, t.Hi);
                first = false;
            }
            if (cur < end)
            {
                free.Add(Within(new Span(first ? cur : cur + room.Gap, ceil), floor, ceil));
                trayStretch = free.Count - 1;
            }

            Choice pick = Best(free, trayStretch, lengths, pos, 0);
            Choice keep = Same(free, trayStretch, lengths, pos, before);
            if (keep.Valid)
            {
                // Still fits as it is: change only for something better that fits with room to spare.
                Choice roomy = Best(free, trayStretch, lengths, pos, slack);
                pick = roomy.Valid && Better(roomy, keep, trayStretch, pos) ? roomy : keep;
            }

            MeterFit fit = new MeterFit();
            if (!pick.Valid) return fit;
            Span s = free[pick.Stretch];
            int length = lengths[pick.Pieces - 1];
            fit.Shown = true;
            fit.Pieces = pick.Pieces;
            fit.Length = length;
            fit.ByTray = pick.Stretch == trayStretch;
            fit.Spare = s.Length - length;
            // Beside the tray it hugs the tray, as it always has - also for "start of the taskbar" when
            // that is the only room left (a left-aligned taskbar), rather than trailing the last button.
            // Anywhere else it sits at the start of the free stretch (on a centred taskbar: by the left
            // edge, or after the widgets).
            fit.AtStart = !fit.ByTray;
            int at = fit.AtStart ? s.Lo : s.Hi - length;
            fit.Lo = mirror ? -(at + length) : at;
            return fit;
        }

        private static Span Within(Span s, int floor, int ceil)
        {
            return new Span(Math.Max(s.Lo, floor), Math.Min(s.Hi, ceil));
        }

        // The most pieces that fit in a stretch (0: not even one), with `extra` pixels to spare.
        private static int Most(Span s, int[] lengths, int extra)
        {
            int k = 0;
            for (int i = 0; i < lengths.Length; i++)
                if (lengths[i] + extra <= s.Length) k = i + 1;
            return k;
        }

        private static Choice Best(List<Span> free, int trayStretch, int[] lengths, MeterPosition pos, int extra)
        {
            Choice c = new Choice();
            int all = lengths.Length;
            if (pos == MeterPosition.Tray)
            {
                if (trayStretch >= 0) { c.Stretch = trayStretch; c.Pieces = Most(free[trayStretch], lengths, extra); }
                return c;
            }
            if (pos == MeterPosition.Auto && trayStretch >= 0 && Most(free[trayStretch], lengths, extra) == all)
            {
                c.Stretch = trayStretch; c.Pieces = all;
                return c;
            }
            // Auto with no room by the tray, or Left: the first stretch from the start that takes the
            // whole meter, or failing that the one that takes the most of it (by the tray on a tie in Auto,
            // otherwise the one nearest the start).
            for (int i = 0; i < free.Count; i++)
                if (Most(free[i], lengths, extra) == all && (pos == MeterPosition.Left || i != trayStretch))
                {
                    c.Stretch = i; c.Pieces = all;
                    return c;
                }
            for (int i = 0; i < free.Count; i++)
            {
                Choice d = new Choice(); d.Stretch = i; d.Pieces = Most(free[i], lengths, extra);
                if (d.Valid && (!c.Valid || Better(d, c, trayStretch, pos))) c = d;
            }
            return c;
        }

        // The previous decision, if it still fits exactly as it was.
        private static Choice Same(List<Span> free, int trayStretch, int[] lengths, MeterPosition pos, MeterFit before)
        {
            Choice c = new Choice();
            if (before == null || !before.Shown || before.Pieces < 1 || before.Pieces > lengths.Length) return c;
            for (int i = 0; i < free.Count; i++)
            {
                if ((i == trayStretch) != before.ByTray) continue;
                if (lengths[before.Pieces - 1] <= free[i].Length) { c.Stretch = i; c.Pieces = before.Pieces; return c; }
            }
            return c;
        }

        private static bool Better(Choice a, Choice b, int trayStretch, MeterPosition pos)
        {
            if (a.Pieces != b.Pieces) return a.Pieces > b.Pieces;
            if (pos == MeterPosition.Auto && (a.Stretch == trayStretch) != (b.Stretch == trayStretch))
                return a.Stretch == trayStretch;
            return a.Stretch < b.Stretch;
        }
    }
}
