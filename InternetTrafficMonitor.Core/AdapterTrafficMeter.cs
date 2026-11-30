using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace InternetTrafficMonitor.Core;

public sealed record AdapterCounterSample(DateTimeOffset ObservedAtUtc, long UptimeMilliseconds,
    IReadOnlyDictionary<string, TrafficBytes> Adapters);

public readonly record struct AdapterTrafficReading(AdapterCounterSample Counters, TrafficRates? Rates);

public sealed class AdapterTrafficMeter
{
    private Dictionary<string, TrafficBytes> _previous = [];
    private long _lastSample = Stopwatch.GetTimestamp();

    public AdapterTrafficReading Sample()
    {
        var current = new Dictionary<string, TrafficBytes>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            try
            {
                if (!adapter.GetIPProperties().GatewayAddresses.Any(entry =>
                        !entry.Address.Equals(IPAddress.Any) && !entry.Address.Equals(IPAddress.IPv6Any)))
                    continue;

                var statistics = adapter.GetIPStatistics();
                current[adapter.Id] = new(statistics.BytesReceived, statistics.BytesSent);
            }
            catch (NetworkInformationException)
            {
                // The interface may have disconnected between enumeration and the read.
            }
        }

        long timestamp = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastSample, timestamp);
        long received = 0, sent = 0;
        bool matched = false;
        foreach (var (id, counts) in current)
        {
            if (!_previous.TryGetValue(id, out var previous) ||
                counts.Download < previous.Download || counts.Upload < previous.Upload)
                continue;

            received += counts.Download - previous.Download;
            sent += counts.Upload - previous.Upload;
            matched = true;
        }

        _previous = current;
        _lastSample = timestamp;
        return new(new(DateTimeOffset.UtcNow, Environment.TickCount64, current),
            matched ? new TrafficBytes(received, sent).ToRates(elapsed) : null);
    }
}
