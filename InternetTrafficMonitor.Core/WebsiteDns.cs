using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace InternetTrafficMonitor.Core;

public static partial class WebsiteDns
{
    public const string HealthName = "web-filter-health.cloudcoresoft.invalid";
    private static readonly byte[] HealthWireName = EncodeName(HealthName);
    public static IPEndPoint Endpoint => new(IPAddress.Loopback, 53);

    public static string? ReadQuestion(ReadOnlySpan<byte> query, out int length)
    {
        const int headerSize = 12;
        length = 0;
        if (query.Length < headerSize + 5 || (query[2] & 0xf8) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(query[4..]) != 1)
            return null;

        int position = headerSize;
        var labels = new List<string>();
        while (position < query.Length)
        {
            int labelSize = query[position++];
            if (labelSize == 0)
                break;
            if (labelSize > 63 || position + labelSize >= query.Length)
                return null;
            labels.Add(Encoding.ASCII.GetString(query.Slice(position, labelSize)));
            position += labelSize;
        }

        if (position > headerSize + 255 || position + 4 > query.Length)
            return null;

        length = position + 4;
        return string.Join('.', labels).ToLowerInvariant();
    }

    public static byte[]? BlockReply(ReadOnlySpan<byte> query, byte failureCode = 3)
    {
        string? domain = ReadQuestion(query, out int length);
        if (domain is null)
            return null;

        var reply = query[..length].ToArray();
        reply[2] = (byte)(0x80 | (query[2] & 1));
        reply[3] = (byte)(0x80 | failureCode);
        reply.AsSpan(6, 6).Clear();
        if (domain == HealthName && BinaryPrimitives.ReadUInt16BigEndian(query[(length - 4)..]) == 1)
        {
            // A synthetic address lets Windows verify its active resolver without visiting a website.
            reply[3] = 0x80;
            reply[7] = 1;
            reply = [.. reply, 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, 192, 0, 2, 53];
        }
        return reply;
    }

    internal static async Task<bool> CheckResponderAsync()
    {
        var query = new byte[12 + HealthWireName.Length + 4];
        Random.Shared.NextBytes(query.AsSpan(0, 2));
        query[2] = 1;
        query[5] = 1;
        HealthWireName.CopyTo(query, 12);
        query[^3] = 1;
        query[^1] = 1;
        byte[] expected = BlockReply(query)!;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using var udp = new UdpClient();
            udp.Connect(Endpoint);
            await udp.SendAsync(query, timeout.Token).ConfigureAwait(false);
            var result = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            if (!result.Buffer.AsSpan().SequenceEqual(expected))
                return false;

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, Endpoint.Port, timeout.Token).ConfigureAwait(false);
            using var stream = tcp.GetStream();
            var size = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)query.Length);
            await stream.WriteAsync(size, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(query, timeout.Token).ConfigureAwait(false);
            await stream.ReadExactlyAsync(size, timeout.Token).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt16BigEndian(size) != expected.Length)
                return false;
            var reply = new byte[expected.Length];
            await stream.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            return reply.AsSpan().SequenceEqual(expected);
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    private static byte[] EncodeName(string domain)
    {
        var bytes = new List<byte>(domain.Length + 2);
        foreach (string label in domain.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(Encoding.ASCII.GetBytes(label));
        }
        bytes.Add(0);
        return bytes.ToArray();
    }
}
