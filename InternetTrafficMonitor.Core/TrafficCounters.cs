using System.Net;

namespace InternetTrafficMonitor.Core;

public readonly record struct TrafficBytes(long Download, long Upload)
{
    public TrafficRates ToRates(TimeSpan elapsed) => elapsed.TotalSeconds > 0
        ? new(Download * 0.000008 / elapsed.TotalSeconds, Upload * 0.000008 / elapsed.TotalSeconds)
        : default;
}

public readonly record struct TrafficRates(double DownloadMbps, double UploadMbps)
{
    public double TotalMbps => DownloadMbps + UploadMbps;
}

public sealed record PeerTraffic(IPAddress Address, bool IsPublic, TrafficRates Rate, TrafficBytes SinceStart);

public sealed record ApplicationTraffic(string Path, TrafficRates Rate, TrafficBytes Bytes, string RemoteAddress);

public sealed record TrafficSnapshot(TrafficRates PublicRate, IReadOnlyList<PeerTraffic> Peers, bool PeerLimitReached,
    IReadOnlyList<ApplicationTraffic>? Applications = null);

public sealed class TrafficCounters
{
    private const int MaximumPeers = 4096;
    private readonly Dictionary<IPAddress, PeerCounter> _peers = [];
    private readonly Dictionary<string, (TrafficBytes Bytes, IPAddress Remote)> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private TrafficBytes _publicInterval;
    private bool _peerLimitReached;

    public void Record(IPAddress address, int bytes, bool upload, string? executablePath = null)
    {
        if (bytes <= 0)
            return;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return;

        lock (_gate)
        {
            if (executablePath is { Length: > 0 and <= 1024 } && IsPublicAddress(address))
            {
                if (_apps.TryGetValue(executablePath, out var application))
                    _apps[executablePath] = (Add(application.Bytes, bytes, upload), address);
                else if (_apps.Count < 512)
                    _apps.Add(executablePath, (Add(default, bytes, upload), address));
            }
            if (!_peers.TryGetValue(address, out var peer))
            {
                bool isPublic = IsPublicAddress(address);
                if (_peers.Count == MaximumPeers)
                {
                    _peerLimitReached = true;
                    if (isPublic)
                        _publicInterval = Add(_publicInterval, bytes, upload);
                    return;
                }

                peer = new PeerCounter(isPublic);
                _peers.Add(address, peer);
            }

            peer.Interval = Add(peer.Interval, bytes, upload);
            peer.Total = Add(peer.Total, bytes, upload);
            if (peer.IsPublic)
                _publicInterval = Add(_publicInterval, bytes, upload);
        }
    }

    public TrafficSnapshot Sample(TimeSpan elapsed)
    {
        lock (_gate)
        {
            var rows = new List<PeerTraffic>(_peers.Count);
            foreach (var (address, counter) in _peers)
            {
                rows.Add(new(address, counter.IsPublic, counter.Interval.ToRates(elapsed), counter.Total));
                counter.Interval = default;
            }

            var apps = _apps.Select(pair => new ApplicationTraffic(pair.Key, pair.Value.Bytes.ToRates(elapsed),
                pair.Value.Bytes, pair.Value.Remote.ToString())).ToArray();
            var snapshot = new TrafficSnapshot(_publicInterval.ToRates(elapsed), rows, _peerLimitReached, apps);
            _publicInterval = default;
            _apps.Clear();
            return snapshot;
        }
    }

    private static TrafficBytes Add(TrafficBytes counts, int bytes, bool upload) =>
        upload ? counts with { Upload = counts.Upload + bytes } : counts with { Download = counts.Download + bytes };

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        Span<byte> bytes = stackalloc byte[16];
        if (!address.TryWriteBytes(bytes, out int length))
            return false;

        if (length == 16)
            return (bytes[0] & 0xe0) == 0x20 &&
                !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8) &&
                !(bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0);

        return bytes[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 when bytes[1] is >= 64 and <= 127 => false,
            169 when bytes[1] == 254 => false,
            172 when bytes[1] is >= 16 and <= 31 => false,
            192 when bytes[1] == 168 || (bytes[1] == 0 && bytes[2] is 0 or 2) => false,
            198 when bytes[1] is 18 or 19 || (bytes[1] == 51 && bytes[2] == 100) => false,
            203 when bytes[1] == 0 && bytes[2] == 113 => false,
            _ => true
        };
    }

    private sealed class PeerCounter(bool isPublic)
    {
        public bool IsPublic { get; } = isPublic;
        public TrafficBytes Interval;
        public TrafficBytes Total;
    }
}
