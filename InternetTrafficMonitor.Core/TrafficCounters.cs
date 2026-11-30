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

public sealed record TrafficSnapshot(TrafficRates PublicRate, IReadOnlyList<PeerTraffic> Peers, bool PeerLimitReached);

public sealed class TrafficCounters
{
    private const int MaximumPeers = 4096;
    private readonly Dictionary<IPAddress, PeerCounter> _peers = [];
    private readonly object _gate = new();
    private TrafficBytes _publicInterval;
    private bool _peerLimitReached;

    public void Record(IPAddress address, int bytes, bool upload)
    {
        if (bytes <= 0)
            return;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return;

        lock (_gate)
        {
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

            var snapshot = new TrafficSnapshot(_publicInterval.ToRates(elapsed), rows, _peerLimitReached);
            _publicInterval = default;
            return snapshot;
        }
    }

    private static TrafficBytes Add(TrafficBytes counts, int bytes, bool upload) =>
        upload ? counts with { Upload = counts.Upload + bytes } : counts with { Download = counts.Download + bytes };

    private static bool IsPublicAddress(IPAddress address)
    {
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
