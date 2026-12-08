using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace InternetTrafficMonitor.Core;

public static class MonitorProduct
{
    public static string Name { get; } = typeof(MonitorProduct).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Publisher { get; } = typeof(MonitorProduct).Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    public static string PublisherLabel => $"Publisher: {Publisher}";
    public static string OpenLabel => $"Open {Name}";
    public static string MeterLabel => $"Live network speeds. {OpenLabel}.";
    public const string CaptureServiceName = "InternetTrafficMonitorCapture";
}

public sealed record CaptureServiceReport(TrafficSnapshot? Snapshot, string Status);

public static class CaptureServiceProtocol
{
    public const string PipeName = "CloudCoreSoft.InternetTrafficMonitor.Capture.v1";
    private const int MaxPayloadBytes = 10 * 1024 * 1024;
    private const byte ReadSnapshot = 1;
    private const byte ReadActivity = 2;
    private const byte ReadAppUsage = 3;
    private const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;
    private static readonly PipeAccessRights ClientRights =
        PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes |
        PipeAccessRights.Synchronize;

    public static NamedPipeServerStream CreateServer(string pipeName = PipeName)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            ClientRights, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 65536, security);
    }

    public static byte[] Encode(CaptureServiceReport report)
    {
        var snapshot = report.Snapshot;
        var peers = snapshot?.Peers.Select(peer => new WirePeer(peer.Address.ToString(),
            peer.IsPublic, peer.Rate, peer.SinceStart)).ToArray();
        return EncodeFrame(new WireReport(report.Status, snapshot?.PublicRate, snapshot?.PeerLimitReached ?? false, peers,
            snapshot?.Applications?.ToArray()));
    }

    private static byte[] EncodeFrame<T>(T value)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length > MaxPayloadBytes)
            throw new InvalidDataException("The capture report exceeds the maximum size.");

        var message = new byte[sizeof(int) + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, payload.Length);
        payload.CopyTo(message, sizeof(int));
        return message;
    }

    public static async Task SendSnapshotAsync(Stream connection, byte[] message, CancellationToken cancellationToken,
        Func<WebsiteActivityReport>? readActivity = null, Func<DateOnly, DateOnly, ApplicationUsageReport>? readAppUsage = null)
    {
        // Each request is a single byte selecting a read-only report.
        var request = new byte[1];
        await connection.ReadExactlyAsync(request, cancellationToken).ConfigureAwait(false);
        if (request[0] == ReadActivity && readActivity is not null)
            message = EncodeFrame(readActivity());
        else if (request[0] == ReadAppUsage && readAppUsage is not null)
        {
            var dates = new byte[8];
            await connection.ReadExactlyAsync(dates, cancellationToken).ConfigureAwait(false);
            int first = BinaryPrimitives.ReadInt32LittleEndian(dates);
            int last = BinaryPrimitives.ReadInt32LittleEndian(dates.AsSpan(4));
            if (first < 0 || last < first || last > DateOnly.MaxValue.DayNumber)
                return;
            message = EncodeFrame(readAppUsage(DateOnly.FromDayNumber(first), DateOnly.FromDayNumber(last)));
        }
        else if (request[0] != ReadSnapshot)
            return;

        await connection.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        // Keep the server end open until the client has read the frame.
        await connection.ReadExactlyAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<CaptureServiceReport> ReadSnapshotAsync(string pipeName, uint expectedProcessId,
        CancellationToken cancellationToken)
    {
        var report = await ReadFrameAsync<WireReport>(pipeName, expectedProcessId, ReadSnapshot,
            TokenImpersonationLevel.Anonymous, cancellationToken).ConfigureAwait(false);
        TrafficSnapshot? snapshot = null;
        if (report.PublicRate is { } rates && report.Peers is { } peers)
        {
            var rows = new List<PeerTraffic>(peers.Length);
            foreach (var peer in peers)
            {
                if (IPAddress.TryParse(peer.Address, out var address))
                    rows.Add(new(address, peer.IsPublic, peer.Rate, peer.SinceStart));
            }

            snapshot = new(rates, rows, report.PeerLimitReached, report.Applications);
        }

        return new(snapshot, report.Status);
    }

    public static Task<WebsiteActivityReport> ReadWebsiteActivityAsync(string pipeName, uint expectedProcessId,
        CancellationToken cancellationToken) => ReadFrameAsync<WebsiteActivityReport>(pipeName, expectedProcessId,
            ReadActivity, TokenImpersonationLevel.Identification, cancellationToken);

    public static Task<ApplicationUsageReport> ReadApplicationUsageAsync(string pipeName, uint expectedProcessId,
        DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        var request = new byte[9];
        request[0] = ReadAppUsage;
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(1), first.DayNumber);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(5), last.DayNumber);
        return ReadFrameAsync<ApplicationUsageReport>(pipeName, expectedProcessId, request,
            TokenImpersonationLevel.Anonymous, cancellationToken);
    }

    public static string? IdentifyClient(NamedPipeServerStream pipe)
    {
        string? sid = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                if (!OpenThreadToken(GetCurrentThread(), TokenQuery, true, out var token))
                    return;
                using (token)
                {
                    // OpenAsSelf lets the service read the SID even from an identification-only token.
                    const int bufferLength = 256;
                    nint buffer = Marshal.AllocHGlobal(bufferLength);
                    try
                    {
                        if (GetTokenInformation(token, TokenUser, buffer, bufferLength, out _))
                            sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                             or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            // An anonymous or disconnected client has no verified identity.
        }
        return sid;
    }

    private static async Task<T> ReadFrameAsync<T>(string pipeName, uint expectedProcessId, byte request,
        TokenImpersonationLevel identity, CancellationToken cancellationToken) =>
        await ReadFrameAsync<T>(pipeName, expectedProcessId, new[] { request }, identity, cancellationToken).ConfigureAwait(false);

    private static async Task<T> ReadFrameAsync<T>(string pipeName, uint expectedProcessId, byte[] request,
        TokenImpersonationLevel identity, CancellationToken cancellationToken)
    {
        using var client = new NamedPipeClientStream(".", pipeName, ClientRights, PipeOptions.Asynchronous,
            identity, HandleInheritability.None);
        await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out uint actualProcessId) ||
            actualProcessId != expectedProcessId)
            throw new IOException("The pipe does not belong to the registered capture service.");

        await client.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        var prefix = new byte[sizeof(int)];
        await client.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length is < 1 or > MaxPayloadBytes)
            throw new InvalidDataException("The capture service returned an invalid frame size.");

        var payload = new byte[length];
        await client.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        await client.WriteAsync(new byte[] { 0 }, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload)
            ?? throw new InvalidDataException("The capture service returned an empty report.");
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentThread();

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenThreadToken(nint thread, uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool openAsSelf,
        out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, nint buffer,
        int bufferLength, out int returnLength);

    private sealed record WireReport(string Status, TrafficRates? PublicRate, bool PeerLimitReached, WirePeer[]? Peers,
        ApplicationTraffic[]? Applications);
    private sealed record WirePeer(string Address, bool IsPublic, TrafficRates Rate, TrafficBytes SinceStart);
}
