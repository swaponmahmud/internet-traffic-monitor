using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace CloudCoreSipClient.Engine;

public sealed class BaresipEngine : IAsyncDisposable
{
    private const string RegistrationStartFailure = "The SIP engine could not start registration. Check the SIP server and selected transport.";
    private const string TransferFailed = "Transfer failed. The original call is still connected.";

    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly object stateLock = new();
    private SipStatus status = new(SipRegistrationState.Offline, SipCallState.Idle);
    private BaresipProcess? session;
    private string? callId;
    private string server = "";
    private SipTransport transport;
    private bool disposed;

    public event EventHandler<SipStatus>? StatusChanged;

    public SipStatus Status
    {
        get
        {
            lock (stateLock)
                return status;
        }
    }

    public async Task RegisterAsync(SipAccount account)
    {
        var registration = account.GetRegistration();
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await StopSessionAsync().ConfigureAwait(false);
            lock (stateLock)
            {
                server = registration.ServerAddress;
                transport = account.Transport;
                SetStatus(new(SipRegistrationState.Registering, SipCallState.Idle));
            }

            try
            {
                BaresipProcess process = await BaresipProcess.StartAsync(account.Transport).ConfigureAwait(false);
                lock (stateLock)
                    session = process;

                _ = process.Control.ReadAsync(message => HandleEvent(process, registration.Username, message),
                    () => HandleClosed(process));
                if (!await process.Control.SendAsync(
                        "cloudcore-register", registration.Address,
                        account.AuthUsername?.Trim(), account.Password).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(RegistrationStartFailure);
                }

                _ = WatchRegistrationAsync(process);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                SocketException or Win32Exception or OperationCanceledException or CryptographicException or InvalidOperationException)
            {
                SipStatus failedStatus = Status;
                await StopSessionAsync().ConfigureAwait(false);
                string message = exception switch
                {
                    FileNotFoundException => "The Baresip engine or its audio files are missing. Reinstall CloudCore SIP Client.",
                    InvalidOperationException when failedStatus.Registration == SipRegistrationState.Failed => failedStatus.Message ?? RegistrationStartFailure,
                    InvalidOperationException => RegistrationStartFailure,
                    CryptographicException => "Windows could not load the trust certificates required for SIP over TLS.",
                    _ => "The SIP engine could not start. Reopen CloudCore SIP Client and try again."
                };
                lock (stateLock)
                    SetStatus(new(SipRegistrationState.Failed, SipCallState.Idle, Message: message));
                throw new InvalidOperationException(message);
            }
        }
        finally
        {
            operations.Release();
        }
    }

    public async Task StopAsync()
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
                return;
            await StopSessionAsync().ConfigureAwait(false);
            lock (stateLock)
                SetStatus(new(SipRegistrationState.Offline, SipCallState.Idle));
        }
        finally
        {
            operations.Release();
        }
    }

    public async Task DialAsync(string destination)
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            BaresipProcess process;
            string address;
            lock (stateLock)
            {
                if (session is null || status.Registration != SipRegistrationState.Registered || status.Call != SipCallState.Idle)
                    throw new InvalidOperationException("Connect the SIP account and end any active call before dialing.");

                address = SipAccount.DialAddress(destination, server, transport);
                process = session;
                SetStatus(status with { Call = SipCallState.Calling, Peer = destination.Trim(), Message = null });
            }
            try
            {
                if (!await process.Control.SendAsync("dial", address).ConfigureAwait(false))
                    throw new InvalidOperationException("The call could not start. Check the destination and try again.");
            }
            catch
            {
                lock (stateLock)
                {
                    if (ReferenceEquals(process, session) && status.Call == SipCallState.Calling && callId is null)
                        SetStatus(status with { Call = SipCallState.Idle, Peer = null });
                }
                throw;
            }
        }
        finally
        {
            operations.Release();
        }
    }

    public Task AnswerAsync() => SendCallCommandAsync(answer: true, incomingOnly: true);
    public Task DeclineAsync() => SendCallCommandAsync(answer: false, incomingOnly: true);
    public Task HangUpAsync() => SendCallCommandAsync(answer: false, incomingOnly: false);

    internal string? TransferableCallId
    {
        get
        {
            lock (stateLock)
                return status.Call == SipCallState.Connected && !status.TransferPending ? CallIdParameter(callId) : null;
        }
    }

    internal async Task TransferAsync(string extension, string originalCallId)
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            BaresipProcess process;
            string address;
            lock (stateLock)
            {
                if (session is null || status.Call != SipCallState.Connected || CallIdParameter(callId) != originalCallId)
                    throw new InvalidOperationException("That call is no longer active.");
                if (status.TransferPending)
                    throw new InvalidOperationException("A transfer is already in progress.");

                address = SipAccount.TransferAddress(extension, server, transport);
                process = session;
                SetStatus(status with { TransferPending = true, Message = null });
            }

            try
            {
                if (!await process.Control.SendAsync("cloudcore-transfer", $"{originalCallId} {address}").ConfigureAwait(false))
                    throw new InvalidOperationException("The SIP engine could not send the transfer request.");
            }
            catch
            {
                lock (stateLock)
                {
                    if (ReferenceEquals(process, session) && callId == originalCallId && status.TransferPending)
                        SetStatus(status with { TransferPending = false });
                }
                throw;
            }
        }
        finally
        {
            operations.Release();
        }
    }

    public async Task SendDtmfAsync(char digit)
    {
        if (!char.IsAsciiDigit(digit) && digit is not ('*' or '#'))
            throw new ArgumentOutOfRangeException(nameof(digit));

        BaresipProcess process;
        string target;
        lock (stateLock)
        {
            if (session is null || status.Call != SipCallState.Connected || callId is null)
                return;
            process = session;
            target = callId;
        }

        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (stateLock)
            {
                // A digit queued while another command was running belongs only to its original call.
                if (!ReferenceEquals(process, session) || status.Call != SipCallState.Connected || callId != target)
                    return;
            }

            // One sndcode command per key makes Baresip both send and release every digit.
            if (!await process.Control.SendAsync("sndcode", digit.ToString()).ConfigureAwait(false))
                throw new InvalidOperationException("The SIP engine could not send the keypad tone.");
        }
        finally
        {
            operations.Release();
        }
    }

    private async Task SendCallCommandAsync(bool answer, bool incomingOnly)
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            BaresipProcess process;
            string? target;
            lock (stateLock)
            {
                if (session is null || status.Call == SipCallState.Idle || (incomingOnly && status.Call != SipCallState.Incoming))
                    return;
                process = session;
                target = CallIdParameter(callId);
            }

            if (!await process.Control.SendAsync(answer ? "accept" : "hangup", target).ConfigureAwait(false))
                throw new InvalidOperationException(answer ? "The call could not be answered." : "The call could not be ended.");
        }
        finally
        {
            operations.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
                return;
            disposed = true;
            await StopSessionAsync().ConfigureAwait(false);
            lock (stateLock)
                SetStatus(new(SipRegistrationState.Offline, SipCallState.Idle));
        }
        finally
        {
            operations.Release();
        }
    }

    private async Task StopSessionAsync()
    {
        BaresipProcess? process;
        lock (stateLock)
        {
            process = session;
            session = null;
            callId = null;
        }
        if (process is null)
            return;

        try
        {
            if (!process.Control.Stopped.IsCancellationRequested &&
                await process.Control.SendAsync("cloudcore-quit", commandTimeout: TimeSpan.FromSeconds(2)).ConfigureAwait(false))
                await process.WaitForShutdownAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            // Closing the process finishes the disconnect when its control connection has already closed.
        }
        finally
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void HandleEvent(BaresipProcess process, string registrationUsername, JsonElement message)
    {
        lock (stateLock)
        {
            if (!ReferenceEquals(process, session))
                return;

            string? id = BaresipControl.Text(message, "id");
            string? peer = PeerAddress(BaresipControl.Text(message, "peeruri"));
            string? type = BaresipControl.Text(message, "type");
            string? detail = BaresipControl.Text(message, "param");
            bool currentCall = callId is null || callId == id;
            switch (type)
            {
                case "REGISTERING" when status.Registration != SipRegistrationState.Registered:
                    SetStatus(status with { Registration = SipRegistrationState.Registering, Message = null });
                    break;
                case "REGISTER_OK":
                    SetStatus(status with { Registration = SipRegistrationState.Registered, Message = null,
                        RegisteredExtension = registrationUsername });
                    break;
                case "REGISTER_FAIL":
                    SetStatus(status with { Registration = SipRegistrationState.Failed, Message = RegistrationFailure(detail, transport),
                        RegisteredExtension = null });
                    break;
                case "CALL_INCOMING" when currentCall:
                    callId = id;
                    SetStatus(status with { Call = SipCallState.Incoming, Peer = peer, Message = null });
                    break;
                case "CALL_OUTGOING" or "CALL_RINGING" or "CALL_PROGRESS"
                    when currentCall && status.Call is (SipCallState.Idle or SipCallState.Calling) &&
                        BaresipControl.Text(message, "direction") == "outgoing":
                    callId = id;
                    SetStatus(status with { Call = SipCallState.Calling, Peer = peer ?? status.Peer, Message = null });
                    break;
                case "CALL_ESTABLISHED" when currentCall:
                    callId = id;
                    SetStatus(status with { Call = SipCallState.Connected, Peer = peer ?? status.Peer, Message = null });
                    break;
                case "TRANSFER_FAILED" when currentCall && status.Call == SipCallState.Connected && status.TransferPending:
                    SetStatus(status with { TransferPending = false,
                        Message = int.TryParse(StatusCode(detail), out _) ? TransferFailed
                            : "Transfer could not be confirmed. The original call is still connected." });
                    break;
                case "CALL_CLOSED" when currentCall && status.Call != SipCallState.Idle:
                    callId = null;
                    SetStatus(status with { Call = SipCallState.Idle, Peer = null, TransferPending = false,
                        Message = detail == "Call transfered" ? "Call transferred." : CallEnded(detail) });
                    break;
                case "AUDIO_ERROR" when currentCall && status.Call != SipCallState.Idle:
                    SetStatus(status with { Message = "Windows audio failed. Check the default microphone and speaker." });
                    break;
            }
        }
    }

    private async Task WatchRegistrationAsync(BaresipProcess process)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(35), process.Control.Stopped).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        lock (stateLock)
        {
            if (ReferenceEquals(process, session) && status.Registration == SipRegistrationState.Registering)
                SetStatus(status with { Registration = SipRegistrationState.Failed,
                    Message = "The SIP server did not respond in time. Check its address, transport, and network connection." });
        }
    }

    private void HandleClosed(BaresipProcess process)
    {
        lock (stateLock)
        {
            if (!ReferenceEquals(process, session))
                return;
            callId = null;
            SetStatus(new(SipRegistrationState.Failed, SipCallState.Idle,
                Message: "The SIP engine stopped. Reconnect your SIP account."));
        }
    }

    // The caller holds stateLock so observers always receive changes in state order.
    private void SetStatus(SipStatus value)
    {
        if (status == value)
            return;
        status = value;
        StatusChanged?.Invoke(this, value);
    }

    private static string? CallIdParameter(string? id) =>
        id is { Length: > 0 and <= 400 } && id.All(c => c is >= '!' and <= '~' && c != '=') ? id : null;

    private static string? PeerAddress(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        return new string(value.Where(c => !char.IsControl(c) &&
            System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(240).ToArray());
    }

    private static string RegistrationFailure(string? detail, SipTransport transport) => StatusCode(detail) switch
    {
        "401" or "403" or "407" => "The SIP server rejected authentication. Check the SIP username and password.",
        "404" => "The SIP server could not find this account. Check the username and server address.",
        "408" or "503" => "The SIP server did not respond. Check the server address, transport, and network connection.",
        _ when transport == SipTransport.Tls => "SIP registration over TLS failed. Check the provider's TLS hostname and port and whether Windows trusts the server certificate.",
        _ => "SIP registration failed. Check the account details, server transport, and network connection."
    };

    private static string CallEnded(string? detail) => StatusCode(detail) switch
    {
        "404" => "The SIP destination was not found.",
        "408" or "480" => "The other party could not be reached.",
        "486" or "600" => "The other party is busy.",
        "488" => "The other party did not accept the available audio codecs.",
        "603" => "The call was declined.",
        _ => "Call ended."
    };

    private static string? StatusCode(string? detail) => detail is { Length: >= 3 } ? detail[..3] : null;
}
