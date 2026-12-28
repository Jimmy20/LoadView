using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;

namespace LoadView
{
    // What Windows says about one network interface, as far as the CONNECTION section needs it.
    internal struct AdapterFacts
    {
        public bool Known;           // read at all
        public int Index;
        public Guid Guid;            // the Wi-Fi API knows interfaces by this
        public string Description;   // "Intel(R) Wi-Fi 6E AX211 160MHz", "PANGP Virtual Ethernet Adapter Secure"
        public int Type;             // IF_TYPE: 6 Ethernet, 71 Wi-Fi, 23 PPP, 53 virtual, 131 tunnel, 243/244 mobile
        public int TunnelType;       // TUNNEL_TYPE, for a tunnel
        public int PhysicalMedium;   // NDIS_PHYSICAL_MEDIUM: 9 Wi-Fi, 10 Bluetooth, 14 Ethernet, 8 mobile, 0 unspecified
        public bool Hardware;        // a network card, rather than something software makes up
        public long LinkBitsPerSec;  // the receive link speed: what the adapter says it runs at
        public bool Up;
    }

    // What Windows makes of the connection as a whole (Network List Manager): nothing, a local network
    // only, or the internet - the same verdict as the network icon in the taskbar.
    internal enum NetReach { Unknown, None, Local, Internet }

    // The Wi-Fi link to the router, as far as Windows tells it without location permission (see
    // ConnEnv.ReadWifi). Zero = not known.
    internal sealed class WifiFacts
    {
        public int Phy;              // DOT11_PHY_TYPE: 7 = 802.11n, 8 = ac, 10 = ax, 11 = be
        public int FrequencyMhz;
        public int Channel;
        public int Rssi;             // dBm, below zero
        public bool Denied;          // Windows refused part of it: location access is off
    }

    // One look at the network: where the internet traffic goes, which router the computer reaches it
    // through, and what the link to that router is. Made on a worker thread and never changed after,
    // so the overlay can read it at any time.
    internal sealed class NetEnv
    {
        public bool Online;              // there is a route to the internet at all
        public bool Ipv4;                // ...and an IPv4 one (a network with IPv6 alone has none)
        public AdapterFacts Internet;    // the interface the pings to the internet leave by
        public IPAddress Router;         // null: none known (no IPv4 gateway, or only a VPN's)
        public AdapterFacts RouterAdapter;
        public bool Vpn;                 // the internet traffic goes through a VPN
        public bool Metered;             // Windows counts the connection as metered (a data plan, roaming)
        public bool Saver;               // battery saver is on
        public WifiFacts Wifi;           // the router's adapter is Wi-Fi and something could be read
        public NetReach Reach;
        public string NetworkId = "";    // changes whenever the path to the internet does
        public double ReadMs;            // what the look cost
    }

    // A default route, as the routing table has it.
    internal struct DefaultRoute
    {
        public int IfIndex;
        public IPAddress NextHop;        // 0.0.0.0: on the link itself (a VPN's, typically)
        public int Metric;
    }

    // Reads NetEnv: the routing table and the interfaces (IP Helper), the Network List Manager (the
    // connectivity and whether the connection is metered) and, for a Wi-Fi link, the WLAN API. Nothing
    // here needs administrator rights, and nothing sends a packet: it only asks Windows. Never on the
    // UI thread - the Network List Manager and the WLAN service are calls into other processes.
    internal static class ConnEnv
    {
        // iphlpapi.dll and wlanapi.dll are not KnownDLLs: they are taken from System32 alone, never from
        // the folder LoadView.exe sits in (see NativeGuard).
        [DllImport("iphlpapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);
        [DllImport("iphlpapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetIpForwardTable(IntPtr table, ref int size, bool order);
        [DllImport("iphlpapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetIfEntry2(IntPtr row);

        // MIB_IF_ROW2, read by offset (x64 and x86 alike: every field before the counters is 4-byte
        // aligned, and the link speeds are the first 8-byte ones).
        private const int RowSize = 1352;
        private const int OffIndex = 8, OffGuid = 12, OffDescription = 542, OffType = 1128, OffTunnelType = 1132,
            OffPhysicalMedium = 1140, OffFlags = 1152, OffOperStatus = 1156, OffRxSpeed = 1200;
        private const int DescriptionChars = 257;

        // Where the route to the internet is looked up for when the target is a name not yet resolved.
        // Only the routing table is consulted; nothing is sent to it.
        private static readonly IPAddress RouteProbe = IPAddress.Parse("1.1.1.1");

        // Null when the routing table or the interfaces could not be read.
        public static NetEnv Read(IPAddress internetTarget, bool wantWifi)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            NetEnv e = new NetEnv();
            try
            {
                IPAddress dest = internetTarget != null && internetTarget.AddressFamily == AddressFamily.InterNetwork
                    ? internetTarget : RouteProbe;
                int inetIf = BestInterface(dest);
                List<DefaultRoute> routes = DefaultRoutes();
                Dictionary<int, AdapterFacts> facts = new Dictionary<int, AdapterFacts>();
                if (inetIf > 0) facts[inetIf] = Facts(inetIf);
                foreach (DefaultRoute r in routes)
                    if (!facts.ContainsKey(r.IfIndex)) facts[r.IfIndex] = Facts(r.IfIndex);

                Choose(e, inetIf, routes, facts);
                e.Ipv4 = e.Online;
                if (wantWifi && e.RouterAdapter.Known && IsWifi(e.RouterAdapter)) e.Wifi = ReadWifi(e.RouterAdapter.Guid);
            }
            catch (Exception ex)
            {
                // Half a look would say "offline" and end an outage that is not over: none at all instead.
                Log.Write("connection: network", ex);
                return null;
            }
            bool metered;
            e.Reach = ReadNlm(out metered);
            e.Metered = metered;
            try { e.Saver = SystemBattery.SaverOn(); } catch (Exception) { }
            // No IPv4 route to the internet, but Windows sees a network (one with IPv6 alone, say): online,
            // with no router to compare with, and no way to an IPv4 target (see Ipv4).
            if (!e.Online && (e.Reach == NetReach.Internet || e.Reach == NetReach.Local)) e.Online = true;
            e.NetworkId = Id(e);
            e.ReadMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return e;
        }

        // Picks, from what was read, the interface the internet traffic leaves by, the router behind
        // it and whether a VPN is in between. Separate from the reading so that it can be tested on
        // made-up routing tables.
        //
        // The router is the gateway of a default route on an interface that is not a VPN: with a VPN
        // up, the internet traffic goes into the tunnel, but the router the tunnel itself runs through
        // - the one at home - is still what tells "me or the provider" apart. Of several, the one the
        // internet traffic uses if it is not a VPN, or else the lowest metric, which is the one Windows
        // prefers.
        internal static void Choose(NetEnv e, int inetIf, List<DefaultRoute> routes, Dictionary<int, AdapterFacts> facts)
        {
            AdapterFacts inet;
            if (inetIf > 0 && facts.TryGetValue(inetIf, out inet) && inet.Known)
            {
                e.Internet = inet;
                e.Online = inet.Up;
                e.Vpn = inet.Up && IsVpn(inet);
            }
            DefaultRoute best = new DefaultRoute();
            bool found = false;
            foreach (DefaultRoute r in routes)
            {
                AdapterFacts f;
                if (!facts.TryGetValue(r.IfIndex, out f) || !f.Known || !f.Up || IsVpn(f)) continue;
                if (r.NextHop == null || IsZero(r.NextHop)) continue;
                bool better = !found
                    || (r.IfIndex == inetIf && best.IfIndex != inetIf)
                    || (best.IfIndex != inetIf && r.Metric < best.Metric);
                if (better) { best = r; found = true; }
            }
            if (found)
            {
                e.Router = best.NextHop;
                e.RouterAdapter = facts[best.IfIndex];
            }
        }

        // The path to the internet: the interface it leaves by and the router behind it. Another network
        // that uses the same router address on the same interface (most home routers are 192.168.0.1 or
        // 192.168.1.1) looks the same here; a move between two such networks is usually seen anyway, as
        // the link goes down in between (offline), and otherwise passes for the same network.
        internal static string Id(NetEnv e)
        {
            if (!e.Online) return "offline";
            return e.Internet.Index.ToString(CultureInfo.InvariantCulture) + "|"
                + (e.Router != null ? e.Router.ToString() + "@" + e.RouterAdapter.Index.ToString(CultureInfo.InvariantCulture) : "-");
        }

        private static bool IsZero(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            for (int i = 0; i < b.Length; i++) if (b[i] != 0) return false;
            return true;
        }

        // ---------- VPN or not ----------

        internal const int IfEthernet = 6, IfPpp = 23, IfLoopback = 24, IfPropVirtual = 53, IfWifi = 71,
            IfTunnel = 131, IfMobile = 243, IfMobile6 = 244;
        internal const int MediumWifi = 9, MediumBluetooth = 10, MediumMobile = 8, MediumEthernet = 14;
        // Tunnels that carry IPv6 over IPv4 - Windows' own 6to4, ISATAP, Teredo, IP-HTTPS - rather than
        // anybody's traffic into another network.
        private static readonly int[] Ipv6Transition = { 11, 13, 14, 15 };

        // Whether the internet traffic going through this interface means a VPN. A network card never
        // does; neither do the software interfaces that are not one: Hyper-V's virtual switch (which a
        // host's own traffic goes through once it is external), the NIC teaming multiplexor, Windows'
        // WAN miniports (the plumbing under its dial-up connections, never the route itself), the
        // radios' virtual adapters (Wi-Fi Direct, Bluetooth tethering), loopbacks and Windows' IPv6
        // transition tunnels. What is left - a virtual Ethernet adapter of GlobalProtect, AnyConnect,
        // FortiClient or OpenVPN, WireGuard's and Tailscale's virtual interfaces, a tunnel, a dial-up
        // VPN - carries the traffic somewhere else first, which is all the badge says. A dial-up (PPP)
        // connection is a VPN unless its name says PPPoE: a line dialled from the computer itself.
        internal static bool IsVpn(AdapterFacts a)
        {
            if (!a.Known || a.Hardware) return false;
            string d = (a.Description ?? "").ToLowerInvariant();
            if (d.Contains("hyper-v virtual ethernet") || d.Contains("multiplexor") || d.StartsWith("wan miniport")
                || d.Contains("loopback") || d.Contains("vmware virtual ethernet") || d.Contains("virtualbox host-only")
                || d.Contains("wi-fi direct") || d.Contains("kernel debug")
                // The transition tunnels by name as well: one that is down reports no tunnel type.
                || d.Contains("6to4") || d.Contains("teredo") || d.Contains("isatap") || d.Contains("ip-https"))
                return false;
            if (a.Type == IfLoopback || a.Type == IfWifi || a.Type == IfMobile || a.Type == IfMobile6) return false;
            if (a.PhysicalMedium == MediumBluetooth || a.PhysicalMedium == MediumWifi || a.PhysicalMedium == MediumMobile)
                return false;
            if (a.Type == IfTunnel && Array.IndexOf(Ipv6Transition, a.TunnelType) >= 0) return false;
            if (a.Type == IfPpp) return !d.Contains("pppoe");
            return a.Type == IfEthernet || a.Type == IfPropVirtual || a.Type == IfTunnel || a.Type == 1;   // 1: "other"
        }

        internal static bool IsWifi(AdapterFacts a) { return a.Type == IfWifi || a.PhysicalMedium == MediumWifi; }

        internal static bool IsEthernet(AdapterFacts a)
        {
            return a.Hardware && a.Type == IfEthernet && (a.PhysicalMedium == MediumEthernet || a.PhysicalMedium == 0);
        }

        internal static bool IsMobile(AdapterFacts a)
        {
            return a.Type == IfMobile || a.Type == IfMobile6 || a.PhysicalMedium == MediumMobile;
        }

        // ---------- IP Helper ----------

        private static int BestInterface(IPAddress dest)
        {
            uint idx;
            uint addr = BitConverter.ToUInt32(dest.GetAddressBytes(), 0);   // network order, as in memory
            return GetBestInterface(addr, out idx) == 0 ? (int)idx : 0;
        }

        internal static List<DefaultRoute> DefaultRoutes()
        {
            List<DefaultRoute> list = new List<DefaultRoute>();
            int size = 0;
            GetIpForwardTable(IntPtr.Zero, ref size, false);
            if (size <= 0 || size > 4 * 1024 * 1024) return list;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetIpForwardTable(buf, ref size, false) != 0) return list;
                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = new IntPtr(buf.ToInt64() + 4 + i * 56);   // MIB_IPFORWARDROW: 14 DWORDs
                    if (Marshal.ReadInt32(row, 0) != 0 || Marshal.ReadInt32(row, 4) != 0) continue;   // 0.0.0.0/0 only
                    DefaultRoute r = new DefaultRoute();
                    r.NextHop = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 12)));
                    r.IfIndex = Marshal.ReadInt32(row, 16);
                    r.Metric = Marshal.ReadInt32(row, 36);
                    list.Add(r);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }


        internal static AdapterFacts Facts(int index)
        {
            AdapterFacts f = new AdapterFacts();
            f.Index = index;
            IntPtr row = Marshal.AllocHGlobal(RowSize);
            try
            {
                for (int i = 0; i < RowSize; i += 4) Marshal.WriteInt32(row, i, 0);
                Marshal.WriteInt32(row, OffIndex, index);
                if (GetIfEntry2(row) != 0) return f;
                f.Known = true;
                f.Guid = ReadGuid(row, OffGuid);
                f.Description = Marshal.PtrToStringUni(new IntPtr(row.ToInt64() + OffDescription));
                if (f.Description != null && f.Description.Length > DescriptionChars) f.Description = f.Description.Substring(0, DescriptionChars);
                f.Type = Marshal.ReadInt32(row, OffType);
                f.TunnelType = Marshal.ReadInt32(row, OffTunnelType);
                f.PhysicalMedium = Marshal.ReadInt32(row, OffPhysicalMedium);
                f.Hardware = (Marshal.ReadByte(row, OffFlags) & 1) != 0;
                f.Up = Marshal.ReadInt32(row, OffOperStatus) == 1;   // IfOperStatusUp
                f.LinkBitsPerSec = Marshal.ReadInt64(row, OffRxSpeed);
                if (f.LinkBitsPerSec < 0 || f.LinkBitsPerSec == long.MaxValue) f.LinkBitsPerSec = 0;
            }
            catch (Exception ex) { Log.Write("connection: interface " + index, ex); f.Known = false; }
            finally { Marshal.FreeHGlobal(row); }
            return f;
        }

        private static Guid ReadGuid(IntPtr p, int offset)
        {
            byte[] b = new byte[16];
            Marshal.Copy(new IntPtr(p.ToInt64() + offset), b, 0, 16);
            return new Guid(b);
        }

        // ---------- Network List Manager ----------

        private static readonly Guid NlmClsid = new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
        private const int NlmIpv4Internet = 0x40, NlmIpv6Internet = 0x400, NlmLocal = 0x10 | 0x20 | 0x100 | 0x200;

        // The same Network List Manager object answers this too: what the connection costs.
        [ComImport, Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface INetworkCostManager
        {
            [PreserveSig] int GetCost(out uint cost, IntPtr destination);   // destination null: the machine's
        }

        // NLM_CONNECTION_COST: a fixed or variable data plan, over or near its limit, or roaming.
        private const uint CostFixed = 0x2, CostVariable = 0x4, CostOverLimit = 0x10000, CostRoaming = 0x40000,
            CostNearLimit = 0x80000;

        // The connectivity Windows works out for the network icon. It knows the internet works by
        // fetching a test page (through a proxy, if there is one), so it still says "internet" where
        // only pings are blocked - which is what it is asked for here. And whether the connection is
        // metered, from the same object.
        internal static NetReach ReadNlm(out bool metered)
        {
            metered = false;
            object nlm = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(NlmClsid, false);
                if (t == null) return NetReach.Unknown;
                nlm = Activator.CreateInstance(t);
                int c = Convert.ToInt32(t.InvokeMember("GetConnectivity", BindingFlags.InvokeMethod, null, nlm, null),
                    CultureInfo.InvariantCulture);
                metered = Metered(nlm);
                return ReachOf(c);
            }
            catch (Exception ex) { Log.Write("connection: network list", ex); return NetReach.Unknown; }
            finally { if (nlm != null && Marshal.IsComObject(nlm)) Marshal.ReleaseComObject(nlm); }
        }

        private static bool Metered(object nlm)
        {
            try
            {
                INetworkCostManager costs = nlm as INetworkCostManager;
                uint cost;
                if (costs == null || costs.GetCost(out cost, IntPtr.Zero) != 0) return false;
                return MeteredCost(cost);
            }
            catch (Exception ex) { Log.Write("connection: network cost", ex); return false; }
        }

        internal static bool MeteredCost(uint cost)
        {
            return (cost & (CostFixed | CostVariable | CostOverLimit | CostRoaming | CostNearLimit)) != 0;
        }

        internal static NetReach ReachOf(int connectivity)
        {
            if ((connectivity & (NlmIpv4Internet | NlmIpv6Internet)) != 0) return NetReach.Internet;
            if ((connectivity & NlmLocal) != 0) return NetReach.Local;
            return NetReach.None;
        }

        // ---------- Wi-Fi ----------

        [DllImport("wlanapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opCode, IntPtr reserved,
            out int dataSize, out IntPtr data, out int valueType);
        [DllImport("wlanapi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void WlanFreeMemory(IntPtr p);

        private const int OpCurrentConnection = 7, OpChannel = 8, OpRealtimeQuality = 19, OpRssi = 0x10000102;
        private const int AccessDenied = 5;
        // Windows 11 24H2 (build 26100) made Wi-Fi details depend on location access; the current
        // connection carries the network's name and access point, so from that build on it is never
        // asked at all.
        private const int LocationGatedBuild = 26100;
        // The questions Windows refused: not asked again for the rest of the session.
        // Only the one look running at a time touches these.
        private static int _deniedOps;   // bits: 1 real-time quality, 2 current connection, 4 channel, 8 RSSI
        private static bool _wasDenied;

        private static bool LocationGated()
        {
            try { return Environment.OSVersion.Version.Build >= LocationGatedBuild; }
            catch (Exception) { return true; }
        }

        // What Windows tells about the Wi-Fi link without location access, which Windows 11 24H2 made a
        // condition for an app to learn about Wi-Fi networks (the network's name and its access point
        // above all). Asked in this order, each only for what is still missing:
        //   - the real-time link quality (Windows 11 24H2 and later): the standard, the frequency and
        //     the signal in dBm;
        //   - the current connection: the standard and a signal quality - only before 24H2, since it
        //     also carries the network's name;
        //   - the channel number and the signal in dBm, older and open.
        // A question refused once is not asked again this session. The network's name and the access
        // point are never read.
        internal static WifiFacts ReadWifi(Guid iface)
        {
            IntPtr h = IntPtr.Zero;
            int neg;
            try { if (WlanOpenHandle(2, IntPtr.Zero, out neg, out h) != 0) return null; }
            catch (Exception) { return null; }   // no WLAN service, or no wlanapi.dll (some Windows Server)
            WifiFacts w = new WifiFacts();
            try
            {
                IntPtr p; int size;
                int rc = Ask(h, iface, OpRealtimeQuality, 1, out p, out size);
                if (rc == 0)
                {
                    try
                    {
                        // WLAN_REALTIME_CONNECTION_QUALITY: phy, link quality, rx, tx, MLO, link count, then
                        // the links: id (padded), centre frequency in MHz, bandwidth, RSSI.
                        int phy = size >= 4 ? Marshal.ReadInt32(p, 0) : 0;
                        int links = size >= 24 ? Marshal.ReadInt32(p, 20) : 0;
                        if (phy > 0 && phy < 32) w.Phy = phy;
                        if (links >= 1 && size >= 40)
                        {
                            int f = Marshal.ReadInt32(p, 28), r = Marshal.ReadInt32(p, 36);
                            if (f >= 2000 && f <= 8000) w.FrequencyMhz = f;
                            if (r < 0 && r > -120) w.Rssi = r;
                        }
                    }
                    finally { WlanFreeMemory(p); }
                }
                if (w.Phy == 0 && !LocationGated())
                {
                    rc = Ask(h, iface, OpCurrentConnection, 2, out p, out size);
                    if (rc == 0)
                    {
                        try
                        {
                            // WLAN_CONNECTION_ATTRIBUTES: state, mode, profile name (256 chars), then the
                            // association: SSID, BSS type, BSSID, PHY type at 568, signal quality at 576.
                            if (size >= 580 && Marshal.ReadInt32(p, 0) == 1)   // wlan_interface_state_connected
                            {
                                int phy = Marshal.ReadInt32(p, 568), q = Marshal.ReadInt32(p, 576);
                                if (phy > 0 && phy < 32) w.Phy = phy;
                                if (w.Rssi == 0 && q > 0 && q <= 100) w.Rssi = q / 2 - 100;   // Windows' own mapping
                            }
                        }
                        finally { WlanFreeMemory(p); }
                    }
                }

                if (w.FrequencyMhz == 0)
                {
                    rc = Ask(h, iface, OpChannel, 4, out p, out size);
                    if (rc == 0)
                    {
                        try { int ch = size >= 4 ? Marshal.ReadInt32(p, 0) : 0; if (ch > 0 && ch <= 233) w.Channel = ch; }
                        finally { WlanFreeMemory(p); }
                    }
                }

                if (w.Rssi == 0)
                {
                    rc = Ask(h, iface, OpRssi, 8, out p, out size);
                    if (rc == 0)
                    {
                        try { int r = size >= 4 ? Marshal.ReadInt32(p, 0) : 0; if (r < 0 && r > -120) w.Rssi = r; }
                        finally { WlanFreeMemory(p); }
                    }
                }
            }
            catch (Exception ex) { Log.Write("connection: Wi-Fi", ex); }
            finally { try { WlanCloseHandle(h, IntPtr.Zero); } catch { } }
            w.Denied = _wasDenied;
            return w.Phy == 0 && w.FrequencyMhz == 0 && w.Channel == 0 && w.Rssi == 0 && !w.Denied ? null : w;
        }

        // One question, unless Windows has refused it before; a refusal is remembered.
        private static int Ask(IntPtr h, Guid iface, int op, int bit, out IntPtr data, out int size)
        {
            data = IntPtr.Zero;
            size = 0;
            if ((_deniedOps & bit) != 0) return AccessDenied;
            int type;
            int rc = WlanQueryInterface(h, ref iface, op, IntPtr.Zero, out size, out data, out type);
            if (rc != 0)
            {
                data = IntPtr.Zero;
                size = 0;
                if (rc == AccessDenied) { _deniedOps |= bit; _wasDenied = true; }
            }
            return rc;
        }

        // ---------- the target's address ----------

        // A host name's addresses, IPv4 and IPv6 (see ConnectionMonitor.Address for which is pinged);
        // null when the name does not resolve. Asked of Windows' own resolver (and its cache), on a worker
        // thread - it can take seconds when DNS is down.
        internal static IPAddress[] Resolve(string name)
        {
            try
            {
                List<IPAddress> usable = new List<IPAddress>();
                foreach (IPAddress a in Dns.GetHostAddresses(name))
                    if (a.AddressFamily == AddressFamily.InterNetwork || a.AddressFamily == AddressFamily.InterNetworkV6) usable.Add(a);
                if (usable.Count > 0) return usable.ToArray();
            }
            catch (Exception ex) { Log.Write("connection: resolving " + name, ex); }
            return null;
        }

        // ---------- words for the link ----------

        // "Wi-Fi 6", "Wi-Fi 6E", "Wi-Fi 7", or plain "Wi-Fi" for the older standards and the unknown.
        internal static string WifiName(int phy, int frequencyMhz)
        {
            switch (phy)
            {
                case 7: return "Wi-Fi 4";
                case 8: return "Wi-Fi 5";
                case 10: return frequencyMhz >= 5925 ? "Wi-Fi 6E" : "Wi-Fi 6";
                case 11: return "Wi-Fi 7";
            }
            return "Wi-Fi";
        }

        // The band, from the frequency where it is known, else from the channel - which can be
        // ambiguous: 6 GHz channels are numbered 1, 5, 9 ... 233, sharing numbers with 2.4 GHz (1, 5, 9,
        // 13) and with the upper 5 GHz channels (149 ... 177). Those get a band only when the standard
        // rules 6 GHz out (it takes Wi-Fi 6 or later); otherwise none is shown. Below 149 no 5 GHz
        // channel has such a number, so there it is 6 GHz.
        internal static string Band(int frequencyMhz, int channel, int phy)
        {
            if (frequencyMhz >= 2400 && frequencyMhz < 2500) return "2.4 GHz";
            if (frequencyMhz >= 5150 && frequencyMhz < 5925) return "5 GHz";
            if (frequencyMhz >= 5925 && frequencyMhz <= 7125) return "6 GHz";
            if (channel <= 0) return null;
            bool six = channel % 4 == 1 && channel <= 233;
            bool mayBeSix = six && (phy == 0 || phy >= 10);
            if (channel <= 14) return mayBeSix ? null : "2.4 GHz";
            if (six && channel < 149) return "6 GHz";
            if (channel >= 32 && channel <= 177) return mayBeSix ? null : "5 GHz";
            return six ? "6 GHz" : null;
        }

        // A link speed the way it is sold: "1 Gb/s", "2.5 Gb/s", "100 Mb/s", "1201 Mb/s".
        internal static string Speed(long bitsPerSec)
        {
            if (bitsPerSec <= 0) return null;
            double mb = bitsPerSec / 1e6;
            if (mb >= 1000 && Math.Abs(mb / 1000 - Math.Round(mb / 100) / 10) < 0.001)
                return (mb / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " Gb/s";
            return mb.ToString(mb < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " Mb/s";
        }
    }
}
