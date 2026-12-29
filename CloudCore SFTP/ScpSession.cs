using System.Globalization;
using System.IO;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace CloudCoreSftp;

public sealed class ScpSession : RemoteSession
{
    private readonly SshClient control;
    private readonly ScpClient transfer;
    private readonly PrivateKeyFile? key;
    private string directory;

    private ScpSession(SshClient control, ScpClient transfer, PrivateKeyFile? key)
    {
        this.control = control;
        this.transfer = transfer;
        this.key = key;
        directory = ReadDirectory("printf '%s\\0' \"$PWD\"");
    }

    public override bool IsConnected => control.IsConnected && transfer.IsConnected;
    public override string WorkingDirectory => directory;

    public static ScpSession Connect(string host, int port, string user, string secret, string path, string fingerprint)
    {
        PrivateKeyFile? key = null;
        SshClient? shell = null;
        ScpClient? scp = null;
        try
        {
            key = SftpSession.LoadPrivateKey(path, secret);
            shell = new SshClient(SftpSession.CreateConnection(host, port, user, secret, key))
                { KeepAliveInterval = TimeSpan.FromSeconds(20) };
            scp = new ScpClient(SftpSession.CreateConnection(host, port, user, secret, key), RemotePathTransformation.ShellQuote)
                { OperationTimeout = TimeSpan.FromSeconds(30), KeepAliveInterval = TimeSpan.FromSeconds(20) };
            SftpSession.ConnectVerified(shell, actual => actual == fingerprint);
            SftpSession.ConnectVerified(scp, actual => actual == fingerprint);
            return new ScpSession(shell, scp, key);
        }
        catch
        {
            scp?.Dispose();
            shell?.Dispose();
            key?.Dispose();
            throw;
        }
    }

    public override FileEntry[] List(string path)
    {
        string absolute = ResolvePath(directory, path);
        string result = Run($"find {Quote(absolute)} -mindepth 1 -maxdepth 1 -printf '%f\\0%y\\0%s\\0%T@\\0'");
        if (result.Length == 0)
            return [];
        string[] fields = result.Split('\0');
        if (fields[^1].Length != 0 || (fields.Length - 1) % 4 != 0)
            throw new IOException("SCP folder listing was incomplete.");
        var entries = new List<FileEntry>();
        for (int i = 0; i < fields.Length - 1; i += 4)
        {
            string name = ValidateRemoteName(fields[i]);
            bool file = fields[i + 1] == "f";
            bool folder = fields[i + 1] == "d";
            long? size = file && long.TryParse(fields[i + 2], out long bytes) ? bytes : null;
            DateTime? modified = double.TryParse(fields[i + 3], NumberStyles.Float, CultureInfo.InvariantCulture, out double time)
                && time is > -62135596800 and < 253402300799
                ? DateTime.UnixEpoch.AddSeconds(time).ToLocalTime() : null;
            entries.Add(new FileEntry(name, CombineRemote(absolute, name), folder, file, size, modified));
        }
        return entries.OrderByDescending(entry => entry.IsDirectory).ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }

    public override void ChangeDirectory(string path) =>
        directory = ReadDirectory($"cd -P {Quote(ResolvePath(directory, path))} && printf '%s\\0' \"$PWD\"");

    public override void CreateDirectory(string parent, string name) =>
        Run($"mkdir -- {Quote(CombineRemote(parent, ValidateRemoteName(name)))}");

    public override void Rename(FileEntry entry, string parent, string name)
    {
        string from = Quote(entry.Path);
        string to = Quote(CombineRemote(parent, ValidateRemoteName(name)));
        Run($"mv -nT -- {from} {to} && ! test -e {from} && ! test -L {from}");
    }

    public override void Delete(FileEntry entry) =>
        Run($"{(entry.IsDirectory ? "rmdir" : "rm")} -- {Quote(entry.Path)}");

    public override void Upload(string localPath, string parent, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        string name = Path.GetFileName(localPath);
        string destination = Quote(CombineRemote(parent, ValidateRemoteName(name)));
        string temporary = CombineRemote(parent, ".cloudcore-" + Guid.NewGuid().ToString("N") + ".part");
        string quotedTemporary = Quote(temporary);
        using var input = File.OpenRead(localPath);
        void Report(object? sender, ScpUploadEventArgs e)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(name, e.Uploaded, e.Size);
        }

        token.ThrowIfCancellationRequested();
        Run($"test ! -e {destination} && test ! -L {destination}");
        transfer.Uploading += Report;
        try
        {
            transfer.Upload(input, temporary);
            token.ThrowIfCancellationRequested();
            Run($"ln -T -- {quotedTemporary} {destination}");
        }
        finally
        {
            transfer.Uploading -= Report;
            try { Run($"rm -f -- {quotedTemporary}"); }
            catch (Exception ex) when (ex is SshException or IOException) { }
        }
    }

    protected override void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress)
    {
        void Report(object? sender, ScpDownloadEventArgs e)
        {
            token.ThrowIfCancellationRequested();
            progress?.Invoke(remote.Name, e.Downloaded, e.Size);
        }
        token.ThrowIfCancellationRequested();
        transfer.Downloading += Report;
        try
        {
            transfer.Download(remote.Path, output);
            token.ThrowIfCancellationRequested();
        }
        finally { transfer.Downloading -= Report; }
    }

    private string ReadDirectory(string command)
    {
        string value = Run(command);
        if (!value.StartsWith('/') || !value.EndsWith('\0') || value[..^1].Contains('\0'))
            throw new IOException("SCP browsing requires a compatible UNIX shell.");
        return value[..^1];
    }

    private string Run(string text)
    {
        using var command = control.CreateCommand(text);
        command.CommandTimeout = TimeSpan.FromSeconds(20);
        string result = command.Execute();
        if (command.ExitStatus != 0)
            throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? "The SCP file operation was declined." : command.Error.Trim());
        return result;
    }

    private static string Quote(string path) => RemotePathTransformation.ShellQuote.Transform(path);

    public override void Dispose()
    {
        transfer.Dispose();
        control.Dispose();
        key?.Dispose();
    }
}
