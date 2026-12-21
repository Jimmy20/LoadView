using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace LoadView
{
    // A release newer than this build, as GitHub describes it.
    internal sealed class UpdateInfo
    {
        public string Version;       // "3.2.0"
        public string Url;           // the release page on GitHub
        public DateTime Published;   // local date of the newest one; MinValue if unknown
        public string Notes;         // plain text: every release newer than this build, newest first
        // The release's LoadView.exe, for Update now (see Updater): null when the release has none
        // or GitHub gave no checksum for it.
        public string AssetUrl;
        public string AssetSha256;   // lower-case hex
        public long AssetSize;
    }

    // Asks GitHub whether a newer LoadView has been released. One HTTPS request to api.github.com, on
    // a worker thread: a little after start, twice a day after that, and when Settings opens with an
    // answer more than an hour old. Nothing is sent beyond the request itself - GitHub insists on a
    // User-Agent, which says "LoadView/<version>". Switched off in Settings, it sends nothing at all.
    //
    // It never downloads anything by itself. Settings shows what is new, links to the release page
    // and offers Update now, which is when the new exe is downloaded (see Updater).
    internal static class UpdateCheck
    {
        private const string Api = "https://api.github.com/repos/Jimmy20/LoadView/releases?per_page=20";
        private const string ReleasesPage = "https://github.com/Jimmy20/LoadView/releases";
        private const int MaxBytes = 2 * 1024 * 1024;     // the list with notes is a few tens of KB
        private const int MaxNotes = 20000;               // characters shown, however much is published
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

        private static readonly object _lock = new object();
        private static UpdateInfo _available;
        private static DateTime _answeredUtc = DateTime.MinValue;   // last answer from GitHub
        private static DateTime _triedUtc = DateTime.MinValue;      // last attempt, answered or not
        private static bool _running;

        // Raised on the worker thread after every answer, update or not.
        public static event EventHandler Answered;

        // The newer release, or null if this is the newest one (or nobody has asked yet).
        public static UpdateInfo Available { get { lock (_lock) { return _available; } } }

        // Starts a check if the last answer is older than maxAge - and the last attempt was not a
        // failure a few minutes ago, so an offline machine is not asked every second.
        public static void CheckIfOlderThan(TimeSpan maxAge)
        {
            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                if (_running || now - _answeredUtc < maxAge || now - _triedUtc < RetryAfterFailure) return;
                _running = true;
                _triedUtc = now;
            }
            ThreadPool.QueueUserWorkItem(delegate { Run(); });
        }

        private static void Run()
        {
            UpdateInfo found = null;
            bool answered = false;
            try
            {
                found = Parse(Fetch(), AppInfo.Version);
                answered = true;
            }
            catch (Exception ex) { Log.Write("update check", ex); }

            lock (_lock)
            {
                _running = false;
                if (answered) { _available = found; _answeredUtc = DateTime.UtcNow; }
            }
            if (answered)
            {
                EventHandler h = Answered;
                if (h != null) h(null, EventArgs.Empty);
            }
        }

        private static string Fetch()
        {
            // OR-ed in, not assigned: keeps whatever newer protocol the system already allows.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Api);
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.UserAgent = "LoadView/" + AppInfo.Version;
            req.Accept = "application/vnd.github+json";
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream rs = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[16384];
                int n;
                while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                {
                    if (ms.Length + n > MaxBytes) throw new InvalidDataException("release list larger than expected");
                    ms.Write(buf, 0, n);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        // The answer is treated as untrusted text: only the fields used are read, the link is only
        // followed if it points at this project's own releases, and the notes are shown as plain text.
        internal static UpdateInfo Parse(string json, string current)
        {
            Version mine = ParseVersion(current);
            if (mine == null) return null;

            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxBytes;
            object[] list = js.DeserializeObject(json) as object[];
            if (list == null) throw new InvalidDataException("not a release list");

            List<KeyValuePair<Version, Dictionary<string, object>>> newer =
                new List<KeyValuePair<Version, Dictionary<string, object>>>();
            foreach (object o in list)
            {
                Dictionary<string, object> r = o as Dictionary<string, object>;
                if (r == null || Flag(r, "draft") || Flag(r, "prerelease")) continue;
                Version v = ParseVersion(Str(r, "tag_name"));
                if (v != null && v > mine) newer.Add(new KeyValuePair<Version, Dictionary<string, object>>(v, r));
            }
            if (newer.Count == 0) return null;
            newer.Sort(delegate(KeyValuePair<Version, Dictionary<string, object>> a,
                                KeyValuePair<Version, Dictionary<string, object>> b) { return b.Key.CompareTo(a.Key); });

            Dictionary<string, object> top = newer[0].Value;
            UpdateInfo u = new UpdateInfo();
            u.Version = newer[0].Key.ToString(3);
            string url = Str(top, "html_url");
            u.Url = url.StartsWith(ReleasesPage + "/", StringComparison.Ordinal) ? url : ReleasesPage + "/latest";
            u.Published = Date(Str(top, "published_at"));
            ReadAsset(top, u);

            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<Version, Dictionary<string, object>> e in newer)
            {
                DateTime d = Date(Str(e.Value, "published_at"));
                sb.Append("LoadView ").Append(e.Key.ToString(3));
                if (d != DateTime.MinValue) sb.Append("  (").Append(d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)).Append(')');
                sb.Append("\r\n\r\n");
                sb.Append(CleanNotes(Str(e.Value, "body")).Trim());
                sb.Append("\r\n\r\n\r\n");
                if (sb.Length > MaxNotes) break;
            }
            string notes = sb.ToString().TrimEnd();
            if (notes.Length > MaxNotes) notes = notes.Substring(0, MaxNotes) + "\r\n...";
            u.Notes = notes;
            return u;
        }

        // The asset named LoadView.exe, if its address is one of this project's release downloads and
        // GitHub published a SHA-256 for it ("digest": "sha256:<hex>").
        private static void ReadAsset(Dictionary<string, object> release, UpdateInfo u)
        {
            object o;
            if (!release.TryGetValue("assets", out o)) return;
            object[] assets = o as object[];
            if (assets == null) return;
            foreach (object a in assets)
            {
                Dictionary<string, object> d = a as Dictionary<string, object>;
                if (d == null || Str(d, "name") != "LoadView.exe") continue;
                string url = Str(d, "browser_download_url");
                string digest = Str(d, "digest");
                object sz;
                long size = d.TryGetValue("size", out sz) && (sz is int || sz is long) ? Convert.ToInt64(sz) : 0;
                if (!url.StartsWith("https://github.com/Jimmy20/LoadView/releases/download/", StringComparison.Ordinal)) return;
                if (!digest.StartsWith("sha256:", StringComparison.Ordinal)) return;
                string hex = digest.Substring(7).ToLowerInvariant();
                if (!Regex.IsMatch(hex, "^[0-9a-f]{64}$") || size <= 0) return;
                u.AssetUrl = url;
                u.AssetSha256 = hex;
                u.AssetSize = size;
                return;
            }
        }

        // "v3.2.0" / "3.2" / "3.2.0-beta" -> 3.2.0; anything else -> null.
        internal static Version ParseVersion(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int end = 0;
            while (end < s.Length && (char.IsDigit(s[end]) || s[end] == '.')) end++;
            Version v;
            if (!Version.TryParse(s.Substring(0, end).TrimEnd('.'), out v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        // Release notes are Markdown. A text box shows them better without the markup: headings
        // without the hashes, list items as bullets, links as their text, no emphasis markers.
        internal static string CleanNotes(string md)
        {
            if (string.IsNullOrEmpty(md)) return "";
            string s = md.Replace("\r\n", "\n").Replace('\r', '\n');
            s = Regex.Replace(s, @"<!--.*?-->", "", RegexOptions.Singleline);
            s = Regex.Replace(s, @"!\[[^\]]*\]\([^)]*\)", "");                 // images
            s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");              // links -> their text
            s = Regex.Replace(s, @"^[ \t]{0,3}#{1,6}[ \t]+", "", RegexOptions.Multiline);
            s = Regex.Replace(s, @"^([ \t]*)[-*+][ \t]+", "$1• ", RegexOptions.Multiline);
            s = s.Replace("**", "").Replace("__", "").Replace("`", "");
            s = Regex.Replace(s, @"\n{3,}", "\n\n");
            return s.Replace("\n", "\r\n");
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is string ? (string)v : "";
        }

        private static bool Flag(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        private static DateTime Date(string iso)
        {
            DateTime d;
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d))
                return d.ToLocalTime();
            return DateTime.MinValue;
        }

        // For tests: forget everything, as at start-up.
        internal static void Reset()
        {
            lock (_lock) { _available = null; _answeredUtc = DateTime.MinValue; _triedUtc = DateTime.MinValue; _running = false; }
        }
    }
}
