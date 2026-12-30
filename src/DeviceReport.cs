using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LoadView
{
    // "Report a device" (Settings -> Batteries): what LoadView sees of ONE device, as text the user
    // reads - and can edit - before it goes anywhere, then sends by e-mail with one click.
    //
    // Enough to add a device: vendor and product IDs, its HID collections and their report sizes, the
    // product name its firmware reports, the Bluetooth services and class it announces, and what
    // LoadView made of it (including the last direct earbud session, bytes of the battery replies
    // only, and for AirPods how the last listening went - counts and a verdict). Left out on purpose:
    // Bluetooth addresses, serial numbers, device paths and instance IDs, container IDs - and every
    // other device on the PC, unless the user picks "not in the list".
    // Names are masked where they usually carry something personal ("Jana's ...", a per-unit suffix
    // such as "(A1B2)", anything shaped like an address or a serial number).
    internal static class DeviceReport
    {
        public const string Address = "loadview@mull.cz";

        // Set by the overlay: for the earbud session log.
        internal static EarbudBattery Earbuds;
        // And for what the other makers' receivers answered.
        internal static VendorBattery Vendors;
        // And how listening for AirPods went.
        internal static AppleBattery AirPods;

        internal sealed class Target
        {
            public string Label;
            public List<HidInfo> Hid;                    // one device interface's collections
            public BluetoothBattery.BtDevice Bt;
            public bool Everything;                      // "not in the list": all of them
            public override string ToString() { return Label; }
        }

        public static List<Target> Targets()
        {
            List<Target> list = new List<Target>();
            List<HidInfo> hid = null;
            try { hid = HidInfo.Enumerate(); } catch (Exception ex) { Log.Write("device report hid", ex); }
            List<BluetoothBattery.BtDevice> bt = null;
            try { bt = DevEnum.Usable ? BluetoothBattery.Devices() : null; } catch (Exception ex) { Log.Write("device report bt", ex); }

            if (bt != null)
            {
                bt.Sort(delegate(BluetoothBattery.BtDevice a, BluetoothBattery.BtDevice b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
                foreach (BluetoothBattery.BtDevice d in bt)
                {
                    if (!d.Root || string.IsNullOrEmpty(d.Name)) continue;
                    Target t = new Target();
                    t.Label = "Bluetooth: " + Mask(d.Name);
                    t.Bt = d;
                    list.Add(t);
                }
            }
            if (hid != null)
            {
                foreach (List<HidInfo> group in Group(hid))
                {
                    HidInfo f = group[0];
                    Target t = new Target();
                    t.Label = (f.Bluetooth ? "Bluetooth HID " : "USB ") + f.Vid.ToString("X4") + ":" + f.Pid.ToString("X4")
                        + (f.Interface >= 0 ? " #" + f.Interface : "") + (f.Product.Length > 0 ? "  " + Mask(f.Product) : "");
                    t.Hid = group;
                    list.Add(t);
                }
            }
            Target all = new Target();
            all.Label = Lang.T("Not in the list: all devices");
            all.Everything = true;
            list.Add(all);
            return list;
        }

        public static string Build(Target target, BatteryReading[] batteries)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("LoadView ").Append(AppInfo.Version).Append(" - device report\r\n");
            sb.Append("Windows ").Append(Environment.OSVersion.Version.ToString()).Append(Environment.Is64BitOperatingSystem ? " x64" : " x86")
              .Append(", UI ").Append(CultureInfo.CurrentUICulture.Name).Append("\r\n\r\n");
            sb.Append("Device: ").Append(target == null ? "-" : target.Label).Append("\r\n");
            sb.Append("What is wrong, and what does the maker's own app show?\r\n> \r\n\r\n");

            sb.Append("Batteries LoadView shows now:\r\n");
            if (batteries == null || batteries.Length == 0) sb.Append("  (none)\r\n");
            else
                foreach (BatteryReading b in batteries)
                {
                    // A phone is named by its owner: never its name.
                    string shown = b.Id != null && b.Id.StartsWith("phone:", StringComparison.Ordinal) ? "<phone>" : Mask(b.Name);
                    sb.Append("  ").Append(b.Kind).Append("  \"").Append(shown).Append("\"  ").Append(BatteryPanel.ValueText(b))
                      .Append("  ").Append(b.State).Append("  (").Append(b.Source).Append(')');
                    if (b.HasParts)
                        sb.Append("  L ").Append(b.Left.HasValue ? b.Left.Value.ToString(CultureInfo.InvariantCulture) : "-")
                          .Append(" R ").Append(b.Right.HasValue ? b.Right.Value.ToString(CultureInfo.InvariantCulture) : "-")
                          .Append(" case ").Append(b.Case.HasValue ? b.Case.Value.ToString(CultureInfo.InvariantCulture) : "-");
                    sb.Append("\r\n");
                }
            sb.Append("\r\n");

            if (target == null) return sb.ToString();
            if (target.Everything)
            {
                sb.Append("HID devices (vendor:product  usage page/usage  report bytes in/out/feature):\r\n");
                List<HidInfo> hid = null;
                try { hid = HidInfo.Enumerate(); } catch { }
                if (hid == null || hid.Count == 0) sb.Append("  (none)\r\n");
                else foreach (List<HidInfo> g in Group(hid)) AppendHid(sb, g);
                sb.Append("\r\nBluetooth devices:\r\n");
                List<string> bt = null;
                try { bt = BluetoothBattery.ReportLines(); } catch { }
                if (bt == null || bt.Count == 0) sb.Append("  (none)\r\n");
                else foreach (string l in bt) sb.Append("  ").Append(l).Append("\r\n");
            }
            else if (target.Hid != null)
            {
                sb.Append("HID (vendor:product  usage page/usage  report bytes in/out/feature):\r\n");
                AppendHid(sb, target.Hid);
            }
            else if (target.Bt != null) AppendBluetooth(sb, target.Bt);
            return sb.ToString();
        }

        private static List<List<HidInfo>> Group(List<HidInfo> hid)
        {
            List<string> order = new List<string>();
            Dictionary<string, List<HidInfo>> by = new Dictionary<string, List<HidInfo>>();
            foreach (HidInfo h in hid)
            {
                List<HidInfo> l;
                if (!by.TryGetValue(h.Physical, out l)) { l = new List<HidInfo>(); by[h.Physical] = l; order.Add(h.Physical); }
                l.Add(h);
            }
            List<List<HidInfo>> groups = new List<List<HidInfo>>();
            foreach (string k in order) groups.Add(by[k]);
            groups.Sort(delegate(List<HidInfo> a, List<HidInfo> b)
            {
                int c = a[0].Vid.CompareTo(b[0].Vid);
                if (c == 0) c = a[0].Pid.CompareTo(b[0].Pid);
                return c != 0 ? c : a[0].Interface.CompareTo(b[0].Interface);
            });
            return groups;
        }

        internal static void AppendHid(StringBuilder sb, List<HidInfo> l)
        {
            HidInfo f = l[0];
            sb.Append("  ").Append(f.Vid.ToString("X4")).Append(':').Append(f.Pid.ToString("X4"));
            if (f.Interface >= 0) sb.Append("  interface ").Append(f.Interface.ToString(CultureInfo.InvariantCulture));
            if (f.Bluetooth) sb.Append("  Bluetooth");
            sb.Append("  \"").Append(Mask(f.Product)).Append('"');
            string known = VendorBattery.Describe(f.Vid, f.Pid);
            if (known != null) sb.Append("  [LoadView: ").Append(known).Append(']');
            sb.Append("\r\n");
            List<HidInfo> sorted = new List<HidInfo>(l);
            sorted.Sort(delegate(HidInfo a, HidInfo b)
            {
                int c = a.UsagePage.CompareTo(b.UsagePage);
                return c != 0 ? c : a.Usage.CompareTo(b.Usage);
            });
            foreach (HidInfo h in sorted)
            {
                sb.Append("      ").Append(h.UsagePage.ToString("X4")).Append('/').Append(h.Usage.ToString("X2"))
                  .Append("  ").Append(h.InLen).Append('/').Append(h.OutLen).Append('/').Append(h.FeatLen);
                if (h.BatteryReportId >= 0) sb.Append("  standard battery value");
                sb.Append("\r\n");
            }
            if (Vendors != null)
                foreach (string line in Vendors.ReportLines(l)) sb.Append("    ").Append(line).Append("\r\n");
        }

        private static void AppendBluetooth(StringBuilder sb, BluetoothBattery.BtDevice d)
        {
            sb.Append("Bluetooth:\r\n  ").Append(BluetoothBattery.ReportLine(d)).Append("\r\n");
            List<string> svcs = new List<string>();
            foreach (Guid g in d.Services) svcs.Add(ServiceName(g));
            svcs.Sort(StringComparer.Ordinal);
            sb.Append("  services: ").Append(svcs.Count == 0 ? "-" : string.Join(", ", svcs.ToArray())).Append("\r\n");
            EarbudBattery.Maker m = EarbudBattery.MakerOf(d);
            AppleBattery.Model apple = AppleBattery.ModelOf(d);
            sb.Append("  direct reading: ").Append(DirectReading(d, m, apple)).Append("\r\n");
            EarbudBattery.Result r = Earbuds != null ? Earbuds.LastSession(d.Container) : null;
            if (r != null)
            {
                sb.Append("  last session: ").Append(r.Ok ? "ok" : r.Unsupported ? "not supported" : "failed").Append("\r\n");
                foreach (string line in r.Log) sb.Append("    ").Append(line).Append("\r\n");
            }
            if (apple != null && AirPods != null)
                foreach (string line in AirPods.ReportLines(d.Container)) sb.Append("    ").Append(line).Append("\r\n");
        }

        internal static string DirectReading(BluetoothBattery.BtDevice d, EarbudBattery.Maker m, AppleBattery.Model apple)
        {
            if (m != EarbudBattery.Maker.None) return m.ToString();
            if (apple != null)
                return "Apple's broadcast (" + apple.Name + ", model " + apple.Id.ToString("X4") + (apple.Unverified ? ", unverified" : "") + ")";
            if (d.DidVendor == AppleBattery.Apple) return "Apple, model " + d.DidProduct.ToString("X4") + " not known to LoadView";
            return "none for this device";
        }

        // Standard 16-bit services by their short number and name; makers' own by their UUID, which
        // is the same for every unit of a model (nothing personal).
        internal static string ServiceName(Guid g)
        {
            string s = g.ToString("D").ToUpperInvariant();
            if (s.EndsWith("-0000-1000-8000-00805F9B34FB", StringComparison.Ordinal) && s.StartsWith("0000", StringComparison.Ordinal))
            {
                string code = s.Substring(4, 4);
                switch (code)
                {
                    case "1101": return "1101 serial port";
                    case "1108": return "1108 headset";
                    case "110A": return "110A audio source";
                    case "110B": return "110B audio sink";
                    case "110C": return "110C remote control target";
                    case "110E": return "110E remote control";
                    case "111E": return "111E hands-free";
                    case "1124": return "1124 HID";
                    case "1200": return "1200 PnP information";
                }
                return code;
            }
            if (g == EarbudBattery.SonyV1) return s + " (Sony v1)";
            if (g == EarbudBattery.SonyV2) return s + " (Sony v2)";
            if (g == EarbudBattery.GalaxyNew || g == EarbudBattery.GalaxyLegacy) return s + " (Samsung)";
            if (g == EarbudBattery.NothingLink) return s + " (Nothing)";
            if (g == AppleBattery.AapService) return s + " (Apple)";
            return s;
        }

        // What in a name usually points at a person or one unit rather than at the model.
        internal static string Mask(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? "";
            string s = name;
            s = Regex.Replace(s, @"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", "<addr>");
            s = Regex.Replace(s, @"\b[0-9A-Fa-f]{12}\b", "<addr>");
            s = Regex.Replace(s, @"\(([0-9A-Fa-f]{4})\)\s*$", "(<id>)");
            s = Regex.Replace(s, @"^\S+['’]s\s+", "<name>'s ");
            s = Regex.Replace(s, @"\b(?=[A-Za-z0-9]*\d)(?=[A-Za-z0-9]*[A-Za-z])[A-Za-z0-9]{12,}\b", "<serial>");
            return s;
        }

        // RFC 6068: UTF-8, percent-encoded, spaces as %20. Some mail programs take no more than about
        // 2000 characters from a mailto: link, so a long report goes on the clipboard and the body
        // says so.
        internal static string MailTo(string text)
        {
            string subject = "LoadView device report";
            string url = "mailto:" + Address + "?subject=" + Uri.EscapeDataString(subject) + "&body=" + Uri.EscapeDataString(text);
            if (url.Length > 1900)
                url = "mailto:" + Address + "?subject=" + Uri.EscapeDataString(subject) + "&body="
                    + Uri.EscapeDataString(Lang.T("The device report is on the clipboard: paste it here.") + "\r\n\r\n");
            return url;
        }
    }

    // The report, shown before anything is sent.
    internal sealed class DeviceReportForm : Form
    {
        private readonly TextBox _text;
        private readonly ComboBox _pick;
        private readonly BatteryReading[] _batteries;

        public DeviceReportForm(BatteryReading[] batteries)
        {
            _batteries = batteries;
            Text = Lang.T("Report a device");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Theme.DialogBack;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(640, 560);

            Label intro = new Label();
            intro.Text = Lang.T("Pick the device that LoadView does not read, or reads wrong. This is what LoadView sees "
                + "of it - nothing has been sent. Read it, change or delete anything you would rather keep to "
                + "yourself, write what is wrong, and send it by e-mail.");
            intro.UseMnemonic = false;
            intro.ForeColor = Theme.Dim;
            intro.SetBounds(16, 12, 608, 52);
            Controls.Add(intro);

            _pick = new ComboBox();
            _pick.DropDownStyle = ComboBoxStyle.DropDownList;
            _pick.BackColor = Theme.FieldBack;
            _pick.ForeColor = Theme.Text;
            _pick.FlatStyle = FlatStyle.Flat;
            _pick.SetBounds(16, 68, 608, 24);
            _pick.Items.Add(Lang.T("Choose the device..."));
            foreach (DeviceReport.Target t in DeviceReport.Targets()) _pick.Items.Add(t);
            _pick.SelectedIndex = 0;
            _pick.SelectedIndexChanged += delegate { Refill(); };
            Controls.Add(_pick);

            _text = new TextBox();
            _text.Multiline = true;
            _text.ScrollBars = ScrollBars.Both;
            _text.WordWrap = false;
            _text.BorderStyle = BorderStyle.FixedSingle;
            _text.BackColor = Theme.FieldBack;
            _text.ForeColor = Theme.Text;
            _text.Font = new Font("Consolas", 9f);
            _text.SetBounds(16, 100, 608, 400);
            Controls.Add(_text);
            Refill();

            Button mail = MakeButton(Lang.T("Send by e-mail"), 16);
            mail.Click += delegate { Send(); };
            Button copy = MakeButton(Lang.T("Copy"), mail.Right + 10);
            copy.Click += delegate { CopyText(); };
            Button close = MakeButton(Lang.T("Close"), 0);
            close.Left = ClientSize.Width - 16 - close.Width;
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
        }

        private void Refill()
        {
            DeviceReport.Target t = _pick.SelectedItem as DeviceReport.Target;
            _text.Text = DeviceReport.Build(t, _batteries);
        }

        private Button MakeButton(string text, int x)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Theme.ButtonBack;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.SetBounds(x, 514, Math.Max(100, TextRenderer.MeasureText(text, Font).Width + 28), 30);
            Controls.Add(b);
            return b;
        }

        private bool CopyText()
        {
            try { Clipboard.SetText(_text.Text); return true; }
            catch (Exception ex) { Log.Write("device report copy", ex); return false; }
        }

        private void Send()
        {
            CopyText();
            try { System.Diagnostics.Process.Start(DeviceReport.MailTo(_text.Text)); }
            catch (Exception ex)
            {
                Log.Write("device report mail", ex);
                MessageBox.Show(this, Lang.F("No e-mail program opened. The report is on the clipboard: paste it into an e-mail to {0}.",
                    DeviceReport.Address), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
