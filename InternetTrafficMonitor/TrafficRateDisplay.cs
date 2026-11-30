namespace InternetTrafficMonitor;

internal static class TrafficRateDisplay
{
    public static string Format(double? mbps) => mbps switch
    {
        null => "—",
        >= 1000 => $"{mbps / 1000:0.00} Gbps",
        >= 1 or 0 => $"{mbps:0.00} Mbps",
        _ => $"{mbps * 1000:0.0} kbps"
    };
}
