using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CloudCoreSipClient.Engine;

internal sealed class BaresipControl(NetworkStream stream, string auth) : IDisposable
{
    private const int MaxFrameSize = 256 * 1024;
    private readonly CancellationTokenSource stopped = new();
    private readonly object responseLock = new();
    private string? pendingToken;
    private TaskCompletionSource<bool>? pendingResponse;

    public CancellationToken Stopped => stopped.Token;

    public async Task<bool> SendAsync(
        string command,
        string? parameters = null,
        string? authUsername = null,
        string? password = null,
        TimeSpan? commandTimeout = null)
    {
        string token = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (responseLock)
        {
            if (pendingResponse is not null)
                throw new InvalidOperationException("A SIP command is already running.");

            pendingToken = token;
            pendingResponse = completion;
        }

        byte[]? payload = null;
        try
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                command,
                @params = parameters,
                token,
                auth,
                auth_user = authUsername,
                auth_pass = password
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            timeout.CancelAfter(commandTimeout ?? TimeSpan.FromSeconds(5));
            byte[] prefix = Encoding.ASCII.GetBytes(payload.Length.ToString(CultureInfo.InvariantCulture) + ":");
            await stream.WriteAsync(prefix, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(payload, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(","u8.ToArray(), timeout.Token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Dispose();
            throw new IOException("The SIP engine stopped responding. Reconnect the SIP account.");
        }
        catch (IOException)
        {
            Dispose();
            throw new IOException("The SIP engine disconnected. Reconnect the SIP account.");
        }
        finally
        {
            if (payload is not null)
                CryptographicOperations.ZeroMemory(payload);
            lock (responseLock)
            {
                pendingToken = null;
                pendingResponse = null;
            }
        }
    }

    public async Task ReadAsync(Action<JsonElement> onEvent, Action onClosed)
    {
        byte[] singleByte = new byte[1];
        try
        {
            while (!stopped.IsCancellationRequested)
            {
                int length = 0;
                int digits = 0;
                while (true)
                {
                    await stream.ReadExactlyAsync(singleByte, stopped.Token).ConfigureAwait(false);
                    byte character = singleByte[0];
                    if (character == (byte)':' && digits > 0)
                        break;
                    if (character is < (byte)'0' or > (byte)'9' || ++digits > 6)
                        throw new InvalidDataException("Invalid SIP control frame size.");
                    length = length * 10 + character - (byte)'0';
                }

                if (length is < 1 or > MaxFrameSize)
                    throw new InvalidDataException("Invalid SIP control frame size.");
                byte[] buffer = new byte[length];
                await stream.ReadExactlyAsync(buffer, stopped.Token).ConfigureAwait(false);
                await stream.ReadExactlyAsync(singleByte, stopped.Token).ConfigureAwait(false);
                if (singleByte[0] != (byte)',')
                    throw new InvalidDataException("Invalid SIP control frame ending.");

                using JsonDocument document = JsonDocument.Parse(buffer);
                JsonElement message = document.RootElement;
                if (Flag(message, "response"))
                {
                    lock (responseLock)
                    {
                        if (pendingToken is not null && pendingToken == Text(message, "token"))
                            pendingResponse?.TrySetResult(Flag(message, "ok"));
                    }
                }
                else if (Flag(message, "event"))
                {
                    onEvent(message);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException or JsonException)
        {
            // The runner decides whether a closed stream means an intentional stop or a lost engine.
        }
        finally
        {
            stopped.Cancel();
            onClosed();
        }
    }

    public void Dispose()
    {
        stopped.Cancel();
        stream.Dispose();
    }

    public static string? Text(JsonElement message, string key) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(key, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement message, string key) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(key, out JsonElement value) &&
        value.ValueKind is JsonValueKind.True;
}
