using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

sealed class DnsProbeRoutes {
    readonly Dictionary<IPAddress,DnsProbeRoute> paths;
    internal readonly string Signature;

    internal DnsProbeRoutes(DnsAdapterInfo adapter, IEnumerable<IPAddress> servers) {
        paths = servers.Distinct().ToDictionary(server => server, server => DnsProbeRoute.Find(adapter, server));
        Signature = string.Join("|", paths.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal)
            .Select(pair => pair.Key + "=" + (pair.Value == null ? "-" : pair.Value.Signature)));
    }

    internal DnsProbeRoute Find(IPAddress server) { return paths[server]; }
}

sealed class DnsProbeRoute {
    const int UnicastInterface = 31; // IP_UNICAST_IF and IPV6_UNICAST_IF.
    readonly int index;
    readonly IPAddress local;
    internal readonly string Signature;

    DnsProbeRoute(int index, IPAddress local, Route route) {
        this.index = index;
        this.local = local;
        Signature = index + "/" + local + "/" + route.Destination.Address.ToAddress() +
            "/" + route.Destination.Length + "/" + route.NextHop.ToAddress() + "/" + route.Metric;
    }

    internal static DnsProbeRoute Find(DnsAdapterInfo adapter, IPAddress server) {
        int index = server.AddressFamily == AddressFamily.InterNetwork ? adapter.Ipv4Index : adapter.Ipv6Index;
        if (index <= 0) return null;

        ulong luid;
        var id = adapter.Id;
        uint error = ConvertInterfaceGuidToLuid(ref id, out luid);
        if (error != 0) throw new Win32Exception((int)error);

        var destination = new SocketAddressInet(server);
        Route route;
        SocketAddressInet source;
        if (GetBestRoute2(ref luid, 0, IntPtr.Zero, ref destination, 0, out route, out source) != 0 ||
            route.InterfaceIndex != (uint)index || source.Family != destination.Family) return null;
        var address = source.ToAddress();
        return address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            ? null : new DnsProbeRoute(index, address, route);
    }

    internal void Bind(Socket socket) {
        bool ipv4 = local.AddressFamily == AddressFamily.InterNetwork;
        var level = ipv4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
        // Winsock takes an IPv4 index in network byte order and an IPv6 index in host byte order.
        int option = ipv4 ? IPAddress.HostToNetworkOrder(index) : index;
        try {
            socket.SetSocketOption(level, (SocketOptionName)UnicastInterface, option);
            socket.Bind(new IPEndPoint(local, 0));
        } catch (SocketException error) {
            throw new DnsInterfaceUnavailableException(error);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 28)]
    struct SocketAddressInet {
        [FieldOffset(0)] internal ushort Family;
        [FieldOffset(4)] uint ipv4;
        [FieldOffset(8)] uint ipv6Part1;
        [FieldOffset(12)] uint ipv6Part2;
        [FieldOffset(16)] uint ipv6Part3;
        [FieldOffset(20)] uint ipv6Part4;
        [FieldOffset(24)] uint scope;

        internal SocketAddressInet(IPAddress address) : this() {
            Family = (ushort)address.AddressFamily;
            var bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork) ipv4 = BitConverter.ToUInt32(bytes, 0);
            else {
                ipv6Part1 = BitConverter.ToUInt32(bytes, 0);
                ipv6Part2 = BitConverter.ToUInt32(bytes, 4);
                ipv6Part3 = BitConverter.ToUInt32(bytes, 8);
                ipv6Part4 = BitConverter.ToUInt32(bytes, 12);
                scope = (uint)address.ScopeId;
            }
        }

        internal IPAddress ToAddress() {
            if (Family == (ushort)AddressFamily.InterNetwork) return new IPAddress(BitConverter.GetBytes(ipv4));
            if (Family != (ushort)AddressFamily.InterNetworkV6) return IPAddress.None;
            var bytes = BitConverter.GetBytes(ipv6Part1).Concat(BitConverter.GetBytes(ipv6Part2))
                .Concat(BitConverter.GetBytes(ipv6Part3)).Concat(BitConverter.GetBytes(ipv6Part4)).ToArray();
            return new IPAddress(bytes, scope);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NetworkPrefix {
        internal SocketAddressInet Address;
        internal byte Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Route {
        internal ulong InterfaceLuid;
        internal uint InterfaceIndex;
        internal NetworkPrefix Destination;
        internal SocketAddressInet NextHop;
        internal byte SitePrefixLength;
        internal uint ValidLifetime, PreferredLifetime, Metric, Protocol;
        internal byte Loopback, AutoconfigureAddress, Publish, Immortal;
        internal uint Age, Origin;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    static extern uint ConvertInterfaceGuidToLuid(ref Guid interfaceGuid, out ulong interfaceLuid);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    static extern uint GetBestRoute2(ref ulong interfaceLuid, uint interfaceIndex, IntPtr source,
        ref SocketAddressInet destination, uint sortOptions, out Route route, out SocketAddressInet bestSource);
}

sealed class DnsInterfaceUnavailableException : IOException {
    internal DnsInterfaceUnavailableException(Exception inner) : base("Проверка на этом адаптере недоступна", inner) {}
}
