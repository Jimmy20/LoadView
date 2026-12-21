using System;
using System.Collections.Generic;

namespace LoadView
{
    // Razer, ASUS ROG / TUF, and two families of 2.4 GHz receivers (SONiX keyboard dongles, Meetion).
    // Razer's protocol and device list follow OpenRazer (the long-standing Linux driver) where it and
    // BatTray differ - BatTray asks several models with the wrong transaction ID, and on a 2.4 GHz
    // keyboard that one addresses the mouse paired to the same receiver, so it can show the mouse's
    // battery under the keyboard's name. ASUS follows G-Helper and libratbag.
    internal static partial class VendorCatalog
    {
        private static void AddGaming(List<VendorModel> l)
        {
            AddRazer(l);
            AddAsus(l);
            AddDongles(l);
        }

        // ---- Razer ----------------------------------------------------------------------------------
        //
        // A 90-byte feature report: status, transaction ID, size, command class and ID, arguments,
        // an XOR of bytes 3..88. Only "get" commands (bit 7 of the ID set): battery 07 80, charging
        // 07 84. Razer Synapse uses the same mailbox, so the answer is checked against the question,
        // waited for briefly and read again rather than asked again; someone else's answer is not a
        // failure. Not the headsets: they speak other protocols, some only after a mode switch.

        internal sealed class RazerInfo
        {
            public byte Tx;             // transaction ID: which device on the receiver, by model
            public int WaitMs;          // between question and first read
            public int BudgetMs;
            public bool Charging;       // has a rechargeable battery (not AA cells)
            public bool Keyboard;
        }

        private static readonly Dictionary<string, byte> RazerTxFound = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private static void AddRazer(List<VendorModel> l)
        {
            VendorProto razer = P("Razer protocol", "Razer", delegate(HidInfo h) { return h.FeatLen == 91; }, AskRazer);

            // Mice: wired PID, wireless PID (receiver or the mouse's own dongle), name, transaction ID,
            // wait (ms), rechargeable. -1 where there is no such PID.
            RazerMouse(l, razer, "Mamba (2012)", 0x0024, 0x0025, 0xFF, 2, true);
            RazerMouse(l, razer, "Mamba", 0x0044, 0x0045, 0xFF, 2, true);
            RazerMouse(l, razer, "Lancehead", 0x0059, 0x005A, 0x3F, 2, true);
            RazerMouse(l, razer, "Lancehead Wireless", 0x0070, 0x006F, 0x1F, 31, true);
            RazerMouse(l, razer, "Mamba Wireless", 0x0073, 0x0072, 0x3F, 31, true);
            RazerMouse(l, razer, "Atheris", -1, 0x0062, 0x1F, 400, false);
            RazerMouse(l, razer, "Pro Click", 0x0080, 0x0077, 0x1F, 31, true);
            RazerMouse(l, razer, "Viper Ultimate", 0x007A, 0x007B, 0xFF, 60, true);
            RazerMouse(l, razer, "DeathAdder V2 Pro", 0x007C, 0x007D, 0x3F, 60, true);
            RazerMouse(l, razer, "Basilisk X HyperSpeed", -1, 0x0083, 0xFF, 31, false);
            RazerMouse(l, razer, "Basilisk Ultimate", 0x0086, 0x0088, 0x1F, 31, true);
            RazerMouse(l, razer, "Naga Pro", 0x008F, 0x0090, 0x1F, 31, true);
            RazerMouse(l, razer, "Orochi V2", -1, 0x0094, 0x1F, 400, false);
            RazerMouse(l, razer, "Pro Click Mini", -1, 0x009A, 0x1F, 31, true);
            RazerMouse(l, razer, "DeathAdder V2 X HyperSpeed", -1, 0x009C, 0x1F, 31, false);
            RazerMouse(l, razer, "Viper Mini SE", 0x009E, 0x009F, 0x1F, 60, true);
            RazerMouse(l, razer, "Viper V2 Pro", 0x00A5, 0x00A6, 0x1F, 31, true);
            RazerMouse(l, razer, "Naga V2 Pro", 0x00A7, 0x00A8, 0x1F, 31, true);
            RazerMouse(l, razer, "Basilisk V3 Pro", 0x00AA, 0x00AB, 0x1F, 31, true);
            RazerMouse(l, razer, "Cobra Pro", 0x00AF, 0x00B0, 0x1F, 31, true);
            RazerMouse(l, razer, "Naga V2 HyperSpeed", -1, 0x00B4, 0x1F, 31, false);
            RazerMouse(l, razer, "DeathAdder V3 Pro", 0x00B6, 0x00B7, 0x1F, 31, true);
            RazerMouse(l, razer, "Viper V3 HyperSpeed", -1, 0x00B8, 0x1F, 60, false);
            RazerMouse(l, razer, "Basilisk V3 X HyperSpeed", -1, 0x00B9, 0x1F, 31, false);
            RazerMouse(l, razer, "DeathAdder V4 Pro", 0x00BE, 0x00BF, 0x1F, 31, true);
            RazerMouse(l, razer, "Viper V3 Pro", 0x00C0, 0x00C1, 0x1F, 60, true);
            RazerMouse(l, razer, "DeathAdder V3 Pro", 0x00C2, 0x00C3, 0x1F, 31, true);
            RazerMouse(l, razer, "DeathAdder V3 HyperSpeed", 0x00C4, 0x00C5, 0x1F, 31, true);
            RazerMouse(l, razer, "Pro Click V2 Vertical", 0x00C7, 0x00C8, 0x1F, 31, true);
            RazerMouse(l, razer, "Basilisk V3 Pro 35K", 0x00CC, 0x00CD, 0x1F, 31, true);
            RazerMouse(l, razer, "Pro Click V2", 0x00D0, 0x00D1, 0x1F, 31, true);
            RazerMouse(l, razer, "Basilisk Mobile", 0x00D3, 0x00D4, 0x1F, 31, false);
            RazerMouse(l, razer, "Basilisk V3 Pro 35K", 0x00D6, 0x00D7, 0x1F, 31, true);
            RazerMouse(l, razer, "Cobra HyperSpeed", 0x00DA, 0x00DB, 0x1F, 31, true);
            RazerMouse(l, razer, "Viper V3 Pro SE", 0x00DE, 0x00DF, 0x1F, 60, true);
            RazerMouse(l, razer, "Orochi V2", -1, 0x00E0, 0x1F, 400, false);
            RazerMouse(l, razer, "Viper V4 Pro", 0x00E5, 0x00E6, 0x1F, 60, true).ForEach(m => m.PreferIface = "mi_03");
            // A shared receiver several models use: named by its product string where that names one.
            RazerMouse(l, razer, "mouse (HyperPolling)", -1, 0x00B3, 0x1F, 60, true).ForEach(m => m.NameFromProduct = true);
            // BatTray's "Viper Mini SE" IDs, which OpenRazer does not know: named by the product string.
            RazerMouse(l, razer, "mouse", 0x00AC, 0x00AD, 0x1F, 60, true).ForEach(m => m.NameFromProduct = true);

            // Keyboards: on a HyperSpeed receiver ID 0x9F is the keyboard (0x1F would be a paired
            // mouse), and the protocol lives on interface 2 or 3.
            RazerKeyboard(l, razer, "BlackWidow V3 Pro", 0x025A, 0x3F, "mi_02", false);
            RazerKeyboard(l, razer, "BlackWidow V3 Pro", 0x025C, 0x9F, "mi_02", true);
            RazerKeyboard(l, razer, "BlackWidow V3 Mini HyperSpeed", 0x0258, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "BlackWidow V3 Mini HyperSpeed", 0x0271, 0x9F, "mi_03", true);
            RazerKeyboard(l, razer, "DeathStalker V2 Pro", 0x0292, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "DeathStalker V2 Pro", 0x0290, 0x9F, "mi_02", true);
            RazerKeyboard(l, razer, "DeathStalker V2 Pro TKL", 0x0298, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "DeathStalker V2 Pro TKL", 0x0296, 0x9F, "mi_02", true);
            RazerKeyboard(l, razer, "BlackWidow V4 Mini HyperSpeed", 0x02B9, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "BlackWidow V4 Mini HyperSpeed", 0x02BA, 0x9F, "mi_03", true);
            RazerKeyboard(l, razer, "BlackWidow V4 Low Profile TKL HyperSpeed", 0x02D4, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "BlackWidow V4 Low Profile TKL HyperSpeed", 0x02D2, 0x9F, "mi_02", true);
            RazerKeyboard(l, razer, "BlackWidow V4 TKL HyperSpeed", 0x02D7, 0x1F, "mi_03", false);
            RazerKeyboard(l, razer, "BlackWidow V4 TKL HyperSpeed", 0x02D5, 0x9F, "mi_02", true);
            RazerKeyboard(l, razer, "Joro", 0x02CD, 0x1F, "mi_03", false);
        }

        private static List<VendorModel> RazerMouse(List<VendorModel> l, VendorProto p, string name, int wired, int wireless, byte tx, int waitMs, bool charging)
        {
            List<VendorModel> made = new List<VendorModel>();
            foreach (int pid in new int[] { wired, wireless })
            {
                if (pid < 0) continue;
                RazerInfo ri = new RazerInfo();
                ri.Tx = tx;
                ri.WaitMs = waitMs;
                ri.BudgetMs = waitMs >= 400 ? 700 : 300;
                ri.Charging = charging;
                VendorModel m = Add(l, p, 0x1532, "Razer " + name, BatteryKind.Mouse, pid == wireless, (ushort)pid);
                m.Data = ri;
                m.PreferIface = "mi_00";
                made.Add(m);
            }
            return made;
        }

        private static void RazerKeyboard(List<VendorModel> l, VendorProto p, string name, ushort pid, byte tx, string mi, bool receiver)
        {
            RazerInfo ri = new RazerInfo();
            ri.Tx = tx;
            ri.WaitMs = receiver ? 5 : 2;
            ri.BudgetMs = 300;
            ri.Charging = true;
            ri.Keyboard = true;
            VendorModel m = Add(l, p, 0x1532, "Razer " + name, BatteryKind.Keyboard, receiver, pid);
            m.Data = ri;
            m.PreferIface = mi;
        }

        internal static byte[] RazerRequest(byte tx, byte cls, byte cmd, byte size)
        {
            byte[] r = new byte[91];
            r[2] = tx; r[6] = size; r[7] = cls; r[8] = cmd;
            r[89] = RazerXor(r);
            return r;
        }

        internal static byte RazerXor(byte[] r)
        {
            byte x = 0;
            for (int i = 3; i <= 88; i++) x ^= r[i];
            return x;
        }

        // 2 answered, 3 failed, 4 the device is asleep, 5 not supported, -1 no answer in time.
        internal static int RazerCall(IVendorPort p, byte tx, byte cls, byte cmd, byte size, RazerInfo ri, out byte[] reply)
        {
            reply = null;
            byte[] req = RazerRequest(tx, cls, cmd, size);
            if (!p.SetFeature(req)) { p.Note("set feature failed"); return -1; }
            p.Note("ask " + cls.ToString("X2") + " " + cmd.ToString("X2") + " as " + tx.ToString("X2"));
            p.Wait(ri.WaitMs);
            bool resent = false;
            for (int spent = ri.WaitMs; spent <= ri.BudgetMs; spent += 20)
            {
                byte[] f = new byte[91];
                if (p.GetFeature(f))
                {
                    bool mine = f[2] == tx && f[3] == 0 && f[4] == 0 && f[5] == 0 && f[6] == size && f[7] == cls && f[8] == cmd;
                    if (mine && f[1] == 0x02 && RazerXor(f) == f[89]) { reply = f; p.Note("< 02 .. " + f[10].ToString("X2")); return 2; }
                    if (mine && f[1] >= 0x03 && f[1] <= 0x05) { p.Note("< status " + f[1].ToString("X2")); return f[1]; }
                    if (!mine && !resent)
                    {
                        // Synapse's answer to its own question: ask once more and keep reading.
                        resent = true;
                        p.SetFeature(req);
                    }
                }
                p.Wait(20);
            }
            p.Note("< nothing in time");
            return -1;
        }

        private static VendorLevel? AskRazer(IVendorPort p, VendorModel m)
        {
            RazerInfo ri = (RazerInfo)m.Data;
            // The model's transaction ID; for a mouse, if that one gets no answer, the other two in
            // use (never 0x9F, which on a shared receiver is the keyboard). The one that answered is
            // remembered for the device.
            List<byte> txs = new List<byte>();
            byte known;
            lock (RazerTxFound) if (RazerTxFound.TryGetValue(p.Info.Path, out known)) txs.Add(known);
            if (!txs.Contains(ri.Tx)) txs.Add(ri.Tx);
            if (!ri.Keyboard) foreach (byte t in new byte[] { 0x1F, 0x3F, 0xFF }) if (!txs.Contains(t)) txs.Add(t);

            foreach (byte tx in txs)
            {
                byte[] f;
                int st = RazerCall(p, tx, 0x07, 0x80, 0x02, ri, out f);
                if (st == 4) return VendorLevel.Sleeping();
                if (st == 3) return null;
                if (st != 2) continue;
                lock (RazerTxFound) RazerTxFound[p.Info.Path] = tx;
                int raw = f[10];
                bool? charging = null;
                if (ri.Charging)
                {
                    byte[] c;
                    if (RazerCall(p, tx, 0x07, 0x84, 0x02, ri, out c) == 2) charging = c[10] == 1;
                }
                else charging = false;
                // A receiver says 0 for a mouse it cannot reach.
                if (raw == 0 && charging != true) return VendorLevel.Sleeping();
                int pct = Math.Min(100, (raw * 100 + 127) / 255);
                return VendorLevel.Of(pct, charging == null ? Unk : charging.Value ? VendorLevel.Powered(pct) : Dis);
            }
            return null;
        }

        // ---- ASUS ROG / TUF ---------------------------------------------------------------------------
        //
        // 12 07 (mouse) and 12 01 (keyboard) out, the answer in; FF AA back means the device behind
        // the receiver is asleep - BatTray does not know that answer and waits seconds for another.

        internal sealed class AsusInfo
        {
            public byte Rid;            // report ID: 0, or 3 / 2 on the Omni receiver's mouse / keyboard
            public char Format;         // D the percentage, Q quarters, C quarters in byte 7 (Strix Carry)
            public bool Keyboard;
            public int Offset = 6;      // a keyboard's level: byte 6, byte 11 on the Falchions
        }

        private static void AddAsus(List<VendorModel> l)
        {
            Func<HidInfo, bool> fits = delegate(HidInfo h) { return h.UsagePage >= 0xFF00 && h.InLen >= 64 && h.OutLen >= 64; };
            VendorProto asus = P("ASUS ROG protocol", "ASUS", fits, AskAsus);

            // Receivers.
            AsusMouse(l, asus, "ROG mouse", 0x1ACE, true, "mi_02&col03", 3, 'D').NameFromProduct = true;   // Omni receiver
            AsusMouse(l, asus, "ROG Harpe II Ace", 0x1AD0, true, "mi_02&col03", 3, 'D');
            AsusMouse(l, asus, "ROG Strix Impact III Wireless", 0x1AD7, true, "mi_02&col03", 3, 'D');
            AsusMouse(l, asus, "ROG Harpe Ace Aim Lab", 0x1A94, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris Wireless AimPoint", 0x1A68, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris Wireless", 0x1960, true, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Keris Wireless EVA", 0x1A59, true, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Gladius III AimPoint", 0x1A72, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Gladius III AimPoint EVA-02", 0x1B0C, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Gladius III Wireless", 0x197F, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Gladius II Wireless", 0x18A0, true, "mi_02", 0, 'Q');
            AsusMouse(l, asus, "ROG Chakram X", 0x1A1A, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Chakram", 0x18E5, true, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Spatha X", 0x1979, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Pugio II", 0x1908, true, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Strix Impact II Wireless", 0x1949, true, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Strix Carry", 0x18B4, true, "mi_01", 0, 'C');
            AsusMouse(l, asus, "TUF Gaming M4 Wireless", 0x19F4, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "TUF Gaming M4 Wireless", 0x1A8D, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "TUF Gaming Mini Wireless", 0x1AF5, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "TUF Gaming Mini Miku", 0x1C57, true, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ProArt MD301", 0x1CD3, true, "mi_03", 0, 'D');
            AsusMouse(l, asus, "MD200", 0x1A24, true, "mi_02", 0, 'D');   // G-Helper: has a battery (BatTray skips it)
            // On their cables.
            AsusMouse(l, asus, "ROG Harpe Ace Aim Lab", 0x1A92, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Harpe Ace Extreme", 0x1B67, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Harpe Ace Mini", 0x1B63, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Harpe II Ace", 0x1C69, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris II Ace", 0x1B16, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris II Origin", 0x1C0C, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris II Origin", 0x1D4C, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris Wireless AimPoint", 0x1A66, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Keris Wireless", 0x195E, false, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Keris Wireless EVA", 0x1A57, false, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Gladius III AimPoint", 0x1A70, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Gladius III AimPoint EVA-02", 0x1B0A, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Gladius III Wireless", 0x197D, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Chakram X", 0x1A18, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Chakram", 0x18E3, false, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Spatha X", 0x1977, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ROG Pugio II", 0x1906, false, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "ROG Strix Impact II Wireless", 0x1947, false, "mi_00", 0, 'Q');
            AsusMouse(l, asus, "TUF Gaming Mini Wireless", 0x1AF3, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "TUF Gaming Mini Miku", 0x1C56, false, "mi_00", 0, 'D');
            AsusMouse(l, asus, "ProArt MD301", 0x1CD5, false, "mi_03", 0, 'D');

            // Keyboards. Three have no second source for their interface: tried on interface 1 first,
            // then on any vendor collection.
            AsusKeyboard(l, asus, "ROG keyboard", 0x1ACE, true, "mi_02&col02", 2, 6).NameFromProduct = true;
            AsusKeyboard(l, asus, "ROG Azoth", 0x1A85, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Azoth", 0x1A83, false, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Azoth Extreme", 0x1B3F, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Azoth Extreme SE", 0x1CEF, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Azoth X", 0x1C25, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Azoth X", 0x1C24, false, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Strix Scope II 96 Wireless", 0x1AAE, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Strix Scope II 96 RX Wireless", 0x1B78, true, "mi_01", 0, 6);
            AsusKeyboard(l, asus, "ROG Strix Scope RX TKL Wireless", 0x1A07, true, null, 0, 6);
            AsusKeyboard(l, asus, "ROG Falchion", 0x193E, true, "mi_01", 0, 11);
            AsusKeyboard(l, asus, "ROG Falchion", 0x193C, false, "mi_01", 0, 11);
            AsusKeyboard(l, asus, "ROG Falchion RX", 0x1B04, true, null, 0, 11);
            AsusKeyboard(l, asus, "ROG Claymore II", 0x196B, true, null, 0, 6);
        }

        private static VendorModel AsusMouse(List<VendorModel> l, VendorProto p, string name, ushort pid, bool receiver, string ep, byte rid, char format)
        {
            AsusInfo ai = new AsusInfo();
            ai.Rid = rid;
            ai.Format = format;
            VendorModel m = Add(l, p, 0x0B05, "ASUS " + name, BatteryKind.Mouse, receiver, pid);
            m.Data = ai;
            m.Gate = delegate(HidInfo h) { return IfaceStarts(h, ep); };
            return m;
        }

        private static VendorModel AsusKeyboard(List<VendorModel> l, VendorProto p, string name, ushort pid, bool receiver, string ep, byte rid, int offset)
        {
            AsusInfo ai = new AsusInfo();
            ai.Rid = rid;
            ai.Keyboard = true;
            ai.Offset = offset;
            VendorModel m = Add(l, p, 0x0B05, "ASUS " + name, BatteryKind.Keyboard, receiver, pid);
            m.Data = ai;
            if (ep != null) m.Gate = delegate(HidInfo h) { return IfaceStarts(h, ep); };
            else m.PreferIface = "mi_01";
            return m;
        }

        private static VendorLevel? AskAsus(IVendorPort p, VendorModel m)
        {
            AsusInfo ai = (AsusInfo)m.Data;
            byte sub = ai.Keyboard ? (byte)0x01 : (byte)0x07;
            bool receiver = m.Receiver;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                VendorLevel? r = VendorIo.Query(p, new byte[] { ai.Rid, 0x12, sub }, 500, delegate(byte[] f) { return ParseAsus(f, ai, receiver); });
                if (r.HasValue) return r.Value.Percent == -2 ? (VendorLevel?)null : r;
            }
            return null;
        }

        // Percent -2: "FF AA" from a device on its cable - no battery to tell, nothing more to ask.
        internal static VendorLevel? ParseAsus(byte[] f, AsusInfo ai, bool receiver)
        {
            if (f.Length < 12) return null;
            if (f[1] == 0xFF && f[2] == 0xAA) return receiver ? VendorLevel.Sleeping() : VendorLevel.Of(-2, Unk);
            if (f[0] != ai.Rid || f[1] != 0x12 || f[2] != (ai.Keyboard ? 0x01 : 0x07)) return null;
            if (ai.Keyboard)
            {
                int pct = f[ai.Offset];
                bool chg = f[9] == 1;
                if (pct == 0 && !chg) return VendorLevel.Sleeping();
                if (pct > 100) return null;
                return VendorLevel.Of(pct, chg ? VendorLevel.Powered(pct) : Dis);
            }
            int raw = ai.Format == 'C' ? f[7] : f[5];
            bool charging = f[10] > 0;
            if (raw == 0 && !charging) return VendorLevel.Sleeping();
            if (ai.Format == 'D')
            {
                if (raw > 100) return VendorLevel.Sleeping();
                return VendorLevel.Of(raw, charging ? VendorLevel.Powered(raw) : Dis);
            }
            if (raw > 4) return null;
            return VendorLevel.Coarse(raw * 25, charging ? VendorLevel.Powered(raw * 25) : Dis);
        }

        // ---- 2.4 GHz keyboard dongles (SONiX and kin) and the Meetion receiver ------------------------

        private static void AddDongles(List<VendorModel> l)
        {
            // 20 01 on the keyboard's raw-HID channel (FF60:61). On ordinary QMK/VIA firmware 0x20 is
            // no command at all and comes back marked unhandled - which is no answer. The keyboard
            // reports only while it is in 2.4 GHz mode; asked twice, as the link may need waking.
            VendorProto sonix = P("SONiX dongle query", "Other", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFF60 && h.Usage == 0x61 && h.InLen == 33 && h.OutLen == 33;
            }, AskSonix);
            Action<ushort, ushort, string, string> dongle = delegate(ushort vid, ushort pid, string mi, string name)
            {
                VendorModel m = Add(l, sonix, vid, name, BatteryKind.Keyboard, true, pid);
                m.NameFromProduct = true;
                if (mi != null) m.Gate = delegate(HidInfo h) { return IfaceStarts(h, mi); };
            };
            dongle(0x05AC, 0x024F, "mi_03", "AJAZZ / AULA keyboard");
            dongle(0x0C45, 0xFEFE, "mi_03", "AJAZZ keyboard");
            dongle(0x0C45, 0xFDFD, "mi_03", "AJAZZ AK820 Pro");
            dongle(0x342D, 0xE411, "mi_01", "2.4 GHz keyboard");
            dongle(0x342D, 0xE489, "mi_02", "EPOMAKER Galaxy100");
            dongle(0x342D, 0xE479, null, "EPOMAKER P75");
            dongle(0x342D, 0xE485, null, "Royal Kludge R75");
            dongle(0x342D, 0xE4BC, null, "Redragon K742B");
            dongle(0x342D, 0xE4C2, null, "M1 V5");
            dongle(0x342D, 0xE4C5, null, "M1 V5");
            dongle(0x342D, 0xE407, null, "Lucky65 V2");
            dongle(0x342D, 0xE51A, null, "NUT65");
            dongle(0x342D, 0xE487, null, "Royal Kludge keyboard");
            dongle(0x342D, 0xE537, null, "WEIKAV MAX102");
            dongle(0x342D, 0xE49F, null, "Spade65");
            dongle(0x342D, 0xE471, null, "EPOMAKER TIDE 75");
            dongle(0x342D, 0xEA80, null, "IO Custom 68");
            dongle(0x388D, 0x0003, null, "Lofree Flow2");
            dongle(0x0DB0, 0x0CA0, null, "MSI FORGE TKL W");
            dongle(0x0DB0, 0x8A8F, null, "MSI FORGE GK600 TKL Wireless");
            dongle(0x36B0, 0x30BD, null, "Essential75");
            dongle(0x36B0, 0x3122, null, "CIDOO QK104 Pro");
            dongle(0x36B0, 0x3035, null, "CIDOO QK61");
            dongle(0x36B0, 0x3005, null, "Linky87");
            dongle(0x36B0, 0x2003, null, "2.4 GHz keyboard");
            dongle(0x19F5, 0x3245, null, "NuPhy Air75 V2");
            dongle(0x19F5, 0x32F5, null, "NuPhy Halo75 V2");
            dongle(0x362D, 0xD028, null, "SKN Qinglong");
            dongle(0x362D, 0xD030, null, "Lemokey keyboard");
            dongle(0x362D, 0xD101, null, "2.4 GHz keyboard");
            dongle(0x362D, 0xD107, null, "JZM5");
            dongle(0x373B, 0x111F, null, "ATK A87 Pro");
            dongle(0x373B, 0x1053, null, "MAD60");
            dongle(0x373B, 0x1151, null, "ATK A98 Pro");
            dongle(0x373B, 0x1193, null, "REKT Hiro 60");
            dongle(0x373B, 0x11FF, null, "ATK YOGO 75 Pro");
            dongle(0x55D4, 0x0664, null, "W-SOFLE keyboard");
            dongle(0xFFFE, 0x003D, null, "CM81 Zeno");
            dongle(0xFFFE, 0x0047, null, "Vortex NS75");
            dongle(0x6D66, 0x8888, null, "Zoom75");
            dongle(0x6D66, 0x8572, null, "Meletrix Zoom64");
            // The Lofree Flow2's receiver, with its community firmware (the stock one tells nothing).
            // Its cable has the same ID; the receiver has an extra collection on interface 0.
            VendorModel flow = Add(l, sonix, 0x388D, "Lofree Flow2", BatteryKind.Keyboard, true, 0x0002);
            flow.Variant = 1;
            flow.Gate = delegate(HidInfo h) { return IfaceStarts(h, "mi_02"); };

            // Meetion BTM010R: B5 01; the level byte can stick, so it is shown as approximate. Only on
            // this product string: the same IDs serve other receivers, which take other questions.
            VendorProto meetion = P("Meetion query", "Meetion", delegate(HidInfo h)
            {
                return h.UsagePage == 0xFFB5 && h.Usage == 1 && h.InLen == 8 && h.OutLen == 8 && h.FeatLen == 0;
            }, delegate(IVendorPort p, VendorModel m)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    VendorLevel? r = VendorIo.Query(p, new byte[] { 0xB5, 0x01 }, 540, delegate(byte[] f)
                    {
                        if (f[0] != 0xB5 || f[1] != 0x01 || f[2] != 0x01 || f[3] < 1 || f[3] > 100) return null;
                        return VendorLevel.Coarse(f[3], Unk);
                    });
                    if (r.HasValue) return r;
                }
                return null;
            });
            Add(l, meetion, 0x05AC, "Meetion BTM010R", BatteryKind.Mouse, true, 0x024F).Gate = delegate(HidInfo h) { return Same(h.Product, "Meetion Wireless"); };
        }

        internal static byte[] SonixRequest()
        {
            byte[] q = new byte[33];
            q[1] = 0x20; q[2] = 0x01;
            q[32] = (byte)VendorIo.Sum(q, 1, 31);
            return q;
        }

        private static VendorLevel? AskSonix(IVendorPort p, VendorModel m)
        {
            bool flow = m.Variant == 1;
            if (flow && !p.DeviceHas(delegate(HidInfo h)
                { return h.UsagePage == 1 && h.Usage == 0 && h.InLen == 64 && h.OutLen == 64 && h.FeatLen == 0 && IfaceStarts(h, "mi_00"); }))
            {
                p.Note("Flow2 on its cable, not its receiver");
                return null;
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                VendorLevel? r = VendorIo.Query(p, SonixRequest(), flow ? 2000 : 500, delegate(byte[] f) { return ParseSonix(f, flow); });
                if (r.HasValue) return r;
            }
            return null;
        }

        // 00 20 01 00 <level>: 0 = the keyboard is off, out of range or not in 2.4 GHz mode. The Flow2's
        // community firmware adds a validity byte, "LF2" 01, and a checksum.
        internal static VendorLevel? ParseSonix(byte[] f, bool flow)
        {
            if (f.Length < 33 || f[1] != 0x20 || f[2] != 0x01 || f[3] != 0x00) return null;
            if (flow)
            {
                if (f[6] != (byte)'L' || f[7] != (byte)'F' || f[8] != (byte)'2' || f[9] != 0x01 || f[32] != VendorIo.Sum(f, 1, 31)) return null;
                if (f[5] != 1) return VendorLevel.Sleeping();
                return f[4] <= 100 ? VendorLevel.Of(f[4], Unk) : (VendorLevel?)null;
            }
            if (f[4] == 0) return VendorLevel.Sleeping();
            return f[4] <= 100 ? VendorLevel.Of(f[4], Unk) : (VendorLevel?)null;
        }
    }
}
