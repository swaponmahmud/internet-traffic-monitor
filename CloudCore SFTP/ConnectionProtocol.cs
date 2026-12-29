namespace CloudCoreSftp;

internal enum ConnectionProtocol { Sftp, Scp, Ftp, Ftps, WebDav, AmazonS3 }

internal sealed record ProtocolChoice(ConnectionProtocol Protocol, string Label, int Port)
{
    public override string ToString() => Label;
}

internal static class ProtocolCatalog
{
    public static IReadOnlyList<ProtocolChoice> Choices { get; } =
    [
        new(ConnectionProtocol.Sftp, "SFTP", 22),
        new(ConnectionProtocol.Scp, "SCP", 22),
        new(ConnectionProtocol.Ftp, "FTP", 21),
        new(ConnectionProtocol.Ftps, "FTPS (explicit TLS)", 21),
        new(ConnectionProtocol.WebDav, "WebDAV", 443),
        new(ConnectionProtocol.AmazonS3, "Amazon S3", 443)
    ];

    public static string Label(ConnectionProtocol protocol) => Choices.First(choice => choice.Protocol == protocol).Label;
    public static bool UsesSsh(ConnectionProtocol protocol) => protocol is ConnectionProtocol.Sftp or ConnectionProtocol.Scp;

    public static RemoteSession Connect(SavedSite site, string secret, string token) => site.Protocol switch
    {
        ConnectionProtocol.Sftp => SftpSession.Connect(site.Host, site.Port, site.User, secret, site.KeyPath,
            actual => actual == site.Fingerprint),
        ConnectionProtocol.Scp => ScpSession.Connect(site.Host, site.Port, site.User, secret, site.KeyPath, site.Fingerprint),
        ConnectionProtocol.Ftp or ConnectionProtocol.Ftps =>
            FtpSession.Connect(site.Host, site.Port, site.User, secret, site.Protocol == ConnectionProtocol.Ftps),
        ConnectionProtocol.WebDav => WebDavSession.Connect(new Uri(site.Host), site.User, secret),
        ConnectionProtocol.AmazonS3 => S3Session.Connect(site.Host, site.Region, site.User, secret, token),
        _ => throw new ArgumentOutOfRangeException(nameof(site))
    };
}
