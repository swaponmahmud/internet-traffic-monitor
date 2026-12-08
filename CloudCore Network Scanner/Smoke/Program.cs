using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using CloudCoreNetworkScanner.Scanner;

CheckPlanParsing();
await CheckLoopbackProbesAsync();
await CheckCancellationAsync();
await UpdateSmoke.RunAsync();
Console.WriteLine("Network scanner smoke checks passed.");

static void CheckPlanParsing()
{
    var single = ScanPlan.Create("127.0.0.1", "", ScanMode.Ping, 250);
    Require(single.TargetCount == 1 && single.GetAddress(0).Equals(IPAddress.Loopback), "Single loopback address");

    var subnet = ScanPlan.Create("192.168.12.66/26", "", ScanMode.Ping, 250);
    Require(subnet.TargetCount == 64, "CIDR count");
    Require(subnet.GetAddress(0).ToString() == "192.168.12.64", "CIDR first address");
    Require(subnet.GetAddress(63).ToString() == "192.168.12.127", "CIDR last address");
    Require(ScanPlan.Create("10.0.0.1/32", "", ScanMode.Ping, 250).TargetCount == 1, "Single-host CIDR");
    Require(ScanPlan.Create("10.0.0.1/31", "", ScanMode.Ping, 250).TargetCount == 2, "Two-host CIDR");

    var publicBlock = ScanPlan.Create("203.0.113.42/24", "22,80,443", ScanMode.PingAndTcp, 250);
    Require(publicBlock.TargetCount == 256 && publicBlock.GetAddress(0).ToString() == "203.0.113.0"
        && publicBlock.GetAddress(255).ToString() == "203.0.113.255", "A non-private /24 normalizes to all 256 addresses");
    var publicSingle = ScanPlan.Create("198.51.100.5", "443", ScanMode.Tcp, 250);
    Require(publicSingle.TargetCount == 1 && publicSingle.GetAddress(0).ToString() == "198.51.100.5", "Single non-private IPv4 address");
    Require(ScanPlan.Create("172.15.255.254-172.16.0.1", "", ScanMode.Ping, 250).TargetCount == 4,
        "An IPv4 range can cross into private address space");

    var range = ScanPlan.Create("172.16.1.254 - 172.16.2.1", "443, 80-82, 81-92, 81, 445", ScanMode.Tcp, 250);
    Require(range.TargetCount == 4 && range.GetAddress(3).ToString() == "172.16.2.1", "Inclusive cross-octet range");
    Require(range.Ports.SequenceEqual(Enumerable.Range(80, 13).Append(443).Append(445)), "Sorted and deduplicated port ranges");
    Require(ScanPlan.Create("127.0.0.1", "1-65535", ScanMode.Tcp, 250).Ports.Count == 65535, "Full TCP port range on one IP");
    Require(ScanPlan.Create("10.0.0.1/20", "1-64", ScanMode.Tcp, 250).TargetCount == 4096, "Maximum planned check count");
    Require(single.Ports.Count == 0, "Ping mode has no TCP checks");

    Reject(() => ScanPlan.Create("127.0.0.1/0", "", ScanMode.Ping, 250), "All-network CIDR");
    Reject(() => ScanPlan.Create("127.0.0.1-192.168.1.2", "", ScanMode.Ping, 250), "Range exceeds the scan size limit");
    Reject(() => ScanPlan.Create("0.0.0.0", "", ScanMode.Ping, 250), "Unspecified IPv4 address");
    Reject(() => ScanPlan.Create("224.0.0.1", "", ScanMode.Ping, 250), "IPv4 multicast address");
    Reject(() => ScanPlan.Create("223.255.255.254-224.0.0.1", "", ScanMode.Ping, 250), "Range enters IPv4 multicast space");
    Reject(() => ScanPlan.Create("255.255.255.255", "", ScanMode.Ping, 250), "Limited broadcast address");
    Reject(() => ScanPlan.Create("192.168.1.2-192.168.1.1", "", ScanMode.Ping, 250), "Reversed range");
    Reject(() => ScanPlan.Create("127.1", "", ScanMode.Ping, 250), "Abbreviated address");
    Reject(() => ScanPlan.Create("0127.0.0.1", "", ScanMode.Ping, 250), "Noncanonical address");
    Reject(() => ScanPlan.Create("::1", "", ScanMode.Ping, 250), "IPv6 address");
    Reject(() => ScanPlan.Create("10.0.0.1/19", "", ScanMode.Ping, 250), "Target count exceeds limit");
    Reject(() => ScanPlan.Create("10.0.0.1/20", "1-65", ScanMode.Tcp, 250), "TCP check count exceeds limit");
    Reject(() => ScanPlan.Create("127.0.0.1", "65536", ScanMode.Tcp, 250), "Port above valid range");
    Reject(() => ScanPlan.Create("127.0.0.1", "0", ScanMode.Tcp, 250), "Port zero");
    Reject(() => ScanPlan.Create("127.0.0.1", "80,", ScanMode.Tcp, 250), "Empty port list entry");
    Reject(() => ScanPlan.Create("127.0.0.1", "100-99", ScanMode.Tcp, 250), "Reversed TCP range");
    Reject(() => ScanPlan.Create("127.0.0.1", "", ScanMode.PingAndTcp, 250), "Combined mode without ports");
    Reject(() => ScanPlan.Create("127.0.0.1", "", ScanMode.Ping, 0), "Invalid timeout");
}

static async Task CheckLoopbackProbesAsync()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var openPort = ((IPEndPoint)listener.LocalEndpoint).Port;

    using var nonListeningSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    nonListeningSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    var closedPort = ((IPEndPoint)nonListeningSocket.LocalEndPoint!).Port;

    var results = new ConcurrentQueue<ScanResult>();
    var ports = $"{closedPort}, {openPort}-{openPort}, {openPort}";
    await NetworkScanner.RunAsync(ScanPlan.Create("127.0.0.1", ports, ScanMode.Tcp, 1000), results.Enqueue, CancellationToken.None);
    var result = results.Single();
    Require(result.Address == "127.0.0.1", "TCP scan returns the requested address");
    Require(result.PingSucceeded is null && result.PingMilliseconds is null, "TCP scan skips ping");
    Require(result.OpenPorts.SequenceEqual([openPort]), "TCP scan distinguishes open and closed ports");

    results.Clear();
    await NetworkScanner.RunAsync(ScanPlan.Create("127.0.0.1/32", "ignored", ScanMode.Ping, 1000), results.Enqueue, CancellationToken.None);
    result = results.Single();
    Require(result.PingSucceeded is true && result.PingMilliseconds is >= 0, "Loopback replies to ping");
    Require(result.OpenPorts.Count == 0, "Ping scan skips TCP");

    results.Clear();
    await NetworkScanner.RunAsync(ScanPlan.Create("127.0.0.1-127.0.0.2", ports, ScanMode.PingAndTcp, 1000), results.Enqueue, CancellationToken.None);
    Require(results.Count == 2 && results.Select(item => item.Address).Distinct().Count() == 2, "One combined result per address");
    result = results.Single(item => item.Address == "127.0.0.1");
    Require(result.PingSucceeded is true && result.OpenPorts.SequenceEqual([openPort]), "Combined scan reports ping and TCP observations");
}

static async Task CheckCancellationAsync()
{
    var plan = ScanPlan.Create("127.0.0.1/24", "", ScanMode.Ping, 1000);
    using var cancellation = new CancellationTokenSource();
    var reported = 0;
    try
    {
        await NetworkScanner.RunAsync(plan, _ =>
        {
            Interlocked.Increment(ref reported);
            cancellation.Cancel();
        }, cancellation.Token);
        throw new InvalidOperationException("The scan did not observe cancellation.");
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        Require(reported > 0 && reported < plan.TargetCount, "Cancellation stops outstanding checks");
    }
}

static void Reject(Action createPlan, string check)
{
    try
    {
        createPlan();
    }
    catch (ArgumentException)
    {
        return;
    }

    throw new InvalidOperationException($"Expected validation failure for {check}.");
}

static void Require(bool condition, string check)
{
    if (!condition)
        throw new InvalidOperationException($"Check failed: {check}.");
}
