using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace CloudCoreSftp;

public sealed class SftpSession : RemoteSession
{
    private readonly SftpClient client;
    private readonly PrivateKeyFile? key;

    private SftpSession(SftpClient client, PrivateKeyFile? key)
    {
        this.client = client;
        this.key = key;
    }

    public override bool IsConnected => client.IsConnected;
    public override string WorkingDirectory => client.WorkingDirectory;

    public static bool IsFingerprint(string fingerprint) =>
        Regex.IsMatch(fingerprint, @"\ASHA256:[a-zA-Z0-9+/]{43}\z", RegexOptions.CultureInvariant);

    private static string FingerprintOf(byte[] hostKey) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(hostKey)).TrimEnd('=');

    public static string ProbeHostFingerprint(string host, int port)
    {
        const string probeUser = "host-key-check";
        var connection = new ConnectionInfo(host, port, probeUser, new NoneAuthenticationMethod(probeUser))
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        using var probe = new SshClient(connection);
        string? fingerprint = null;
        probe.HostKeyReceived += (_, e) =>
        {
            fingerprint = FingerprintOf(e.HostKey);
            // End key exchange before SSH user authentication starts.
            e.CanTrust = false;
        };
        try { probe.Connect(); }
        catch (Renci.SshNet.Common.SshException) when (fingerprint is not null) { return fingerprint; }
        throw new IOException("The server did not return a host key.");
    }

    public static SftpSession Connect(string host, int port, string user, string secret, string keyPath,
        Func<string, bool> verifyHostKey)
    {
        PrivateKeyFile? key = null;
        SftpClient? client = null;
        try
        {
            key = LoadPrivateKey(keyPath, secret);
            var connection = CreateConnection(host, port, user, secret, key);
            client = new SftpClient(connection)
            {
                OperationTimeout = TimeSpan.FromSeconds(30),
                KeepAliveInterval = TimeSpan.FromSeconds(20)
            };
            ConnectVerified(client, verifyHostKey);
            return new SftpSession(client, key);
        }
        catch
        {
            client?.Dispose();
            key?.Dispose();
            throw;
        }
    }

    internal static PrivateKeyFile? LoadPrivateKey(string path, string secret)
    {
        if (path.Length == 0)
            return null;
        return secret.Length == 0 ? new PrivateKeyFile(path) : new PrivateKeyFile(path, secret);
    }

    internal static ConnectionInfo CreateConnection(string host, int port, string user, string secret, PrivateKeyFile? key)
    {
        AuthenticationMethod authentication = key is null
            ? new PasswordAuthenticationMethod(user, secret)
            : new PrivateKeyAuthenticationMethod(user, key);
        return new ConnectionInfo(host, port, user, authentication) { Timeout = TimeSpan.FromSeconds(20) };
    }

    internal static void ConnectVerified(BaseClient client, Func<string, bool> verifyHostKey)
    {
        string? accepted = null;
        string? rejected = null;
        client.HostKeyReceived += (_, e) =>
        {
            string fingerprint = FingerprintOf(e.HostKey);
            e.CanTrust = accepted is null ? verifyHostKey(fingerprint) : accepted == fingerprint;
            if (e.CanTrust)
                accepted = fingerprint;
            else
                rejected = fingerprint;
        };
        try { client.Connect(); }
        catch (Exception ex) when (rejected is not null)
        {
            throw new IOException($"Server identity was declined. Server fingerprint: {rejected}", ex);
        }
    }

    public override FileEntry[] List(string path) => client.ListDirectory(path)
        .Where(file => file.Name is not ("." or ".."))
        .Select(file => new FileEntry(file.Name, file.FullName, file.IsDirectory,
            file.IsRegularFile, file.IsRegularFile ? file.Length : null, file.LastWriteTime))
        .OrderByDescending(file => file.IsDirectory)
        .ThenBy(file => file.Name, StringComparer.Ordinal)
        .ToArray();

    public override void ChangeDirectory(string path) => client.ChangeDirectory(path);

    public override void CreateDirectory(string directory, string name) =>
        client.CreateDirectory(CombineRemote(directory, ValidateRemoteName(name)));

    public override void Rename(FileEntry entry, string directory, string name) =>
        client.RenameFile(entry.Path, CombineRemote(directory, ValidateRemoteName(name)));

    public override void Delete(FileEntry entry)
    {
        if (entry.IsDirectory)
            client.DeleteDirectory(entry.Path);
        else
            client.DeleteFile(entry.Path);
    }

    public override void Upload(string localPath, string remoteDirectory, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        string destination = CombineRemote(remoteDirectory, Path.GetFileName(localPath));
        if (client.Exists(destination))
            throw new IOException("A file with that name already exists in the server folder.");

        using var source = File.OpenRead(localPath);
        string temporary = CombineRemote(remoteDirectory, ".cloudcore-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            using (var output = client.Open(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                Copy(source, output, Path.GetFileName(localPath), source.Length, token, progress);
            }

            // SFTP v3 standard rename fails if the destination already exists.
            client.RenameFile(temporary, destination);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { client.DeleteFile(temporary); }
                catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or IOException or ObjectDisposedException) { }
            }
        }
    }

    protected override void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress)
    {
        using var source = client.OpenRead(remote.Path);
        Copy(source, output, remote.Name, remote.Length ?? source.Length, token, progress);
    }

    public override void Dispose()
    {
        client.Dispose();
        key?.Dispose();
    }
}
