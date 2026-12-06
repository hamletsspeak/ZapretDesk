using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal sealed class NetworkContext {
    static readonly string[] RouteSamples = {
        "1.1.1.1", "8.8.8.8", "129.6.15.28", "2606:4700:4700::1111", "2001:4860:4860::8888"
    };
    // Describe only recognized tools. Arbitrary adapter labels can expose work or account names.
    static readonly string[] VpnMarkers = {
        "happ tunnel", "happ-tun", "sing-tun", "wireguard", "wintun", "openvpn", "tap-windows",
        "tailscale", "zerotier", "cloudflare warp", "anyconnect", "cisco secure client",
        "forticlient", "fortinet ssl", "globalprotect", "pangp", "tunsafe", "amnezia", "nordlynx",
        "nordvpn", "mullvad", "protonvpn", "proton vpn", "outline", "dco adapter", "windscribe",
        "surfshark", "expressvpn", "hidemy", "softether", "vpn client", "vpn adapter"
    };

    internal readonly bool VpnActive, TunnelPossible, ProxyActive, ProxyPossible, Offline;
    internal readonly string Fingerprint;
    internal readonly string[] Report;

    NetworkContext(bool vpn, bool tunnel, bool proxy, bool proxyPossible, bool offline, string fingerprint, string[] report) {
        VpnActive=vpn;
        TunnelPossible=tunnel;
        ProxyActive=proxy;
        ProxyPossible=proxyPossible;
        Offline=offline;
        Fingerprint=fingerprint;
        Report=report;
    }

    internal static NetworkContext Read() {
        // These calls inspect the Windows route table without sending any packets.
        var routes=RouteSamples.Select(FindRoute).ToArray();
        var adapters=Adapters();
        var routed=adapters.Where(adapter=>routes.Any(index=>index!=0 && adapter.Owns(index))).ToArray();
        var suspected=adapters.Where(adapter=>adapter.Routable && (adapter.Marker!=null || adapter.GenericTunnel)).ToArray();
        var active=routed.Where(adapter=>adapter.Marker!=null).ToArray();
        bool rasPossible;
        var windowsVpn=ReadWindowsVpn(out rasPossible);
        bool vpn=active.Length>0 || windowsVpn.Length>0;
        bool tunnel=suspected.Length>0 || rasPossible;
        var proxy=ReadProxy();
        bool offline=routes.All(index=>index==0) && adapters.All(adapter=>!adapter.Gateway);
        var hints=new List<string> {
            offline?"Сеть · маршрут в интернет не найден":"Сеть · маршрут обнаружен",
            active.Length>0?"VPN/TUN · маршрут через распознанный адаптер ("+string.Join(", ",active.Select(a=>a.Marker).Distinct())+")":
                windowsVpn.Length>0?"VPN/TUN · Windows сообщает об активном VPN-соединении":
                tunnel?"VPN/TUN · найден возможный туннель; маршрут через него не подтверждён":"VPN/TUN · признаков активного туннеля не найдено",
            proxy.Explicit?"Прокси · обнаружена явная настройка Windows, PAC или переменной окружения":
                proxy.AutoDetect?"Прокси · включён автопоиск WPAD; использование прокси не подтверждено":
                proxy.Readable?"Прокси · явная настройка не обнаружена":"Прокси · Windows не сообщила настройки"
        };
        var scope=routed.Length>0?routed:adapters.Where(adapter=>adapter.Gateway).ToArray();
        string fingerprint=offline||scope.Length==0?null:Hash(new[]{"route:"+string.Join(",",routes),proxy.Identity}
            .Concat(scope.Select(adapter=>adapter.Key)).Concat(suspected.Select(adapter=>"tun:"+adapter.Key))
            .Concat(windowsVpn.Select(id=>"ras:"+id.ToString("N"))));
        return new NetworkContext(vpn,tunnel,proxy.Explicit,proxy.AutoDetect||!proxy.Readable,offline,fingerprint,hints.ToArray());
    }

    sealed class Adapter {
        internal uint V4, V6;
        internal bool Gateway, Routable, GenericTunnel;
        internal string Marker, Key;
        internal bool Owns(uint index) {return index==V4 || index==V6;}
    }

    static Adapter[] Adapters() {
        var result=new List<Adapter>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()) {
            if(nic.OperationalStatus!=OperationalStatus.Up || nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
            try {
                string label=(nic.Name+" "+nic.Description).ToLowerInvariant();
                if(label.Contains("windivert"))continue;
                var props=nic.GetIPProperties();
                var gateways=props.GatewayAddresses.Select(address=>address.Address).Where(IsRoutable).ToArray();
                var local=props.UnicastAddresses.Where(address=>IsRoutable(address.Address)).ToArray();
                uint v4=0,v6=0;
                if(nic.Supports(NetworkInterfaceComponent.IPv4))v4=(uint)props.GetIPv4Properties().Index;
                if(nic.Supports(NetworkInterfaceComponent.IPv6))v6=(uint)props.GetIPv6Properties().Index;
                var marker=AdapterMarker(label);
                bool generic=(nic.NetworkInterfaceType==NetworkInterfaceType.Tunnel || nic.NetworkInterfaceType==NetworkInterfaceType.Ppp) &&
                    !label.Contains("teredo")&&!label.Contains("isatap")&&!label.Contains("6to4")&&!label.Contains("pppoe");
                var signature=new[]{nic.Id,nic.NetworkInterfaceType.ToString(),props.DnsSuffix}
                    .Concat(local.Select(LocalPrefix)).Concat(gateways.Select(ip=>ip.ToString()))
                    .Concat(props.DnsAddresses.Select(ip=>ip.ToString()));
                result.Add(new Adapter {V4=v4,V6=v6,Gateway=gateways.Length!=0,Routable=local.Length!=0,
                    Marker=marker,GenericTunnel=generic,Key=Hash(signature)});
            } catch(NetworkInformationException) {
                // Interfaces can be removed between enumeration and reading their properties.
            }
        }
        return result.ToArray();
    }

    internal static string AdapterMarker(string text) {
        return VpnMarkers.FirstOrDefault(marker=>(text??"").IndexOf(marker,StringComparison.OrdinalIgnoreCase)>=0);
    }

    static bool IsRoutable(IPAddress ip) {
        if(IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))return false;
        if(ip.AddressFamily==AddressFamily.InterNetworkV6)return !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast;
        var bytes=ip.GetAddressBytes();
        return !(bytes[0]==169 && bytes[1]==254);
    }

    static string LocalPrefix(UnicastIPAddressInformation entry) {
        var address=entry.Address;
        byte[] bytes=address.GetAddressBytes();
        if(address.AddressFamily==AddressFamily.InterNetwork) {
            var mask=entry.IPv4Mask.GetAddressBytes();
            for(int i=0;i<4;i++)bytes[i]=(byte)(bytes[i]&mask[i]);
            return new IPAddress(bytes)+"/"+entry.IPv4Mask;
        }
        // Ignore rotating IPv6 interface identifiers.
        Array.Clear(bytes,8,8);
        return new IPAddress(bytes)+"/64";
    }

    static uint FindRoute(string address) {
        var ip=IPAddress.Parse(address);
        bool ipv4=ip.AddressFamily==AddressFamily.InterNetwork;
        byte[] sockaddr=new byte[ipv4?16:28];
        sockaddr[0]=ipv4?(byte)2:(byte)23;
        ip.GetAddressBytes().CopyTo(sockaddr,ipv4?4:8);
        uint index;
        return GetBestInterfaceEx(sockaddr,out index)==0?index:0;
    }

    static Guid[] ReadWindowsVpn(out bool possible) {
        possible=false;
        int size=Marshal.SizeOf(typeof(RasConnection));
        int capacity=size;
        var connected=new List<Guid>();
        // Connections may appear or disappear while Windows returns the required buffer size.
        for(int retry=0;retry<3;retry++) {
            int bytes=capacity, count;
            IntPtr buffer=Marshal.AllocHGlobal(capacity);
            try {
                Marshal.WriteInt32(buffer,size);
                uint status=RasEnumConnections(buffer,ref bytes,out count);
                if(status==603 && bytes>capacity && bytes<=size*1024) {capacity=bytes;continue;}
                if(status!=0 || count<0 || count>capacity/size)break;
                for(int i=0;i<count;i++) {
                    var entry=(RasConnection)Marshal.PtrToStructure(IntPtr.Add(buffer,i*size),typeof(RasConnection));
                    if(!string.Equals(entry.DeviceType,"vpn",StringComparison.OrdinalIgnoreCase))continue;
                    possible=true;
                    var state=new RasStatus {Size=Marshal.SizeOf(typeof(RasStatus))};
                    if(RasGetConnectStatus(entry.Handle,ref state)==0 && state.State==0x2000 && state.Error==0)
                        connected.Add(entry.Id);
                }
                break;
            } finally {Marshal.FreeHGlobal(buffer);}
        }
        return connected.ToArray();
    }

    sealed class Proxy {
        internal bool Explicit, AutoDetect, Readable;
        internal string Identity;
    }

    static Proxy ReadProxy() {
        UserProxy current=new UserProxy();
        MachineProxy machine=new MachineProxy();
        try {
            bool foundUser=WinHttpGetIEProxyConfigForCurrentUser(out current);
            bool foundMachine=WinHttpGetDefaultProxyConfiguration(out machine);
            var fixedUser=Marshal.PtrToStringUni(current.Address);
            var pac=Marshal.PtrToStringUni(current.Pac);
            var fixedMachine=machine.AccessType==3?Marshal.PtrToStringUni(machine.Address):null;
            string[] env={Environment.GetEnvironmentVariable("HTTPS_PROXY"),Environment.GetEnvironmentVariable("HTTP_PROXY"),
                Environment.GetEnvironmentVariable("ALL_PROXY")};
            var values=new[]{fixedUser,pac,fixedMachine}.Concat(env).Where(value=>!string.IsNullOrWhiteSpace(value)).ToArray();
            return new Proxy {Explicit=values.Length>0,AutoDetect=foundUser && current.AutoDetect,
                Readable=foundUser||foundMachine,Identity=Hash(values.Concat(new[]{
                    "wpad:"+(foundUser && current.AutoDetect),Marshal.PtrToStringUni(current.Bypass),
                    Marshal.PtrToStringUni(machine.Bypass),Environment.GetEnvironmentVariable("NO_PROXY")}))};
        } finally {
            foreach(var pointer in new[]{current.Address,current.Pac,current.Bypass,machine.Address,machine.Bypass})
                if(pointer!=IntPtr.Zero)GlobalFree(pointer);
        }
    }

    internal static string Hash(IEnumerable<string> values) {
        var parts=values.Where(value=>value!=null).Distinct(StringComparer.Ordinal).OrderBy(value=>value,StringComparer.Ordinal);
        using(var sha=SHA256.Create()) {
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",parts)))).Replace("-",String.Empty);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UserProxy {
        [MarshalAs(UnmanagedType.Bool)] public bool AutoDetect;
        public IntPtr Pac, Address, Bypass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MachineProxy {
        public uint AccessType;
        public IntPtr Address, Bypass;
    }

    // RAS structures are packed on a 4-byte boundary on both x86 and x64.
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode,Pack=4)]
    struct RasConnection {
        public int Size;
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=257)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=17)] public string DeviceType;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=129)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Phonebook;
        public uint SubEntry;
        public Guid Id;
        public uint Flags, LuidLow;
        public int LuidHigh;
        public Guid CorrelationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RasEndpoint {
        public uint Type, Address1, Address2, Address3, Address4;
    }

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode,Pack=4)]
    struct RasStatus {
        public int Size;
        public uint State, Error;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=17)] public string DeviceType;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=129)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=129)] public string Number;
        public RasEndpoint Local, Remote;
        public uint Substate;
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetBestInterfaceEx([In] byte[] address,out uint index);
    [DllImport("winhttp.dll",SetLastError=true)]
    static extern bool WinHttpGetIEProxyConfigForCurrentUser(out UserProxy config);
    [DllImport("winhttp.dll",SetLastError=true)]
    static extern bool WinHttpGetDefaultProxyConfiguration(out MachineProxy config);
    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("rasapi32.dll",CharSet=CharSet.Unicode)]
    static extern uint RasEnumConnections(IntPtr buffer,ref int bytes,out int count);
    [DllImport("rasapi32.dll",CharSet=CharSet.Unicode)]
    static extern uint RasGetConnectStatus(IntPtr connection,ref RasStatus status);
}
