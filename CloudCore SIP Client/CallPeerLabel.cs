using System.Net;

namespace CloudCoreSipClient;

internal static class CallPeerLabel
{
    internal static string? GetUser(string? peer)
    {
        if (string.IsNullOrWhiteSpace(peer))
            return null;

        string address = peer.Trim();
        int openingBracket = address.IndexOf('<');
        if (openingBracket >= 0)
        {
            int closingBracket = address.IndexOf('>', openingBracket + 1);
            if (closingBracket < 0)
                return null;
            address = address[(openingBracket + 1)..closingBracket].Trim();
        }

        int sipSchemeLength = address.StartsWith("sips:", StringComparison.OrdinalIgnoreCase) ? 5
            : address.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
        if (sipSchemeLength > 0)
            address = address[sipSchemeLength..];
        else if (address.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            address = address[4..];

        int userEnd = address.IndexOf('@');
        if (userEnd >= 0)
            address = address[..userEnd];

        int parameter = address.IndexOfAny([';', '?']);
        if (parameter >= 0)
            address = address[..parameter];

        int colon = address.IndexOf(':');
        if (userEnd < 0 && (colon >= 0 || sipSchemeLength > 0 && address.Contains('.')))
            return null;
        if (address.StartsWith('[') || colon != address.LastIndexOf(':'))
            return null;
        if (colon >= 0)
            address = address[..colon];

        string user = Uri.UnescapeDataString(address);
        if (user.Length == 0 || (user.Contains('.') && IPAddress.TryParse(user, out _)) ||
            user.Any(c => !char.IsLetterOrDigit(c) && !"-_.!~*'()+$#".Contains(c)))
            return null;

        return user;
    }
}
