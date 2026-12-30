using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LoadView
{
    // Names for the app list, worked out on the worker thread for the few lines that are shown (the
    // way FriendlyNames does for the process lists) and cached by path.
    internal sealed class DataAppNames
    {
        public const string SystemKey = "\u0001system";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int QueryDosDevice(string name, StringBuilder target, int max);

        [DllImport("kernel32.dll")]
        private static extern uint GetLogicalDrives();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr fullNames,
            ref uint bufferLength, IntPtr buffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder path);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, StringBuilder output, int max, IntPtr reserved);

        private readonly FriendlyNames _friendly = new FriendlyNames();
        private uint _drives = uint.MaxValue;
        private readonly List<KeyValuePair<string, string>> _volumes = new List<KeyValuePair<string, string>>();
        private readonly Dictionary<string, string> _packages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _onDisk = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private const int MaxCached = 512;

        // Stand-ins for the tests.
        internal Func<string, string> DosPath;
        internal Func<string, string> PackageName;

        public DataAppNames()
        {
            DosPath = ToDos;
            PackageName = ReadPackageName;
        }

        internal FriendlyNames Friendly { get { return _friendly; } }

        // Windows' list, grouped and named: the top n lines. By exe path first, so two apps that both
        // call their updater Update.exe stay apart; then lines that end up with the same name (two
        // versions of one app) are put together. Windows' own processes and what Windows sent itself
        // make one line, "Windows", with winOne - as in TOP RAM.
        public DataApp[] Top(List<WinApp> raw, int n, bool byApp, bool winOne)
        {
            _friendly.NewPass();
            Dictionary<string, DataApp> groups = new Dictionary<string, DataApp>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // as Windows wrote them
            foreach (WinApp a in raw)
            {
                if (a.Bytes <= 0) continue;
                string id = a.Id ?? "";
                string key, path = null;
                if (id.Length == 0) key = winOne ? AppGroups.WindowsKey : SystemKey;
                else if (id.StartsWith(@"\device\", StringComparison.OrdinalIgnoreCase))
                {
                    path = DosPath(id);
                    key = (path ?? id).ToLowerInvariant();
                    if (winOne && path != null && IsWindows(path)) key = AppGroups.WindowsKey;
                }
                else if (IsPackage(id)) key = "pkg:" + id.ToLowerInvariant();
                else key = id.ToLowerInvariant();
                DataApp g;
                if (!groups.TryGetValue(key, out g))
                {
                    g = new DataApp();
                    g.Key = key;
                    groups[key] = g;
                    if (path != null) paths[key] = path;
                    ids[key] = id;
                    g.Name = Raw(id, path, a.Name);
                }
                g.Bytes += a.Bytes;
            }

            List<DataApp> list = new List<DataApp>(groups.Values);
            list.Sort(ByBytes);
            if (list.Count > n + 4) list.RemoveRange(n + 4, list.Count - (n + 4));
            foreach (DataApp g in list)
            {
                string p;
                if (g.Key == AppGroups.WindowsKey || g.Key == SystemKey) continue;
                if (paths.TryGetValue(g.Key, out p)) g.Name = ExeName(p, byApp);
                else if (g.Key.StartsWith("pkg:", StringComparison.Ordinal))
                {
                    string family = ids[g.Key];
                    string name = null;
                    try { name = PackageName(family); } catch { }
                    g.Name = string.IsNullOrEmpty(name) ? PackageFallback(family) : name;
                }
            }
            // Same name, same line.
            Dictionary<string, DataApp> byName = new Dictionary<string, DataApp>(StringComparer.OrdinalIgnoreCase);
            List<DataApp> merged = new List<DataApp>();
            foreach (DataApp g in list)
            {
                DataApp m;
                if (g.Key != AppGroups.WindowsKey && g.Key != SystemKey && byName.TryGetValue(g.Name, out m)) { m.Bytes += g.Bytes; continue; }
                byName[g.Name] = g;
                merged.Add(g);
            }
            merged.Sort(ByBytes);
            if (merged.Count > n) merged.RemoveRange(n, merged.Count - n);
            return merged.ToArray();
        }

        private static int ByBytes(DataApp a, DataApp b)
        {
            int c = b.Bytes.CompareTo(a.Bytes);
            return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        }

        // What a line is called before its real name is known.
        private static string Raw(string id, string path, string windowsName)
        {
            if (!string.IsNullOrEmpty(windowsName)) return windowsName;
            string f = path ?? id;
            int slash = f.LastIndexOf('\\');
            return StripExe(slash >= 0 ? f.Substring(slash + 1) : f);
        }

        private static string StripExe(string f)
        {
            return f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? f.Substring(0, f.Length - 4) : f;
        }

        // By app, the app's own name from its exe (FriendlyNames); otherwise the exe's name as it is on
        // disk (Windows reports the path in lower case) - "TaniumClient", not "taniumclient".
        private string ExeName(string path, bool byApp)
        {
            string file = OnDisk(path);
            ProcNode node = new ProcNode();
            node.Name = StripExe(file);
            node.Path = path;
            node.PathAsked = true;
            node.Opened = true;
            if (!byApp) return node.Name;
            string l = _friendly.Label(node);
            if (string.IsNullOrEmpty(l)) l = node.Name;
            // An updater that calls itself just "Update" (the Squirrel one Discord, Slack and classic Teams
            // share): named after the app's folder it lives in, "Discord Update".
            if (l.Equals("Update", StringComparison.OrdinalIgnoreCase) || l.Equals("Updater", StringComparison.OrdinalIgnoreCase))
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Path.GetFileName(dir).Length > 0) l = OnDisk(dir) + " " + node.Name;
            }
            return l;
        }

        // A file's or folder's name as it is written on disk: Windows reports the paths in lower case. Looked
        // up on fixed drives only, as FriendlyNames reads them: a USB stick, a disc or a network drive that
        // is slow to answer would hold the look up (it keeps Windows' lower case then).
        private string OnDisk(string path)
        {
            string f;
            if (_onDisk.TryGetValue(path, out f)) return f;
            f = Path.GetFileName(path);
            if (_friendly.OnFixedDrive(path))
            {
                try
                {
                    string parent = Path.GetDirectoryName(path);
                    string[] m = Directory.Exists(path) ? Directory.GetDirectories(parent, f) : Directory.GetFiles(parent, f);
                    if (m.Length == 1) f = Path.GetFileName(m[0]);
                }
                catch (Exception) { }
            }
            if (_onDisk.Count >= MaxCached) _onDisk.Clear();
            _onDisk[path] = f;
            return f;
        }

        private static bool IsWindows(string path)
        {
            ProcNode node = new ProcNode();
            node.Name = StripExe(Path.GetFileName(path));
            node.Path = path;
            node.PathAsked = true;
            node.Opened = true;
            return AppGroups.IsWindows(node);
        }

        // "Microsoft.YourPhone_8wekyb3d8bbwe": a name, an underscore and the publisher's 13-letter ID.
        internal static bool IsPackage(string id)
        {
            int u = id.LastIndexOf('_');
            if (u <= 0 || id.Length - u - 1 != 13 || id.IndexOf('\\') >= 0) return false;
            for (int i = u + 1; i < id.Length; i++)
            {
                char c = id[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))) return false;
            }
            return true;
        }

        // The package's name without its publisher: "Agilebits.1Password_amwd9z03whsfe" -> "1Password".
        internal static string PackageFallback(string family)
        {
            int u = family.LastIndexOf('_');
            string n = u > 0 ? family.Substring(0, u) : family;
            int dot = n.LastIndexOf('.');
            if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
            return n;
        }

        // "\device\harddiskvolume3\program files\..." -> "C:\program files\...", by asking Windows which
        // device each drive letter is; null for anything without a letter.
        private string ToDos(string device)
        {
            uint d = 0;
            try { d = GetLogicalDrives(); } catch { }
            if (d != _drives)
            {
                _drives = d;
                _volumes.Clear();
                StringBuilder sb = new StringBuilder(512);
                for (int i = 0; i < 26; i++)
                {
                    if ((d & (1u << i)) == 0) continue;
                    string letter = ((char)('A' + i)).ToString() + ":";
                    sb.Length = 0;
                    if (QueryDosDevice(letter, sb, sb.Capacity) > 0 && sb.Length > 0)
                        _volumes.Add(new KeyValuePair<string, string>(sb.ToString().TrimEnd('\\') + "\\", letter + "\\"));
                }
            }
            foreach (KeyValuePair<string, string> v in _volumes)
                if (device.StartsWith(v.Key, StringComparison.OrdinalIgnoreCase))
                    return v.Value + device.Substring(v.Key.Length);
            return null;
        }

        // A Store app's name, from its manifest: the installed package of that family, its folder, and
        // the DisplayName there - a resource reference resolved by Windows when it is one.
        private string ReadPackageName(string family)
        {
            string name;
            if (_packages.TryGetValue(family, out name)) return name;
            name = null;
            try
            {
                string full = FullName(family);
                if (full != null)
                {
                    uint len = 1024;
                    StringBuilder dir = new StringBuilder((int)len);
                    if (GetPackagePathByFullName(full, ref len, dir) == 0)
                    {
                        string manifest = Path.Combine(dir.ToString(), "AppxManifest.xml");
                        FileInfo fi = new FileInfo(manifest);
                        if (fi.Exists && fi.Length < 1024 * 1024)
                            name = Resolve(ManifestName(File.ReadAllText(manifest)), full, family);
                    }
                }
            }
            catch (Exception ex) { Log.Write("data usage: package name", ex); }
            name = FriendlyNames.Clean(name, null);
            if (_packages.Count >= MaxCached) _packages.Clear();
            _packages[family] = name;
            return name;
        }

        private static string FullName(string family)
        {
            uint count = 0, len = 0;
            int rc = GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref len, IntPtr.Zero);
            if (rc != 122 || count == 0 || count > 64 || len == 0 || len > 65536) return null;   // ERROR_INSUFFICIENT_BUFFER
            IntPtr names = Marshal.AllocHGlobal((int)count * IntPtr.Size);
            IntPtr buf = Marshal.AllocHGlobal((int)len * 2);
            try
            {
                if (GetPackagesByPackageFamily(family, ref count, names, ref len, buf) != 0 || count == 0) return null;
                return Marshal.PtrToStringUni(Marshal.ReadIntPtr(names));
            }
            finally { Marshal.FreeHGlobal(names); Marshal.FreeHGlobal(buf); }
        }

        // The package's DisplayName element (under Properties; the apps' own names are attributes).
        internal static string ManifestName(string xml)
        {
            int p = xml.IndexOf("<Properties", StringComparison.Ordinal);
            if (p < 0) return null;
            int a = xml.IndexOf("<DisplayName>", p, StringComparison.Ordinal);
            if (a < 0) return null;
            a += "<DisplayName>".Length;
            int b = xml.IndexOf("</DisplayName>", a, StringComparison.Ordinal);
            if (b < 0 || b - a > 256) return null;
            return System.Net.WebUtility.HtmlDecode(xml.Substring(a, b - a)).Trim();
        }

        // "ms-resource:AppName" and its kin, as Windows resolves them for the package.
        private static string Resolve(string name, string full, string family)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return name;
            string res = name.Substring("ms-resource:".Length);
            string pkg = family.Substring(0, Math.Max(0, family.LastIndexOf('_')));
            string uri = res.StartsWith("//", StringComparison.Ordinal) ? "ms-resource:" + res
                : res.StartsWith("/", StringComparison.Ordinal) ? "ms-resource://" + pkg + res
                : "ms-resource://" + pkg + "/resources/" + res;
            StringBuilder sb = new StringBuilder(512);
            if (SHLoadIndirectString("@{" + full + "?" + uri + "}", sb, sb.Capacity, IntPtr.Zero) == 0) return sb.ToString();
            return null;
        }
    }
}
