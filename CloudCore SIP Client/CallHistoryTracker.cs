using CloudCoreSipClient.Engine;

namespace CloudCoreSipClient;

internal sealed class CallHistoryTracker
{
    private PendingCall? pending;

    internal CallHistoryEntry? Observe(SipStatus status, DateTimeOffset now)
    {
        if (status.Call == SipCallState.Idle)
            return Finish();

        CallHistoryEntry? completed = null;
        if (status.Call is SipCallState.Calling or SipCallState.Incoming)
        {
            bool outgoing = status.Call == SipCallState.Calling;
            if (pending is { } previous && previous.Outgoing != outgoing)
                completed = Finish();

            pending ??= new PendingCall(outgoing, now);
        }

        if (pending is { } call)
        {
            call.Answered |= status.Call == SipCallState.Connected;
            if ((!call.Outgoing || call.Peer is null) && !string.IsNullOrWhiteSpace(status.Peer))
                call.Peer = status.Peer.Trim();
        }

        return completed;
    }

    internal CallHistoryEntry? Finish()
    {
        if (pending is not { } call)
            return null;

        pending = null;
        var kind = call.Outgoing ? CallHistoryKind.Outgoing
            : call.Answered ? CallHistoryKind.Incoming : CallHistoryKind.Missed;
        var (peer, destination) = DescribePeer(call.Peer, call.Outgoing);
        return new CallHistoryEntry(Guid.NewGuid(), peer, destination, kind, call.StartedAt);
    }

    private static (string Peer, string? Destination) DescribePeer(string? peer, bool outgoing)
    {
        if (peer is null)
            return (outgoing ? "Unknown destination" : "Unknown caller", null);

        int at = peer.IndexOf('@');
        int suffix = peer.IndexOfAny([';', '?'], at + 1);
        string address = suffix < 0 ? peer : peer[..suffix];
        int userStart = address.StartsWith("sips:", StringComparison.OrdinalIgnoreCase) ? 5
            : address.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
        if (at > userStart)
        {
            int password = address.IndexOf(':', userStart, at - userStart);
            if (password >= 0)
                return (address[..password] + address[at..], null);
        }

        if (!outgoing && (address.Equals("anonymous", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("sip:anonymous@", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("sips:anonymous@", StringComparison.OrdinalIgnoreCase)))
        {
            return ("Unknown caller", null);
        }

        // Dialing uses the account's transport. Only drop URI parameters that allow that safely.
        if (suffix >= 0 && !CanUseAccountTransport(peer[suffix..]))
            return (address, null);

        string destination = address.Replace("%23", "#", StringComparison.OrdinalIgnoreCase);
        try
        {
            SipAccount.DialAddress(destination, "example.invalid", SipTransport.Udp);
            return (address, destination);
        }
        catch (ArgumentException)
        {
            return (address, null);
        }
    }

    private static bool CanUseAccountTransport(string suffix) =>
        suffix.StartsWith(';') && suffix[1..].Split(';').All(parameter => parameter.ToLowerInvariant() is
            "transport=udp" or "transport=tcp" or "user=phone" or "ob");

    private sealed class PendingCall(bool outgoing, DateTimeOffset startedAt)
    {
        internal bool Outgoing { get; } = outgoing;
        internal DateTimeOffset StartedAt { get; } = startedAt;
        internal string? Peer { get; set; }
        internal bool Answered { get; set; }
    }
}
