using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace InternetTrafficMonitor.Core;

public sealed record NetworkDiagnostic(string Test, string Result);

public static class NetworkDiagnostics
{
    public static async Task<NetworkDiagnostic[]> RunAsync()
    {
        var gateway = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().GatewayAddresses)
            .Select(item => item.Address)
            .Where(address => !IPAddress.Any.Equals(address) && !IPAddress.IPv6Any.Equals(address))
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .FirstOrDefault();

        var dns = TestDnsAsync();
        var router = gateway is null
            ? Task.FromResult(new NetworkDiagnostic("Default gateway", "No active default gateway found."))
            : TestGatewayAsync(gateway);
        return await Task.WhenAll(router, dns).ConfigureAwait(false);
    }

    private static async Task<NetworkDiagnostic> TestDnsAsync()
    {
        var started = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var addresses = await Dns.GetHostAddressesAsync("example.com", timeout.Token).ConfigureAwait(false);
            return new("Windows DNS", addresses.Length > 0
                ? $"example.com resolved in {started.Elapsed.TotalMilliseconds:0} ms."
                : "Windows DNS returned no addresses.");
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return new("Windows DNS", "example.com could not be resolved within the test.");
        }
    }

    private static async Task<NetworkDiagnostic> TestGatewayAsync(IPAddress gateway)
    {
        using var ping = new Ping();
        var times = new List<long>(4);
        for (int i = 0; i < 4; i++)
        {
            try
            {
                var reply = await ping.SendPingAsync(gateway, 900).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                    times.Add(reply.RoundtripTime);
            }
            catch (PingException) { }
        }

        string loss = $"{(4 - times.Count) * 25}% ICMP loss";
        return new("Default gateway", times.Count > 0
            ? $"{gateway} · {times.Average():0.0} ms average · {loss}"
            : $"{gateway} did not answer ICMP · {loss}");
    }
}
