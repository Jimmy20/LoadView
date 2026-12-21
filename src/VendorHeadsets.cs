using System;
using System.Collections.Generic;

namespace LoadView
{
    // SteelSeries, Corsair and HyperX: headsets above all, and SteelSeries' mice. Checked against
    // HeadsetControl, the Linux kernel (hid-steelseries-arctis, hid-corsair-void), HyperHeadset,
    // rivalcfg, ckb-next, OpenRGB and BatteryHub. BatTray asks several older Arctis headsets the wrong
    // question or reads the wrong byte (Arctis 1, 7, 9, 7+, Nova Pro Wireless), shows a charging Corsair
    // Void as full, and cannot reach the Kingston Cloud II at all; those follow the others here.
    //
    // Every question is one of a short list of reads per family, written out byte for byte; on the
    // same channels sit commands that save to flash, change sidetone, EQ, power-off time or pairing -
    // none of those is ever built.
    internal static partial class VendorCatalog
    {
        private static void AddHeadsetMakers(List<VendorModel> l)
        {
            AddSteelSeries(l);
            AddCorsair(l);
            AddHyperX(l);
        }

        // ---- SteelSeries -----------------------------------------------------------------------------

        internal const int NovaPct = 0, NovaSteps = 1, Nova5 = 2, Arctis7Plus = 3, GameBuds = 4;

        private static void AddSteelSeries(List<VendorModel> l)
        {
            // "00 B0": the Nova status block, on interface 3, FFC0:0001.
            VendorProto nova = P("SteelSeries Nova status", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFC0 && h.Usage == 1 && h.InLen >= 64 && h.OutLen >= 2 && IfaceStarts(h, "mi_03");
            }, delegate(IVendorPort p, VendorModel m)
            {
                int v = m.Variant;
                return VendorIo.Query(p, new byte[] { 0x00, 0xB0 }, 1000, delegate(byte[] f) { return ParseNova(f, v); });
            });
            Action<string, int, ushort[]> n = delegate(string name, int variant, ushort[] pids)
            {
                Add(l, nova, 0x1038, "SteelSeries " + name, BatteryKind.Headset, true, pids).Variant = variant;
            };
            n("Arctis Nova 7", NovaPct, new ushort[] { 0x227E, 0x22A1, 0x22A9, 0x22AB });
            n("Arctis Nova 7X", NovaPct, new ushort[] { 0x2258, 0x229E, 0x22AD, 0x22A5 });
            n("Arctis Nova 7P", NovaPct, new ushort[] { 0x22A7, 0x2298 });
            n("Arctis Nova 7", NovaSteps, new ushort[] { 0x2202, 0x223A, 0x227A });
            n("Arctis Nova 7X", NovaSteps, new ushort[] { 0x2206, 0x22A4 });
            n("Arctis Nova 7P", NovaSteps, new ushort[] { 0x220A });
            n("Arctis Nova 5", Nova5, new ushort[] { 0x2232 });
            n("Arctis Nova 5X", Nova5, new ushort[] { 0x2253 });
            n("Arctis Nova 3P", Nova5, new ushort[] { 0x2269 });
            n("Arctis Nova 3X", Nova5, new ushort[] { 0x226D });
            n("Arctis 7+", Arctis7Plus, new ushort[] { 0x220E, 0x2212, 0x2216, 0x2236 });
            n("Arctis GameBuds", GameBuds, new ushort[] { 0x230A, 0x2317 });

            // Nova Pro Wireless base station: report 6 on interface 4, the level in eighths.
            VendorProto novaPro = P("SteelSeries base station", "SteelSeries", delegate(HidInfo h)
            {
                return h.OutLen > 2 && h.InLen >= 16 && IfaceStarts(h, "mi_04");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x06, 0xB0 }, 1000, ParseNovaPro);
            });
            Add(l, novaPro, 0x1038, "SteelSeries Arctis Nova Pro Wireless", BatteryKind.Headset, true, 0x12E0, 0x12E5, 0x225D);

            // Nova Pro Omni GameHub: report 1 on FFC0:0001; it also pushes report 7, which goes by.
            VendorProto omni = P("SteelSeries base station", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFC0 && h.Usage == 1 && h.InLen >= 16 && h.OutLen >= 2 && IfaceStarts(h, "mi_03");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x01, 0xB0 }, 1000, ParseOmni);
            });
            Add(l, omni, 0x1038, "SteelSeries Arctis Nova Pro Omni", BatteryKind.Headset, true, 0x2290, 0x2270);

            // Arctis 1 / 1 Xbox / 7P / 7X: 06 12 (BatTray sends the Arctis 7's 06 18).
            VendorProto a1 = P("SteelSeries Arctis", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF43 && h.Usage == 0x0202 && IfaceStarts(h, "mi_03");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x06, 0x12 }, 800, delegate(byte[] f)
                {
                    if (f.Length < 4 || f[0] != 0x06 || f[1] != 0x12) return null;
                    if (f[2] == 0x01) return VendorLevel.Sleeping();
                    return VendorLevel.Of(Math.Min(100, (int)f[3]), Unk);
                });
            });
            Add(l, a1, 0x1038, "SteelSeries Arctis 1 Wireless", BatteryKind.Headset, true, 0x12B3, 0x12B6);
            Add(l, a1, 0x1038, "SteelSeries Arctis 7P", BatteryKind.Headset, true, 0x12D5);
            Add(l, a1, 0x1038, "SteelSeries Arctis 7X", BatteryKind.Headset, true, 0x12D7);

            // Arctis 7: is the headset connected (06 14), then the level (06 18) - in byte 2, not 3.
            VendorProto a7 = P("SteelSeries Arctis", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF43 && h.Usage == 0x0202 && IfaceStarts(h, "mi_05");
            }, delegate(IVendorPort p, VendorModel m)
            {
                byte[] link = VendorIo.Ask(p, new byte[] { 0x06, 0x14 }, 800, delegate(byte[] f) { return f[0] == 0x06 && f[1] == 0x14; });
                if (link != null && link[2] != 0x03) return VendorLevel.Sleeping();
                return VendorIo.Query(p, new byte[] { 0x06, 0x18 }, 800, delegate(byte[] f)
                {
                    if (f.Length < 3 || f[0] != 0x06 || f[1] != 0x18) return null;
                    return VendorLevel.Of(Math.Min(100, (int)f[2]), Unk);
                });
            });
            Add(l, a7, 0x1038, "SteelSeries Arctis 7", BatteryKind.Headset, true, 0x1260, 0x12AD);

            // Arctis 9: 00 20 on interface 0, a raw value from 0x64 to 0x9A (BatTray: a different
            // protocol altogether).
            VendorProto a9 = P("SteelSeries Arctis 9", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage >= 0xFF00 && h.OutLen >= 2 && h.InLen >= 6 && IfaceStarts(h, "mi_00");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x00, 0x20 }, 800, ParseArctis9);
            });
            Add(l, a9, 0x1038, "SteelSeries Arctis 9", BatteryKind.Headset, true, 0x12C2, 0x12C4);

            // Aerox and Prime mice: 92 on the cable, D2 through the receiver. SteelSeries GG asks the
            // same receiver, which answers only the latest question: asked again every 100 ms for a
            // second until the answer is ours.
            VendorProto aerox = P("SteelSeries mouse", "SteelSeries", delegate(HidInfo h)
            {
                return h.UsagePage >= 0xFF00 && h.OutLen >= 32 && h.InLen >= 32 && IfaceStarts(h, "mi_03");
            }, AskAerox);
            Action<string, ushort, ushort, int> mouse = delegate(string name, ushort rx, ushort cable, int variant)
            {
                Add(l, aerox, 0x1038, "SteelSeries " + name, BatteryKind.Mouse, true, rx).Variant = variant;
                Add(l, aerox, 0x1038, "SteelSeries " + name, BatteryKind.Mouse, false, cable).Variant = variant;
            };
            mouse("Aerox 3 Wireless", 0x1838, 0x183A, 0);
            mouse("Aerox 3 Wireless", 0x1878, 0x187A, 0);
            mouse("Aerox 5 Wireless", 0x1852, 0x1854, 0);
            mouse("Aerox 5 Wireless", 0x185C, 0x185E, 0);
            mouse("Aerox 5 Wireless", 0x1860, 0x1862, 0);
            mouse("Aerox 9 Wireless", 0x1858, 0x185A, 0);
            mouse("Aerox 9 Wireless", 0x1874, 0x1876, 0);
            mouse("Prime Wireless", 0x1840, 0x1842, 0);
            mouse("Prime Mini Wireless", 0x1848, 0x184A, 0);
            mouse("Aerox 3 Wireless Gen 2", 0x1890, 0x1892, 1);

            // Rival 3 Wireless (AAA cells) and Rival 650 Wireless: AA 01.
            VendorProto rival = P("SteelSeries mouse", "SteelSeries", delegate(HidInfo h)
            {
                bool iface = h.Pid == 0x1726 || h.Pid == 0x172B ? IfaceStarts(h, "mi_00") : IfaceStarts(h, "mi_03");
                return h.UsagePage >= 0xFF00 && h.OutLen >= 3 && h.InLen >= 4 && iface;
            }, delegate(IVendorPort p, VendorModel m)
            {
                bool aaa = m.Variant == 1;
                return VendorIo.Query(p, new byte[] { 0x00, 0xAA, 0x01 }, 1000, delegate(byte[] f)
                {
                    if (f.Length < 4 || f[0] != 0x00 || f[1] > 100 || f[3] > 1) return null;
                    if (f[1] == 0 && f[3] == 0) return VendorLevel.Sleeping();
                    return VendorLevel.Of(f[1], aaa ? Dis : f[3] == 1 ? VendorLevel.Powered(f[1]) : Dis);
                });
            });
            Add(l, rival, 0x1038, "SteelSeries Rival 3 Wireless", BatteryKind.Mouse, true, 0x1830).Variant = 1;
            Add(l, rival, 0x1038, "SteelSeries Rival 3 Wireless Gen 2", BatteryKind.Mouse, true, 0x1872);
            Add(l, rival, 0x1038, "SteelSeries Rival 650 Wireless", BatteryKind.Mouse, true, 0x1726);
            Add(l, rival, 0x1038, "SteelSeries Rival 650 Wireless", BatteryKind.Mouse, false, 0x172B);
        }

        // 00 B0 ..: the layouts differ by firmware family.
        internal static VendorLevel? ParseNova(byte[] f, int v)
        {
            if (f.Length < 8 || f[0] != 0x00 || f[1] != 0xB0) return null;
            switch (v)
            {
                case NovaPct:
                case NovaSteps:
                {
                    // [2] link (3 = the headset is there), [3] level, [4] 0 offline, 1 / 2 charging.
                    if (f[4] == 0x00 || f[2] < 0x03) return VendorLevel.Sleeping();
                    bool chg = f[4] == 0x01 || f[4] == 0x02;
                    if (v == NovaSteps)
                    {
                        if (f[3] > 4) return null;
                        int q = f[3] * 25;
                        return VendorLevel.Coarse(q, chg ? VendorLevel.Powered(q) : Dis);
                    }
                    if (f[3] > 100) return null;
                    return VendorLevel.Of(f[3], chg ? VendorLevel.Powered(f[3]) : Dis);
                }
                case Nova5:
                    // [2] 2 = offline, [4] the level, [5] 1 = charging.
                    if (f[2] == 0x02) return VendorLevel.Sleeping();
                    if (f[4] > 100) return null;
                    return VendorLevel.Of(f[4], f[5] == 0x01 ? VendorLevel.Powered(f[4]) : Dis);
                case Arctis7Plus:
                {
                    // [2] 1 = offline, [3] steps of 25 %, [4] 1 = charging (BatTray reads it as the
                    // Nova 7's, and shows a 7+ on battery as asleep).
                    if (f[2] == 0x01) return VendorLevel.Sleeping();
                    if (f[3] > 4) return null;
                    int q = f[3] * 25;
                    return VendorLevel.Coarse(q, f[4] == 0x01 ? VendorLevel.Powered(q) : Dis);
                }
                case GameBuds:
                {
                    // [4] / [5] each bud: 3 out of the case; [6] / [7] their levels.
                    bool left = f[4] == 0x03, right = f[5] == 0x03;
                    if (!left && !right) return VendorLevel.Sleeping();
                    if ((left && f[6] > 100) || (right && f[7] > 100)) return null;
                    VendorLevel r = VendorLevel.Of(0, Unk);
                    if (left) r.Left = f[6];
                    if (right) r.Right = f[7];
                    r.Percent = Math.Min(r.Left ?? 100, r.Right ?? 100);
                    return r;
                }
            }
            return null;
        }

        // 06 B0 .. [6] the level in eighths, [15] 1 offline, 2 on the cable, 8 on battery.
        internal static VendorLevel? ParseNovaPro(byte[] f)
        {
            if (f.Length < 16 || f[0] != 0x06 || f[1] != 0xB0) return null;
            if (f[15] == 0x01) return VendorLevel.Sleeping();
            if (f[6] > 8) return null;
            int pct = (f[6] * 100 + 4) / 8;
            return VendorLevel.Coarse(pct, f[15] == 0x02 ? VendorLevel.Powered(pct) : f[15] == 0x08 ? Dis : Unk);
        }

        internal static VendorLevel? ParseOmni(byte[] f)
        {
            if (f.Length < 16 || f[0] != 0x01 || f[1] != 0xB0) return null;
            if (f[15] == 0x01) return VendorLevel.Sleeping();
            if (f[6] > 100) return null;
            int pct = f[6] >= 99 ? 100 : f[6];
            return VendorLevel.Of(pct, f[15] == 0x02 ? VendorLevel.Powered(pct) : Dis);
        }

        // 00 AA 01 .. [4] raw 0x64..0x9A, [5] 1 = charging; 00 55 or 00 03: the headset is off.
        internal static VendorLevel? ParseArctis9(byte[] f)
        {
            if (f.Length < 6 || f[0] != 0x00) return null;
            if (f[1] == 0x55 || f[1] == 0x03) return VendorLevel.Sleeping();
            if (f[1] != 0xAA || f[2] != 0x01) return null;
            int pct = Math.Max(0, Math.Min(100, (f[4] - 0x64) * 100 / (0x9A - 0x64)));
            return VendorLevel.Coarse(pct, f[5] == 0x01 ? VendorLevel.Powered(pct) : Dis);
        }

        private static VendorLevel? AskAerox(IVendorPort p, VendorModel m)
        {
            byte cmd = m.Receiver ? (byte)0xD2 : (byte)0x92;
            bool gen2 = m.Variant == 1, receiver = m.Receiver;
            for (int i = 0; i < 10; i++)
            {
                VendorLevel? r = VendorIo.Query(p, new byte[] { 0x00, cmd }, 100, delegate(byte[] f) { return ParseAerox(f, cmd, gen2, receiver); });
                if (r.HasValue) return r;
            }
            return null;
        }

        // Answer 00 <cmd> <v>: bit 7 charging, v & 0x7F 1..21 in steps of 5 % (0 asleep). The Aerox 3
        // Gen 2: <state 0..2> <percent | FF not measured yet>. 00 40 FF: the receiver cannot reach it.
        internal static VendorLevel? ParseAerox(byte[] f, byte cmd, bool gen2, bool receiver)
        {
            if (f.Length < 4 || f[0] != 0x00) return null;
            if (f[1] == 0x40 && f[2] == 0xFF) return VendorLevel.Sleeping();
            if (f[1] != cmd) return null;
            if (gen2)
            {
                if (f[2] > 2) return null;
                if (receiver && f[2] == 0 && f[3] == 0) return VendorLevel.Sleeping();
                if (f[3] == 0xFF) return VendorLevel.Of(-1, f[2] == 0 ? Dis : Chg);
                if (f[3] > 100) return null;
                return VendorLevel.Of(f[3], f[2] == 2 ? Full : f[2] == 1 ? VendorLevel.Powered(f[3]) : Dis);
            }
            int s = f[2] & 0x7F;
            if (s == 0) return VendorLevel.Sleeping();
            if (s > 21) return null;
            int pct = (s - 1) * 5;
            return VendorLevel.Coarse(pct, (f[2] & 0x80) != 0 ? VendorLevel.Powered(pct) : Dis);
        }

        // ---- Corsair -----------------------------------------------------------------------------------

        private static void AddCorsair(List<VendorModel> l)
        {
            // Void, Void Pro, Void Elite, HS70 wireless: C9 64 asks for status report 0x64. The wired
            // versions have no battery and are not asked.
            VendorProto voidP = P("Corsair Void status", "Corsair", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFC5 && h.Usage == 1 && h.OutLen >= 2 && h.InLen >= 5 && IfaceStarts(h, "mi_03");
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0xC9, 0x64 }, 1200, ParseVoid);
            });
            Add(l, voidP, 0x1B1C, "Corsair Void Wireless", BatteryKind.Headset, true, 0x0A0C, 0x0A2B, 0x1B23, 0x1B25, 0x1B27);
            Add(l, voidP, 0x1B1C, "Corsair Void Pro Wireless", BatteryKind.Headset, true, 0x0A14, 0x0A16, 0x0A1A);
            Add(l, voidP, 0x1B1C, "Corsair Void Elite Wireless", BatteryKind.Headset, true, 0x0A51, 0x0A55, 0x0A75);
            Add(l, voidP, 0x1B1C, "Corsair HS70 Wireless", BatteryKind.Headset, true, 0x0A38);
            Add(l, voidP, 0x1B1C, "Corsair HS70 Pro Wireless", BatteryKind.Headset, true, 0x0A4F);

            // "Bragi": GET a property (02), never SET (01) - above all not the software mode, which
            // takes the device away from iCUE. Replies do not say which property they answer, so
            // values are range-checked, and asked only every five minutes.
            VendorProto bragi = P("Corsair Bragi", "Corsair", delegate(HidInfo h)
            {
                bool len = (h.OutLen == 64 || h.OutLen == 65) && (h.InLen == 64 || h.InLen == 65);
                return len && (h.UsagePage == 0xFF42 || (h.UsagePage >= 0xFF00 && IfaceStarts(h, "mi_04")));
            }, AskBragi);
            bragi.EveryMin = 5;
            Action<string, BatteryKind, bool, int, ushort[]> b = delegate(string name, BatteryKind kind, bool rx, int framing, ushort[] pids)
            {
                VendorModel m = Add(l, bragi, 0x1B1C, name, kind, rx, pids);
                m.Variant = framing;
            };
            b("Corsair wireless device", BatteryKind.Mouse, true, 0, new ushort[] { 0x1BA6, 0x1BDC, 0x2B00 });   // Slipstream receivers
            b("Corsair Dark Core RGB Pro", BatteryKind.Mouse, true, 0, new ushort[] { 0x1B81 });
            b("Corsair Dark Core RGB Pro", BatteryKind.Mouse, false, 0, new ushort[] { 0x1B80 });
            b("Corsair Dark Core RGB Pro SE", BatteryKind.Mouse, true, 0, new ushort[] { 0x1B7F });
            b("Corsair Dark Core RGB Pro SE", BatteryKind.Mouse, false, 0, new ushort[] { 0x1B7E });
            b("Corsair Ironclaw RGB Wireless", BatteryKind.Mouse, true, 0, new ushort[] { 0x1B66 });
            b("Corsair Ironclaw RGB Wireless", BatteryKind.Mouse, false, 0, new ushort[] { 0x1B4C });
            b("Corsair Harpoon RGB Wireless", BatteryKind.Mouse, true, 0, new ushort[] { 0x1B65 });
            b("Corsair Harpoon RGB Wireless", BatteryKind.Mouse, false, 0, new ushort[] { 0x1B5E });
            b("Corsair M65 RGB Ultra Wireless", BatteryKind.Mouse, false, 0, new ushort[] { 0x1BB5 });
            b("Corsair Scimitar Elite Wireless", BatteryKind.Mouse, false, 0, new ushort[] { 0x1BE3 });
            b("Corsair M75 Wireless", BatteryKind.Mouse, false, 0, new ushort[] { 0x1BF1 });
            b("Corsair Ironclaw Wireless SE", BatteryKind.Mouse, false, 0, new ushort[] { 0x2B32 });
            b("Corsair Scimitar Elite Wireless SE", BatteryKind.Mouse, false, 0, new ushort[] { 0x2B22 });
            b("Corsair Virtuoso XT", BatteryKind.Headset, true, 0, new ushort[] { 0x0A64 });
            b("Corsair Virtuoso XT", BatteryKind.Headset, false, 0, new ushort[] { 0x0A62 });
            b("Corsair Virtuoso SE", BatteryKind.Headset, true, 0, new ushort[] { 0x0A3E });
            b("Corsair Virtuoso SE", BatteryKind.Headset, true, 0, new ushort[] { 0x0A3D });   // on its cable, it answers as a receiver
            b("Corsair Void Wireless V2", BatteryKind.Headset, true, 0, new ushort[] { 0x2A08 });
            b("Corsair Virtuoso MAX Wireless", BatteryKind.Headset, true, 0, new ushort[] { 0x2A02 });
            b("Corsair HS80 MAX Wireless", BatteryKind.Headset, true, 0, new ushort[] { 0x0A97 });
            b("Corsair HS80 RGB Wireless", BatteryKind.Headset, true, 0, new ushort[] { 0x0A6B });
        }

        // Report 0x64: [2] the level (bits 0-6), [3] 0xB1 = a wireless headset connected (0x10 a wired
        // one), [4] 0 none, 1-3 on battery, 4 full, 5 charging - BatTray calls 4 "charging" too and
        // shows a charging headset as full: while charging the level reads about 54 too high, so it
        // is not shown then.
        internal static VendorLevel? ParseVoid(byte[] f)
        {
            if (f.Length < 5 || f[0] != 0x64) return null;
            if (f[3] != 0xB1 || f[4] == 0) return VendorLevel.Sleeping();
            int pct = Math.Min(100, f[2] & 0x7F);
            switch (f[4])
            {
                case 1: case 2: case 3: return VendorLevel.Of(pct, Dis);
                case 4: return VendorLevel.Of(100, Full);
                case 5: return VendorLevel.Of(-1, Chg);
            }
            return null;
        }

        // The three framings: plain (unnumbered, mice and receivers), numbered 02 / 01 (Virtuoso), and
        // unnumbered with a 02 prefix (Void V2, Virtuoso MAX, HS80 MAX).
        internal const int BragiPlain = 0, BragiNumbered = 1, BragiPrefixed = 2;

        internal static byte[] BragiRequest(int framing, byte target, byte prop)
        {
            switch (framing)
            {
                case BragiNumbered: return new byte[] { 0x02, target, 0x02, prop };
                case BragiPrefixed: return new byte[] { 0x00, 0x02, target, 0x02, prop };
                default: return new byte[] { 0x00, target, 0x02, prop };
            }
        }

        // The status (0 ok) and the little-endian value; false when the frame is not an answer to a
        // GET from this target.
        internal static bool BragiReply(byte[] f, int framing, byte target, out int status, out int value)
        {
            status = -1; value = 0;
            int o;
            bool from;
            switch (framing)
            {
                case BragiNumbered:
                    if (f.Length < 8 || f[0] != 0x01 || f[2] != 0x02) return false;
                    from = f[1] == (target & 0x07) || f[1] == (target == 0x08 ? 0 : 1);
                    o = 3;
                    break;
                case BragiPrefixed:
                    if (f.Length < 9 || f[0] != 0x00 || f[1] != 0x01 || f[3] != 0x02) return false;
                    from = f[2] == (target & 0x07) || f[2] == (target == 0x08 ? 0 : 1);
                    o = 4;
                    break;
                default:
                    if (f.Length < 8 || f[0] != 0x00 || f[2] != 0x02) return false;
                    from = f[1] == target || f[1] == (target & 0x07);
                    o = 3;
                    break;
            }
            if (!from) return false;
            status = f[o];
            value = f[o + 1] | f[o + 2] << 8 | f[o + 3] << 16;
            return true;
        }

        private static bool BragiGet(IVendorPort p, int framing, byte target, byte prop, out int value)
        {
            int status = -1, v = 0;
            byte[] f = VendorIo.Ask(p, BragiRequest(framing, target, prop), 400, delegate(byte[] r) { return BragiReply(r, framing, target, out status, out v); });
            value = v;
            return f != null && status == 0;
        }

        private static readonly Dictionary<int, string> BragiNames = new Dictionary<int, string>
        {
            { 0x1B7E, "Corsair Dark Core RGB Pro SE" }, { 0x1B80, "Corsair Dark Core RGB Pro" }, { 0x1B4C, "Corsair Ironclaw RGB Wireless" },
            { 0x1B5E, "Corsair Harpoon RGB Wireless" }, { 0x1BB5, "Corsair M65 RGB Ultra Wireless" }, { 0x1BE3, "Corsair Scimitar Elite Wireless" },
            { 0x1BF1, "Corsair M75 Wireless" }, { 0x2B32, "Corsair Ironclaw Wireless SE" }, { 0x2B22, "Corsair Scimitar Elite Wireless SE" },
        };

        private static VendorLevel? AskBragi(IVendorPort p, VendorModel m)
        {
            // The framing: numbered on a 64-byte collection; on a 65-byte one plain, else prefixed.
            List<int> framings = p.Info.OutLen == 64 ? new List<int> { BragiNumbered } : new List<int> { BragiPlain, BragiPrefixed };
            foreach (int framing in framings)
            {
                List<byte> targets = new List<byte>();
                if (m.Receiver)
                {
                    int bits;
                    if (BragiGet(p, framing, 0x08, 0x36, out bits) && (bits & 0xFE) != 0)
                    {
                        for (int i = 1; i <= 7; i++) if ((bits & (1 << i)) != 0) targets.Add((byte)(0x08 | i));
                    }
                    else targets.AddRange(new byte[] { 0x09, 0x0A, 0x0B });
                }
                else targets.Add(0x08);
                bool answered = false;
                foreach (byte target in targets)
                {
                    int raw = 0;
                    bool got = false;
                    for (int attempt = 0; attempt < 3 && !got; attempt++)
                    {
                        int v;
                        if (!BragiGet(p, framing, target, 0x0F, out v)) break;
                        answered = true;
                        if (v >= 1 && v <= 1000) { raw = v; got = true; }
                    }
                    if (!got) continue;
                    int pct = Math.Min(100, (raw + 5) / 10);
                    ChargeState s = Unk;
                    int st;
                    if (BragiGet(p, framing, target, 0x10, out st))
                        s = st == 1 ? VendorLevel.Powered(pct) : st == 2 ? Dis : st == 3 ? Full : Unk;
                    VendorLevel r = VendorLevel.Of(pct, s);
                    int pid;
                    if (m.Receiver && BragiGet(p, framing, target, 0x12, out pid))
                    {
                        string name;
                        if (BragiNames.TryGetValue(pid & 0xFFFF, out name)) r.Name = name;
                    }
                    return r;
                }
                if (answered) return m.Receiver ? VendorLevel.Sleeping() : (VendorLevel?)null;
            }
            return null;
        }

        // ---- HyperX -----------------------------------------------------------------------------------

        private static void AddHyperX(List<VendorModel> l)
        {
            // Cloud II Wireless (HP), Cloud Stinger 2, Cloud Flight for PlayStation: 06 FF BB <cmd>.
            VendorProto c2 = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF90 && h.Usage == 0x0303 && h.OutLen >= 5 && h.InLen >= 8;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return CloudSequence(p, delegate(byte cmd) { return new byte[] { 0x06, 0xFF, 0xBB, cmd }; },
                    delegate(byte[] f, byte cmd) { return f.Length >= 8 && f[0] == 0x06 && f[1] == 0xFF && f[2] == 0xBB && f[3] == cmd; }, false);
            });
            Add(l, c2, 0x03F0, "HyperX Cloud II Wireless", BatteryKind.Headset, true, 0x0696, 0x018B);
            Add(l, c2, 0x03F0, "HyperX Cloud Stinger 2 Wireless", BatteryKind.Headset, true, 0x0D93);
            Add(l, c2, 0x03F0, "HyperX Cloud Flight", BatteryKind.Headset, true, 0x0C8C);

            // Cloud II Wireless (Kingston) and Cloud Flight S: a 62-byte frame, the answer in report
            // 0x0B; the receiver wants a read of report 6 first, and takes one question per handle.
            // BatTray sends it the HP frame, which it never answers.
            VendorProto c2k = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF13 && h.Usage == 1 && h.OutLen == 62 && h.InLen >= 8;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return CloudSequence(p, delegate(byte cmd)
                {
                    return new byte[] { 0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68, 0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB, cmd };
                }, delegate(byte[] f, byte cmd) { return f.Length >= 8 && f[0] == 0x0B && f[2] == 0xBB && f[3] == cmd; }, true);
            });
            Add(l, c2k, 0x0951, "HyperX Cloud II Wireless", BatteryKind.Headset, true, 0x1718);
            Add(l, c2k, 0x0951, "HyperX Cloud Flight S", BatteryKind.Headset, true, 0x16EA, 0x16EB);

            // Cloud Alpha Wireless: 21 BB <cmd>.
            VendorProto alpha = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage >= 0xFF00 && h.OutLen >= 4 && h.InLen >= 4;
            }, delegate(IVendorPort p, VendorModel m)
            {
                Func<byte, byte[]> ask = delegate(byte cmd)
                {
                    return VendorIo.Ask(p, new byte[] { 0x21, 0xBB, cmd }, 1000, delegate(byte[] f) { return f[0] == 0x21 && f[1] == 0xBB && f[2] == cmd; });
                };
                byte[] link = ask(0x03);
                if (link != null && link[3] == 0x01) return VendorLevel.Sleeping();
                byte[] bat = ask(0x0B);
                if (bat == null || bat[3] > 100) return null;
                byte[] chg = ask(0x0C);
                ChargeState s = chg == null ? Unk : chg[3] == 1 ? Chg : chg[3] == 2 ? Full : Dis;
                return VendorLevel.Of(bat[3], s == Chg ? VendorLevel.Powered(bat[3]) : s);
            });
            Add(l, alpha, 0x03F0, "HyperX Cloud Alpha Wireless", BatteryKind.Headset, true, 0x098D);

            // Cloud III Wireless and Cloud II Core Wireless: report 0x66; 82 link, 8A charging (in
            // byte 2 - BatTray reads byte 4), 89 battery.
            VendorProto c3 = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage >= 0xFF00 && h.OutLen >= 62 && h.InLen >= 62 && h.OutLen <= 65;
            }, delegate(IVendorPort p, VendorModel m)
            {
                Func<byte, byte[]> ask = delegate(byte cmd)
                {
                    return VendorIo.Ask(p, new byte[] { 0x66, cmd }, 800, delegate(byte[] f) { return f[0] == 0x66 && f[1] == cmd; });
                };
                byte[] link = ask(0x82);
                if (link != null && link[2] == 0) return VendorLevel.Sleeping();
                byte[] chg = ask(0x8A);
                byte[] bat = ask(0x89);
                if (bat == null) return null;
                if (bat[2] == 0 && bat[3] == 0 && bat[4] == 0) return VendorLevel.Sleeping();
                if (bat[4] > 100) return null;
                ChargeState s = chg == null ? Unk : chg[2] == 1 ? VendorLevel.Powered(bat[4]) : chg[2] == 2 ? Full : Dis;
                return VendorLevel.Of(bat[4], s);
            });
            Add(l, c3, 0x03F0, "HyperX Cloud III Wireless", BatteryKind.Headset, true, 0x05B7, 0x0C9D, 0x0FCC);
            Add(l, c3, 0x03F0, "HyperX Cloud II Core Wireless", BatteryKind.Headset, true, 0x069F, 0x0995, 0x0795);

            // Cloud III S Wireless and Cloud Stinger 3: report 0x0C with byte 3 = 01, READ (00 would be
            // a write: power-off time, EQ...). Its notifications (report 0x0D) count too.
            VendorProto c3s = P("HyperX Cloud III S", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage == 0x01C0 && h.Usage == 1 && h.InLen == 64 && h.OutLen == 64 && IfaceStarts(h, "mi_03");
            }, AskCloud3S);
            Add(l, c3s, 0x03F0, "HyperX Cloud III S Wireless", BatteryKind.Headset, true, 0x06BE, 0x02CC);
            Add(l, c3s, 0x03F0, "HyperX Cloud Stinger 3 Wireless", BatteryKind.Headset, true, 0x03C6);

            // Cloud Alpha 2 Wireless (its control chip, not the audio one): 52 01 link, 50 02 battery,
            // the command byte being the report ID.
            VendorProto a2 = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF13 && h.Usage == 0xFF00 && h.OutLen >= 64 && h.InLen >= 8 && IfaceStarts(h, "mi_02");
            }, delegate(IVendorPort p, VendorModel m)
            {
                bool pre = p.Info.OutLen >= 65;
                Func<byte, byte, byte[]> ask = delegate(byte cmd, byte sub)
                {
                    byte[] q = pre ? new byte[] { 0x00, cmd, sub } : new byte[] { cmd, sub };
                    byte[] f = VendorIo.Ask(p, q, 1000, delegate(byte[] r)
                    {
                        int o = pre && r[0] == 0x00 ? 1 : 0;
                        return r[o] == cmd + 1 && r[o + 1] == sub;
                    });
                    if (f == null) return null;
                    int s = pre && f[0] == 0x00 ? 1 : 0;
                    byte[] t = new byte[f.Length - s];
                    Array.Copy(f, s, t, 0, t.Length);
                    return t;
                };
                byte[] link = ask(0x52, 0x01);
                if (link != null && link[2] == 0) return VendorLevel.Sleeping();
                byte[] bat = ask(0x50, 0x02);
                if (bat == null || bat[2] > 100) return null;
                return VendorLevel.Of(bat[2], bat[3] == 0x01 ? VendorLevel.Powered(bat[2]) : Dis);
            });
            Add(l, a2, 0x03F0, "HyperX Cloud Alpha 2 Wireless", BatteryKind.Headset, true, 0x08BE);

            // Cloud Flight: 21 FF 05 gives the cell voltage; above 4107 mV it is charging and the
            // voltage says nothing about the level (BatTray shows 99 % then).
            VendorProto flight = P("HyperX headset query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage >= 0xFF00 && h.OutLen >= 3 && h.InLen >= 5;
            }, delegate(IVendorPort p, VendorModel m)
            {
                return VendorIo.Query(p, new byte[] { 0x21, 0xFF, 0x05 }, 1000, ParseFlight);
            });
            Add(l, flight, 0x0951, "HyperX Cloud Flight", BatteryKind.Headset, true, 0x16C4, 0x1723, 0x1749);
            Add(l, flight, 0x03F0, "HyperX Cloud Flight", BatteryKind.Headset, true, 0x0E90);

            // Cloud Stinger Core Wireless family: two fixed query frames as feature reports (from
            // HyperBatteryMonitor, on hardware); nothing else is known on this channel.
            VendorProto stc = P("HyperX feature query", "HyperX", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF00 && h.Usage == 1 && h.FeatLen >= 32;
            }, AskStingerCore);
            Add(l, stc, 0x03F0, "HyperX Cloud Stinger Core Wireless", BatteryKind.Headset, true, 0x0A93, 0x0B93, 0x0A8E);
            Add(l, stc, 0x0951, "HyperX Cloud Stinger Core Wireless", BatteryKind.Headset, true, 0x170B, 0x1713, 0x173F);
        }

        // Link (01), battery (02), charge state (03): the HP and the Kingston framing alike.
        private static VendorLevel? CloudSequence(IVendorPort p, Func<byte, byte[]> frame, Func<byte[], byte, bool> mine, bool kingston)
        {
            Func<byte, byte[]> ask = delegate(byte cmd)
            {
                if (kingston)
                {
                    p.Reopen();
                    byte[] prime = new byte[Math.Max(8, p.Info.InLen)];
                    prime[0] = 0x06;
                    p.GetInput(prime);
                }
                return VendorIo.Ask(p, frame(cmd), 1000, delegate(byte[] f) { return mine(f, cmd); });
            };
            byte[] link = ask(0x01);
            if (link != null && link[4] != 1 && link[4] != 4) return VendorLevel.Sleeping();
            byte[] bat = ask(0x02);
            if (bat == null || bat[7] > 100) return null;
            if (bat[7] == 0) return VendorLevel.Sleeping();
            byte[] chg = ask(0x03);
            ChargeState s = chg == null ? Unk : chg[4] == 1 ? VendorLevel.Powered(bat[7]) : chg[4] == 2 ? Full : chg[4] == 0 ? Dis : Unk;
            return VendorLevel.Of(bat[7], s);
        }

        internal static byte[] Cloud3SRequest(byte op)
        {
            return new byte[] { 0x0C, 0x02, 0x03, 0x01, 0x00, op };   // byte 3: 01 READ - never anything else
        }

        private static VendorLevel? AskCloud3S(IVendorPort p, VendorModel m)
        {
            int level = -1, charge = -1;
            Func<byte, int, int> ask = delegate(byte op, int ms)
            {
                byte[] q = VendorIo.Out(p, Cloud3SRequest(op));
                if (q == null || !p.Write(q)) { p.Note("not sent"); return -1; }
                int value = -1;
                VendorIo.Hear(p, ms, delegate(byte[] f)
                {
                    if (f.Length < 7) return false;
                    if (f[0] == 0x0D && f[1] == 0x02 && f[2] == 0x03 && f[3] == 0x00)
                    {
                        // A notification on the way: kept.
                        if (f[4] == 1 && f[5] <= 100) level = f[5];
                        if (f[4] == 10 && f[5] <= 2) charge = f[5];
                        return false;
                    }
                    if (f[0] != 0x0C || f[1] != 0x02 || f[2] != 0x03 || f[3] != 0x01 || f[4] != 0x00 || f[5] != op) return false;
                    value = f[6];
                    return true;
                });
                return value;
            };
            int bat = ask(0x06, 1500);
            if (bat < 0 || bat == 0xFF)
            {
                int link = ask(0x02, 500);
                if (link >= 0 && link != 0x02) return VendorLevel.Sleeping();
                p.Wait(120);
                bat = ask(0x06, 1500);
            }
            if (bat >= 0 && bat <= 100) level = bat;
            if (level < 0) return null;
            int c = ask(0x48, 800);
            if (c >= 0 && c <= 2) charge = c;
            return VendorLevel.Of(level, charge == 1 ? VendorLevel.Powered(level) : charge == 2 ? Full : charge == 0 ? Dis : Unk);
        }

        // 21 FF 05 <mV big-endian>.
        internal static VendorLevel? ParseFlight(byte[] f)
        {
            if (f.Length < 5 || f[0] != 0x21 || f[1] != 0xFF || f[2] != 0x05) return null;
            int mv = f[3] << 8 | f[4];
            if (mv == 0) return VendorLevel.Sleeping();
            if (mv > 4107) return VendorLevel.Of(-1, Chg);
            return VendorLevel.Coarse(FlightPercent(mv), Dis);
        }

        // HyperHeadset's table: the highest step the voltage reaches.
        internal static int FlightPercent(int mv)
        {
            int[] steps = { 3328, 3584, 3674, 3704, 3732, 3744, 3754, 3764, 3774, 3784, 3794, 3804, 3824, 3840, 3860, 3890, 3910, 3940, 3960, 3970 };
            int pct = 0;
            for (int i = 0; i < steps.Length; i++) if (mv >= steps[i]) pct = (i + 1) * 5;
            return pct;
        }

        internal static readonly byte[] StingerLink = { 0xFF, 0x07, 0x00, 0xFD, 0x04, 0x00, 0x00, 0x02, 0x82, 0x03, 0x05, 0x29, 0x0F, 0x00, 0x00, 0x03, 0x68, 0x10, 0x00, 0x00 };
        internal static readonly byte[] StingerBattery = { 0xFF, 0x07, 0x00, 0xFD, 0x04, 0x0C, 0xF1, 0x02, 0x01, 0x04, 0xF0, 0x0C };

        private static VendorLevel? AskStingerCore(IVendorPort p, VendorModel m)
        {
            if (!p.SetFeature(VendorIo.Pad(StingerBattery, p.Info.FeatLen))) { p.Note("set feature failed"); return null; }
            p.Note("set feature FF 07 00 FD 04 0C F1 02");
            for (int i = 0; i < 10; i++)
            {
                p.Wait(20);
                byte[] f = VendorIo.GetFeature(p, 0xFF, p.Info.FeatLen);
                VendorLevel? r = ParseStingerCore(f);
                if (r.HasValue) return r;
            }
            return null;
        }

        // FF 12 05 .. [9] 3 on battery, 5 charging, 6 full; [11..12] mV little-endian. The previous
        // answer (FF 01 00) may come first and is skipped.
        internal static VendorLevel? ParseStingerCore(byte[] f)
        {
            if (f == null || f.Length < 13 || f[0] != 0xFF || f[1] != 0x12 || f[2] != 0x05) return null;
            int mv = f[11] | f[12] << 8;
            if (f[9] == 0x06) return VendorLevel.Coarse(100, Full);
            if (f[9] != 0x03 && f[9] != 0x05) return null;
            bool chg = f[9] == 0x05;
            int[] curve = chg ? new int[] { 4130, 4090, 4050, 4000, 3967, 3946, 3930, 3916, 3871, 3831, 3400 }
                              : new int[] { 4121, 4042, 3954, 3905, 3838, 3785, 3763, 3738, 3700, 3651, 3517 };
            if (mv < 3000 || mv > 4400) return null;
            int pct = 0;
            for (int i = 0; i < curve.Length; i++) if (mv >= curve[i]) { pct = 100 - i * 10; break; }
            return VendorLevel.Coarse(pct, chg ? VendorLevel.Powered(pct) : Dis);
        }
    }
}
