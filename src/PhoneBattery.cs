using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace LoadView
{
    // An Android phone's battery through Phone Link (experimental, with the other makers).
    //
    // Phone Link writes a small card for the Windows 11 Start menu's "mobile device" pane - the
    // phone's name, whether it is connected, its battery - to a file in its own folder, which the
    // signed-in user can read. Nothing is asked of the phone or of Phone Link; LoadView reads the
    // file when it has changed. The card is not documented, and its words are in the Windows display
    // language: English, Japanese and Chinese are read exactly (as BatTray and MyFinder do), any
    // other language by the shape of the battery tooltip alone ("... 42 %"), charging then unknown.
    internal sealed class PhoneBattery
    {
        private const int MaxBytes = 256 * 1024;
        private const double MaxAgeMin = 30;      // an older card is from a phone no longer connected

        private DateTime _stamp = DateTime.MinValue;
        private BatteryReading? _last;

        internal static string CardPath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, @"Packages\Microsoft.YourPhone_8wekyb3d8bbwe\LocalState\StartMenu\StartMenuCompanion.json");
        }

        public List<BatteryReading> Read()
        {
            List<BatteryReading> list = new List<BatteryReading>();
            string path = CardPath();
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > MaxBytes || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalMinutes > MaxAgeMin)
            {
                _last = null;
                _stamp = DateTime.MinValue;
                return list;
            }
            if (fi.LastWriteTimeUtc != _stamp)
            {
                _stamp = fi.LastWriteTimeUtc;
                string json;
                // Phone Link rewrites the file while it may be open here: share everything.
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                    json = sr.ReadToEnd();
                _last = Parse(json);
            }
            if (_last.HasValue) list.Add(_last.Value);
            return list;
        }

        // The card's spoken summary ends in "connected" in the known languages.
        private static readonly string[] Connected = { " - Connected to your PC", " - PC に接続しました", " - 已连接到你的电脑" };

        internal static BatteryReading? Parse(string json)
        {
            object root;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.RecursionLimit = 32;
                root = js.DeserializeObject((json ?? "").TrimStart('\uFEFF'));
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            IDictionary<string, object> card = root as IDictionary<string, object>;
            if (card == null) return null;
            string speak = card.ContainsKey("speak") ? card["speak"] as string : null;
            if (string.IsNullOrEmpty(speak)) return null;

            List<Tip> tips = new List<Tip>();
            Walk(card, tips);
            if (tips.Count == 0) return null;
            Tip first = tips[0];
            foreach (Tip t in tips)
                if (t.Percent != first.Percent || t.State != first.State || t.Known != first.Known) return null;

            string name = null;
            foreach (string suffix in Connected)
                if (speak.EndsWith(suffix, StringComparison.Ordinal)) { name = speak.Substring(0, speak.Length - suffix.Length).Trim(); break; }
            if (name == null)
            {
                // A known language that does not say "connected": the phone is not.
                if (first.Known) return null;
                int dash = speak.LastIndexOf(" - ", StringComparison.Ordinal);
                if (dash <= 0) return null;
                name = speak.Substring(0, dash).Trim();
            }
            if (name.Length == 0 || name.Length > 128) return null;
            foreach (char c in name) if (char.IsControl(c)) return null;

            BatteryReading r = new BatteryReading();
            r.Id = "phone:" + Fnv(name);
            r.Name = name;
            r.Kind = BatteryKind.Phone;
            r.Percent = first.Percent;
            r.State = first.State;
            r.Source = "Phone Link";
            return r;
        }

        internal struct Tip { public int Percent; public ChargeState State; public bool Known; }

        private static readonly HashSet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
            { "AdaptiveCard", "Container", "ColumnSet", "Column", "TextBlock", "Image" };

        // Through the card's body, items and columns - not its actions, whose tooltips are buttons.
        private static void Walk(object node, List<Tip> into)
        {
            IList arr = node as IList;
            if (arr != null) { foreach (object o in arr) Walk(o, into); return; }
            IDictionary<string, object> obj = node as IDictionary<string, object>;
            if (obj == null) return;
            object type;
            if (obj.TryGetValue("type", out type) && type is string && !Kinds.Contains((string)type)) return;
            object tip;
            if (obj.TryGetValue("tooltip", out tip) && tip is string)
            {
                Tip t;
                object text;
                string ts = obj.TryGetValue("text", out text) ? text as string : null;
                if (ParseTip((string)tip, out t) && (ts == null || PercentText(ts) == t.Percent)) into.Add(t);
            }
            foreach (string k in new string[] { "body", "items", "columns" })
            {
                object child;
                if (obj.TryGetValue(k, out child)) Walk(child, into);
            }
        }

        private static readonly Regex En = new Regex(@"^Battery (\d{1,3})%( remaining, charging| remaining)$");
        private static readonly Regex Ja = new Regex(@"^バッテリー 残量 (\d{1,3})%$");
        private static readonly Regex Zh = new Regex(@"^电池电量剩余 (\d{1,3})%(，正在充电|，未在充电|，未充电|)$");
        private static readonly Regex Any = new Regex(@"(?<!\d)(\d{1,3})[\s\u00A0\u202F]?%");

        internal static bool ParseTip(string s, out Tip t)
        {
            t = new Tip();
            Match m = En.Match(s);
            if (m.Success)
            {
                t.Known = true;
                t.Percent = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                t.State = m.Groups[2].Value.EndsWith("charging", StringComparison.Ordinal)
                    ? (t.Percent >= 100 ? ChargeState.Full : ChargeState.Charging) : ChargeState.Discharging;
                return t.Percent <= 100;
            }
            m = Ja.Match(s);
            if (m.Success)
            {
                t.Known = true;
                t.Percent = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                t.State = ChargeState.Unknown;
                return t.Percent <= 100;
            }
            m = Zh.Match(s);
            if (m.Success)
            {
                t.Known = true;
                t.Percent = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                t.State = m.Groups[2].Value == "，正在充电" ? (t.Percent >= 100 ? ChargeState.Full : ChargeState.Charging)
                        : m.Groups[2].Value.Length > 0 ? ChargeState.Discharging : ChargeState.Unknown;
                return t.Percent <= 100;
            }
            // Another language: exactly one percentage in the tooltip.
            MatchCollection all = Any.Matches(s);
            if (all.Count != 1) return false;
            t.Percent = int.Parse(all[0].Groups[1].Value, CultureInfo.InvariantCulture);
            t.State = ChargeState.Unknown;
            return t.Percent <= 100;
        }

        private static int PercentText(string s)
        {
            Match m = Regex.Match(s.Trim(), @"^(\d{1,3})[\s\u00A0\u202F]?%$");
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        }

        // FNV-1a 64: the phone's name stays out of the stored tile selection.
        internal static string Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 1099511628211UL; }
            return h.ToString("x16");
        }
    }
}
