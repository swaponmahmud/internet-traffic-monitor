using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using InternetTrafficMonitor.Core;
using Microsoft.Win32;

internal sealed class WebsiteDnsForwarder(WebsiteActivityLog activity)
{
    private static readonly IPAddress[] Family =
        new[] { "1.1.1.3", "1.0.0.3", "2606:4700:4700::1113", "2606:4700:4700::1003" }.Select(IPAddress.Parse).ToArray();
    private static readonly string[] PrivateSuffixes = ["local", "lan", "internal", "home.arpa"];

    public Task RunAsync(CancellationToken shutdown) => Socket.OSSupportsIPv6
        ? Task.WhenAll(RunBindingAsync(IPAddress.Loopback, shutdown), RunBindingAsync(IPAddress.IPv6Loopback, shutdown))
        : RunBindingAsync(IPAddress.Loopback, shutdown);

    private async Task RunBindingAsync(IPAddress address, CancellationToken shutdown)
    {
        var endpoint = new IPEndPoint(address, WebsiteDns.Endpoint.Port);
        while (!shutdown.IsCancellationRequested)
        {
            if (!WebsiteFilter.NeedsBlockResponder())
            {
                await Task.Delay(TimeSpan.FromSeconds(1), shutdown).ConfigureAwait(false);
                continue;
            }

            using var udp = new UdpClient(address.AddressFamily) { ExclusiveAddressUse = true };
            var listener = new TcpListener(endpoint) { ExclusiveAddressUse = true };
            try
            {
                udp.Client.Bind(endpoint);
                listener.Start(16);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                var datagrams = ReplyToDatagramsAsync(udp, stop.Token);
                var connections = ReplyToConnectionsAsync(listener, stop.Token);
                var idle = WaitForIdleAsync(stop.Token);
                await Task.WhenAny(datagrams, connections, idle).ConfigureAwait(false);
                await stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(datagrams, connections, idle).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!shutdown.IsCancellationRequested) { }
            catch (SocketException) when (!shutdown.IsCancellationRequested)
            {
                // The next attempt recovers if a local resolver relinquishes the port.
            }
            finally { listener.Stop(); }

            await Task.Delay(TimeSpan.FromSeconds(1), shutdown).ConfigureAwait(false);
        }
    }

    private static async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (WebsiteFilter.NeedsBlockResponder())
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
    }

    private async Task ReplyToDatagramsAsync(UdpClient udp, CancellationToken shutdown)
    {
        var pending = new List<Task>(32);
        try
        {
            while (true)
            {
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                if (pending.Count >= 32)
                    await Task.WhenAny(pending).ConfigureAwait(false);
                else
                {
                    var request = await udp.ReceiveAsync(shutdown).ConfigureAwait(false);
                    pending.Add(ReplyToDatagramAsync(udp, request, shutdown));
                }
            }
        }
        finally { await Task.WhenAll(pending).ConfigureAwait(false); }
    }

    private async Task ReplyToDatagramAsync(UdpClient udp, UdpReceiveResult request, CancellationToken shutdown)
    {
        try
        {
            if (await AnswerAsync(request.Buffer, tcp: false, shutdown).ConfigureAwait(false) is { } reply)
                await udp.SendAsync(reply, request.RemoteEndPoint, shutdown).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException or IOException)
        {
            // A disconnected client or upstream server can drop an individual packet.
        }
    }

    private async Task ReplyToConnectionsAsync(TcpListener listener, CancellationToken shutdown)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(shutdown).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                using var stream = client.GetStream();
                if (await ReadPacketAsync(stream, timeout.Token).ConfigureAwait(false) is { Length: <= 4096 } query &&
                    await AnswerAsync(query, tcp: true, timeout.Token).ConfigureAwait(false) is { } reply)
                    await WritePacketAsync(stream, reply, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or SocketException ||
                (exception is OperationCanceledException && !shutdown.IsCancellationRequested))
            {
                // A malformed or disconnected local client should not prevent other requests.
            }
        }
    }

    private async Task<byte[]?> AnswerAsync(byte[] query, bool tcp, CancellationToken shutdown)
    {
        if (query.Length > 4096 || WebsiteDns.ReadQuestion(query, out int questionLength) is not { } domain)
            return null;
        if (domain == WebsiteDns.HealthName)
            return WebsiteDns.BlockReply(query);

        try
        {
            var settings = WebsiteFilter.Read();
            bool record = settings.AdultEnabled && settings.ActivitySession.HasValue &&
                WebsiteDns.IsWebsiteRequest(query, questionLength);
            var rule = !settings.AdultEnabled && settings.ManualFilteringPaused ? null : settings.Rules
                .Where(rule => Matches(domain, rule.Domain, rule.IncludeSubdomains))
                .MaxBy(rule => rule.Domain.Length);
            if (rule is { Allowed: false })
            {
                if (record)
                    activity.Record(settings, domain, WebsiteActivityResult.BlockedByRule);
                return WebsiteDns.BlockReply(query);
            }

            var adapters = settings.Adapters ?? [];
            bool privateName = !domain.Contains('.') ||
                PrivateSuffixes.Any(suffix => Matches(domain, suffix, true)) ||
                adapters.Any(adapter => !string.IsNullOrEmpty(adapter.Suffix) && Matches(domain, adapter.Suffix, true));
            bool usesFamilyResolver = settings.AdultEnabled && rule is null && !privateName;
            var upstream = usesFamilyResolver ? Family : OriginalResolvers(adapters, domain);
            foreach (var address in upstream.Take(4))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
                try
                {
                    var answer = tcp
                        ? await ForwardTcpAsync(query, address, timeout.Token).ConfigureAwait(false)
                        : await ForwardUdpAsync(query, address, timeout.Token).ConfigureAwait(false);
                    if (answer is { Length: >= 12 } && answer[0] == query[0] && answer[1] == query[1] &&
                        (answer[2] & 0x80) != 0)
                    {
                        if (record && (answer[2] & 0x02) == 0)
                            activity.Record(settings, domain, WebsiteDns.ClassifyActivity(answer, usesFamilyResolver));
                        return answer;
                    }
                }
                catch (Exception exception) when (exception is SocketException or IOException ||
                    (exception is OperationCanceledException && !shutdown.IsCancellationRequested))
                {
                    // Try the next resolver without changing the active filter.
                }
            }
            if (record)
                activity.Record(settings, domain, WebsiteActivityResult.DnsError);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                             or System.Security.SecurityException)
        {
            // Return a DNS failure if machine policy is temporarily unavailable.
        }
        return WebsiteDns.BlockReply(query, failureCode: 2);
    }

    private static bool Matches(string domain, string suffix, bool includeSubdomains) =>
        domain.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
        (includeSubdomains && domain.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));

    private static IPAddress[] OriginalResolvers(WebsiteAdapter[] adapters, string domain) => adapters
        .OrderByDescending(adapter => !string.IsNullOrEmpty(adapter.Suffix) && Matches(domain, adapter.Suffix, true))
        .SelectMany(adapter =>
        {
            string key = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + adapter.Id;
            string? dhcp = adapter.OriginalV4.Length == 0 ? Registry.GetValue(key, "DhcpNameServer", null) as string : null;
            return string.IsNullOrWhiteSpace(dhcp) ? adapter.Upstream :
                dhcp.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Concat(adapter.Upstream);
        })
        .Select(value => IPAddress.TryParse(value, out var address) ? address : null)
        .OfType<IPAddress>()
        .Where(address => !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any))
        .Distinct()
        .ToArray();

    private static async Task<byte[]> ForwardUdpAsync(byte[] query, IPAddress address, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(address.AddressFamily);
        client.Connect(address, 53);
        await client.SendAsync(query, cancellationToken).ConfigureAwait(false);
        return (await client.ReceiveAsync(cancellationToken).ConfigureAwait(false)).Buffer;
    }

    private static async Task<byte[]?> ForwardTcpAsync(byte[] query, IPAddress address, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(address.AddressFamily);
        await client.ConnectAsync(address, 53, cancellationToken).ConfigureAwait(false);
        using var stream = client.GetStream();
        await WritePacketAsync(stream, query, cancellationToken).ConfigureAwait(false);
        return await ReadPacketAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadPacketAsync(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[2];
        await stream.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadUInt16BigEndian(length);
        if (size < 12)
            return null;
        var packet = new byte[size];
        await stream.ReadExactlyAsync(packet, cancellationToken).ConfigureAwait(false);
        return packet;
    }

    private static async Task WritePacketAsync(Stream stream, byte[] packet, CancellationToken cancellationToken)
    {
        var length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)packet.Length);
        await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
    }
}
