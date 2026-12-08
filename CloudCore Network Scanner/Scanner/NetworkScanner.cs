using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace CloudCoreNetworkScanner.Scanner;

public sealed record ScanResult(string Address, bool? PingSucceeded, long? PingMilliseconds, IReadOnlyList<int> OpenPorts);

public static class NetworkScanner
{
    private const int MaxConcurrentProbes = 64;

    // Report callbacks can run concurrently. Each completed address is reported once.
    public static Task RunAsync(ScanPlan plan, Action<ScanResult> report, CancellationToken cancellationToken)
    {
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxConcurrentProbes,
            CancellationToken = cancellationToken
        };

        return Parallel.ForEachAsync(CreateProbes(plan), options, async (probe, token) =>
        {
            var (target, port) = probe;
            if (port is int tcpPort)
            {
                if (await IsPortOpenAsync(target.Address, tcpPort, plan.Timeout, token).ConfigureAwait(false))
                    target.OpenPorts.Add(tcpPort);
            }
            else
            {
                target.PingMilliseconds = await PingAsync(target.Address, plan.Timeout, token).ConfigureAwait(false);
                target.PingSucceeded = target.PingMilliseconds.HasValue;
            }

            token.ThrowIfCancellationRequested();
            if (Interlocked.Decrement(ref target.RemainingProbes) == 0)
                report(new ScanResult(target.Address.ToString(), target.PingSucceeded, target.PingMilliseconds,
                    target.OpenPorts.Order().ToArray()));
        });
    }

    private static IEnumerable<(Target Target, int? Port)> CreateProbes(ScanPlan plan)
    {
        var includePing = plan.Mode != ScanMode.Tcp;
        var probesPerTarget = plan.Ports.Count + (includePing ? 1 : 0);
        for (var index = 0; index < plan.TargetCount; index++)
        {
            var target = new Target(plan.GetAddress(index), probesPerTarget);
            if (includePing)
                yield return (target, null);

            foreach (var port in plan.Ports)
                yield return (target, port);
        }
    }

    private static async Task<long?> PingAsync(IPAddress address, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(address, timeout, cancellationToken: cancellationToken).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException)
        {
            return null;
        }
    }

    private static async Task<bool> IsPortOpenAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeTimeout.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), probeTimeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class Target(IPAddress address, int probeCount)
    {
        public IPAddress Address { get; } = address;
        public ConcurrentBag<int> OpenPorts { get; } = [];
        public bool? PingSucceeded { get; set; }
        public long? PingMilliseconds { get; set; }
        public int RemainingProbes = probeCount;
    }
}
