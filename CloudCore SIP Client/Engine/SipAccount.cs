using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace CloudCoreSipClient.Engine;

public enum SipTransport { Udp, Tcp, Tls }
public enum SipRegistrationState { Offline, Registering, Registered, Failed }
public enum SipCallState { Idle, Calling, Incoming, Connected }

public sealed record SipAccount(
    string Server,
    string Username,
    string Password,
    string? AuthUsername = null,
    SipTransport Transport = SipTransport.Udp)
{
    public override string ToString() => $"SIP account ({Transport})";

    internal (string Address, string ServerAddress, string Username) GetRegistration()
    {
        string server = NormalizeServer(Server.Trim());
        string username = NormalizeUser(Username.Trim());
        if (username.Length == 0)
            throw new ArgumentException("Enter a SIP username using letters, digits, or standard SIP username symbols.");

        VerifyCredential(Password, "SIP password");
        VerifyCredential(AuthUsername?.Trim(), "authentication username");
        string transport = TransportName(Transport);
        // Baresip's request allocator accepts sip: with a TLS transport parameter.
        return ($"<sip:{username}@{server};transport={transport}>;regint=3600;answermode=manual;video_codecs=;mwi=no;call_transfer=no;dtmfmode=auto", server, username);
    }

    internal static string TransportName(SipTransport transport) => transport switch
    {
        SipTransport.Udp => "udp",
        SipTransport.Tcp => "tcp",
        SipTransport.Tls => "tls",
        _ => throw new ArgumentException("Choose UDP, TCP, or TLS.")
    };

    internal static string DialAddress(string destination, string server, SipTransport transport)
    {
        string address = destination.Trim();
        if (address.StartsWith("sips:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("This SIP engine does not support sips: destinations. Ask your provider for a dialable number or sip: address.");
        if (address.StartsWith("sip:", StringComparison.OrdinalIgnoreCase))
            address = address[4..];

        int at = address.IndexOf('@');
        string username = NormalizeUser(at < 0 ? address : address[..at], allowFeatureCode: true);
        if (username.Length == 0)
            throw new ArgumentException("Enter a phone number, extension, or SIP address such as 1234@example.com.");
        if (at >= 0)
            server = NormalizeServer(address[(at + 1)..]);

        return $"sip:{username}@{server};transport={TransportName(transport)}";
    }

    internal static string TransferAddress(string extension, string server, SipTransport transport)
    {
        string username = NormalizeUser(extension.Trim(), allowFeatureCode: true);
        if (username.Length == 0)
            throw new ArgumentException("Enter an extension on your SIP server.");

        return $"sip:{username}@{server};transport={TransportName(transport)}";
    }

    private static void VerifyCredential(string? value, string field)
    {
        if (value is not null && (value.Any(char.IsControl) || Encoding.UTF8.GetByteCount(value) > 512))
            throw new ArgumentException($"The {field} must be 512 UTF-8 bytes or fewer and contain no control characters.");
    }

    private static string NormalizeUser(string value, bool allowFeatureCode = false)
    {
        if (value.Length is < 1 or > 128 ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && !"-_.!~*'()+$".Contains(c) && !(allowFeatureCode && c == '#')))
        {
            return "";
        }

        return value.Replace("#", "%23", StringComparison.Ordinal);
    }

    private static string NormalizeServer(string value)
    {
        if (value.Length is < 1 or > 253 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw InvalidServer();

        string host = value;
        string? port = null;
        if (value[0] == '[')
        {
            int close = value.IndexOf(']');
            if (close < 0 || (close + 1 < value.Length && value[close + 1] != ':'))
                throw InvalidServer();
            host = value[1..close];
            port = close + 1 < value.Length ? value[(close + 2)..] : null;
            if (host.Contains('%') || !IPAddress.TryParse(host, out IPAddress? ip) ||
                ip.AddressFamily != AddressFamily.InterNetworkV6)
            {
                throw InvalidServer();
            }
            host = $"[{ip}]";
        }
        else
        {
            int colon = value.IndexOf(':');
            if (colon >= 0)
            {
                host = value[..colon];
                port = value[(colon + 1)..];
            }

            try
            {
                host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);
            }
            catch (ArgumentException)
            {
                throw InvalidServer();
            }

            if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
                throw InvalidServer();
        }

        if (port is null)
            return host;
        if (!ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out ushort number) || number == 0)
            throw InvalidServer();
        return $"{host}:{number.ToString(CultureInfo.InvariantCulture)}";
    }

    private static ArgumentException InvalidServer() =>
        new("Enter the SIP server as a hostname or IP address, optionally followed by a port such as pbx.example.com:5060.");
}

public sealed record SipStatus(
    SipRegistrationState Registration,
    SipCallState Call,
    string? Peer = null,
    string? Message = null)
{
    public string? RegisteredExtension { get; init; }
    public bool TransferPending { get; init; }
}
