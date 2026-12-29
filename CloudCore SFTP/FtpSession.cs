using System.IO;
using FluentFTP;

namespace CloudCoreSftp;

public sealed class FtpSession : RemoteSession
{
    private readonly AsyncFtpClient client;
    private string directory;

    private FtpSession(AsyncFtpClient client)
    {
        this.client = client;
        directory = client.GetWorkingDirectory().GetAwaiter().GetResult();
    }

    public override bool IsConnected => client.IsConnected;
    public override string WorkingDirectory => directory;

    public static FtpSession Connect(string host, int port, string user, string secret, bool tls)
    {
        var configuration = new FtpConfig
        {
            EncryptionMode = tls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
            DataConnectionEncryption = tls,
            ConnectTimeout = 20_000,
            ReadTimeout = 30_000,
            DataConnectionConnectTimeout = 20_000,
            DataConnectionReadTimeout = 30_000
        };
        return Connect(new AsyncFtpClient(host, user, secret, port, configuration));
    }

    public static FtpSession Connect(AsyncFtpClient client)
    {
        try
        {
            client.Connect().GetAwaiter().GetResult();
            return new FtpSession(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public override FileEntry[] List(string path)
    {
        string absolute = ResolvePath(directory, path);
        return client.GetListing(FtpPath(absolute)).GetAwaiter().GetResult()
            .Where(item => item.Name is not ("." or "..") && !item.Name.Contains('/') && !item.Name.Any(char.IsControl))
            .Select(item => new FileEntry(item.Name, CombineRemote(absolute, item.Name), item.Type == FtpObjectType.Directory,
                item.Type == FtpObjectType.File, item.Type == FtpObjectType.File && item.Size >= 0 ? item.Size : null,
                item.Modified == DateTime.MinValue ? null : item.Modified))
            .OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, StringComparer.Ordinal).ToArray();
    }

    public override void ChangeDirectory(string path)
    {
        client.SetWorkingDirectory(FtpPath(ResolvePath(directory, path))).GetAwaiter().GetResult();
        directory = client.GetWorkingDirectory().GetAwaiter().GetResult();
    }

    public override void CreateDirectory(string parent, string name) =>
        RequireSuccess(client.Execute("MKD " + FtpPath(CombineRemote(parent, ValidateRemoteName(name)))).GetAwaiter().GetResult());

    public override void Rename(FileEntry entry, string parent, string name)
    {
        string from = FtpPath(entry.Path);
        string to = FtpPath(CombineRemote(parent, ValidateRemoteName(name)));
        if (Exists(to))
            throw new IOException("A file or folder with that name already exists.");
        bool moved = entry.IsDirectory
            ? client.MoveDirectory(from, to, FtpRemoteExists.Skip).GetAwaiter().GetResult()
            : client.MoveFile(from, to, FtpRemoteExists.Skip).GetAwaiter().GetResult();
        if (!moved)
            throw new IOException("The FTP server did not rename the item.");
    }

    public override void Delete(FileEntry entry)
    {
        if (entry.IsDirectory)
            RequireSuccess(client.Execute("RMD " + FtpPath(entry.Path)).GetAwaiter().GetResult());
        else
            client.DeleteFile(FtpPath(entry.Path)).GetAwaiter().GetResult();
    }

    public override void Upload(string localPath, string parent, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        string name = Path.GetFileName(localPath);
        string destination = FtpPath(CombineRemote(parent, name));
        if (Exists(destination))
            throw new IOException("A file or folder with that name already exists.");

        string temporary = FtpPath(CombineRemote(parent, ".cloudcore-" + Guid.NewGuid().ToString("N") + ".part"));
        using var input = File.OpenRead(localPath);
        long length = input.Length;
        var report = new Progress<FtpProgress>(value => progress?.Invoke(name, value.TransferredBytes, length));
        try
        {
            var result = client.UploadStream(input, temporary, FtpRemoteExists.Skip, false, report, token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (result != FtpStatus.Success ||
                !client.MoveFile(temporary, destination, FtpRemoteExists.Skip, token).GetAwaiter().GetResult())
                throw new IOException("The FTP server did not finish the upload.");
        }
        finally
        {
            try
            {
                if (client.IsConnected && client.FileExists(temporary).GetAwaiter().GetResult())
                    client.DeleteFile(temporary).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is FluentFTP.Exceptions.FtpException or IOException or TimeoutException) { }
        }
    }

    protected override void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress)
    {
        var report = new Progress<FtpProgress>(value => progress?.Invoke(remote.Name, value.TransferredBytes, remote.Length ?? 0));
        if (!client.DownloadStream(output, FtpPath(remote.Path), progress: report, token: token).GetAwaiter().GetResult())
            throw new IOException("The FTP server did not finish the download.");
    }

    private bool Exists(string path) => client.FileExists(path).GetAwaiter().GetResult() ||
        client.DirectoryExists(path).GetAwaiter().GetResult();

    private static void RequireSuccess(FtpReply reply)
    {
        if (!reply.Success)
            throw new IOException($"The FTP server rejected the operation ({reply.Code}): {reply.Message}");
    }

    private static string FtpPath(string path)
    {
        if (path.Any(char.IsControl))
            throw new IOException("FTP paths cannot contain control characters.");
        return path;
    }

    public override void Dispose() => client.Dispose();
}
