using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace InternetTrafficMonitor.Core;

public sealed record NetworkEndpoint(
    int ProcessId,
    string Protocol,
    IPEndPoint Local,
    IPEndPoint? Remote,
    TcpState? TcpState)
{
    public string LocalAddress => Local.Address.ToString();
    public string RemoteAddress => Remote?.Address.ToString() ?? "—";
    public int LocalPort => Local.Port;
    public int? RemotePort => Remote?.Port;
    public string State => TcpState?.ToString() ?? "Bound";
    internal bool IsCurrent => TcpState is not System.Net.NetworkInformation.TcpState.TimeWait
        and not System.Net.NetworkInformation.TcpState.Closed and not System.Net.NetworkInformation.TcpState.DeleteTcb;
    public bool HasRemotePeer => Remote is not null && IsCurrent;
    public bool HasNonLoopbackPeer => HasRemotePeer && !IPAddress.IsLoopback(
        Remote!.Address.IsIPv4MappedToIPv6 ? Remote.Address.MapToIPv4() : Remote.Address);
}

public sealed record NetworkApplication(
    string Key,
    string Name,
    string? ExecutablePath,
    IReadOnlyList<int> ProcessIds,
    IReadOnlyList<NetworkEndpoint> Endpoints)
{
    public int TcpPeers { get; } = Endpoints.Count(endpoint => endpoint.HasRemotePeer);
    public int UdpBindings { get; } = Endpoints.Count(endpoint => endpoint.TcpState is null);
    public bool HasNonLoopbackPeer { get; } = Endpoints.Any(endpoint => endpoint.HasNonLoopbackPeer);
    public IReadOnlyList<int> LocalTcpPorts { get; } = Endpoints
        .Where(endpoint => endpoint.IsCurrent && endpoint.TcpState is not null && endpoint.LocalPort > 0)
        .Select(endpoint => endpoint.LocalPort).Distinct().Order().ToArray();
    public IReadOnlyList<int> LocalUdpPorts { get; } = Endpoints
        .Where(endpoint => endpoint.TcpState is null && endpoint.LocalPort > 0)
        .Select(endpoint => endpoint.LocalPort).Distinct().Order().ToArray();
    public IReadOnlyList<int> RemoteTcpPorts { get; } = Endpoints
        .Where(endpoint => endpoint.HasRemotePeer && endpoint.RemotePort > 0)
        .Select(endpoint => endpoint.RemotePort!.Value).Distinct().Order().ToArray();
}

public static class NetworkSnapshot
{
    private const int IPv4 = 2;
    private const int IPv6 = 23;
    private const int TcpOwnerPidAll = 5;
    private const int UdpOwnerPid = 1;
    private const uint Success = 0;
    private const uint InsufficientBuffer = 122;

    public static IReadOnlyList<NetworkApplication> Read()
    {
        var endpoints = new List<NetworkEndpoint>();
        ReadTable<Tcp4>(GetExtendedTcpTable, IPv4, TcpOwnerPidAll, row => row.ToEndpoint(), endpoints);
        ReadTable<Tcp6>(GetExtendedTcpTable, IPv6, TcpOwnerPidAll, row => row.ToEndpoint(), endpoints);
        ReadTable<Udp4>(GetExtendedUdpTable, IPv4, UdpOwnerPid, row => row.ToEndpoint(), endpoints);
        ReadTable<Udp6>(GetExtendedUdpTable, IPv6, UdpOwnerPid, row => row.ToEndpoint(), endpoints);

        return endpoints.GroupBy(endpoint => endpoint.ProcessId)
            .Select(group => (Process: IdentifyProcess(group.Key), Endpoints: group))
            .GroupBy(group => group.Process.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var process = group.First().Process;
                return new NetworkApplication(process.Key, process.Name, process.Path,
                    group.Select(entry => entry.Endpoints.Key).Order().ToArray(),
                    group.SelectMany(entry => entry.Endpoints)
                        .OrderByDescending(endpoint => endpoint.HasRemotePeer)
                        .ThenBy(endpoint => endpoint.ProcessId)
                        .ThenBy(endpoint => endpoint.Protocol)
                        .ThenBy(endpoint => endpoint.Local.Port)
                        .ToArray());
            })
            .ToArray();
    }

    internal static (string Key, string Name, string? Path) IdentifyProcess(int id)
    {
        string name = id == 0 ? "Unassigned" : $"PID {id}";
        try
        {
            using var process = Process.GetProcessById(id);
            name = process.ProcessName;
            if (process.MainModule?.FileName is { Length: > 0 } path)
            {
                return (path, Path.GetFileName(path), path);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                             or Win32Exception or NotSupportedException)
        {
            // The process may have exited, or Windows may protect its image path.
        }

        return ($"pid:{id}", name, null);
    }

    private delegate uint ReadNativeTable(IntPtr buffer, ref int size, bool sort, int family, int tableClass, uint reserved);

    private static void ReadTable<TRow>(ReadNativeTable read, int family, int tableClass,
        Func<TRow, NetworkEndpoint> convert, List<NetworkEndpoint> output) where TRow : struct
    {
        int size = 0;
        uint status = read(IntPtr.Zero, ref size, false, family, tableClass, 0);
        for (int attempt = 0; status == InsufficientBuffer && attempt < 5; attempt++)
        {
            int capacity = size;
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                status = read(buffer, ref size, false, family, tableClass, 0);
                if (status != Success)
                    continue;

                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf<TRow>();
                if (count < 0 || count > (capacity - sizeof(uint)) / rowSize)
                    throw new InvalidOperationException("Windows returned an invalid endpoint table.");

                for (int index = 0; index < count; index++)
                {
                    var row = Marshal.PtrToStructure<TRow>(buffer + sizeof(uint) + index * rowSize);
                    output.Add(convert(row));
                }

                return;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        if (status != Success)
            throw new Win32Exception((int)status);
    }

    private static int Port(uint value) => (ushort)IPAddress.NetworkToHostOrder(unchecked((short)value));

    private static bool HasPeer(IPAddress address, TcpState state) =>
        state != TcpState.Listen && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size, bool sort, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedUdpTable(IntPtr buffer, ref int size, bool sort, int family, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct Tcp4
    {
        public TcpState State;
        public uint LocalAddress, LocalPort, RemoteAddress, RemotePort;
        public int Pid;

        public readonly NetworkEndpoint ToEndpoint()
        {
            var remote = new IPAddress(RemoteAddress);
            return new(Pid, "TCP / IPv4", new(new IPAddress(LocalAddress), Port(LocalPort)),
                HasPeer(remote, State) ? new(remote, Port(RemotePort)) : null, State);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Tcp6
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddress;
        public uint LocalScope, LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddress;
        public uint RemoteScope, RemotePort;
        public TcpState State;
        public int Pid;

        public readonly NetworkEndpoint ToEndpoint()
        {
            var remote = new IPAddress(RemoteAddress, RemoteScope);
            return new(Pid, "TCP / IPv6", new(new IPAddress(LocalAddress, LocalScope), Port(LocalPort)),
                HasPeer(remote, State) ? new(remote, Port(RemotePort)) : null, State);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Udp4
    {
        public uint LocalAddress, LocalPort;
        public int Pid;

        public readonly NetworkEndpoint ToEndpoint() =>
            new(Pid, "UDP / IPv4", new(new IPAddress(LocalAddress), Port(LocalPort)), null, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Udp6
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddress;
        public uint LocalScope, LocalPort;
        public int Pid;

        public readonly NetworkEndpoint ToEndpoint() =>
            new(Pid, "UDP / IPv6", new(new IPAddress(LocalAddress, LocalScope), Port(LocalPort)), null, null);
    }
}
