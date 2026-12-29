using System.IO;
using System.Text.RegularExpressions;

namespace CloudCoreSftp;

public sealed record FileEntry(string Name, string Path, bool IsDirectory, bool CanTransfer, long? Length,
    DateTime? Modified = null)
{
    public bool CanCopy => IsDirectory || CanTransfer;
    public string Type => IsDirectory ? "Folder" : CanTransfer ? "File" : "Link / special";
    public string Size => Length is long bytes ? $"{bytes:N0} B" : "";
}

public abstract class RemoteSession : IDisposable
{
    public abstract bool IsConnected { get; }
    public abstract string WorkingDirectory { get; }
    public virtual bool SupportsRename => true;
    public abstract FileEntry[] List(string path);
    public abstract void ChangeDirectory(string path);
    public abstract void CreateDirectory(string directory, string name);
    public abstract void Rename(FileEntry entry, string directory, string name);
    public abstract void Delete(FileEntry entry);
    public abstract void Upload(string localPath, string remoteDirectory, CancellationToken token = default,
        Action<string, long, long>? progress = null);
    protected abstract void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress);

    public void UploadTree(string localPath, string remoteDirectory, CancellationToken token,
        Action<string, long, long> progress, int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        var attributes = File.GetAttributes(localPath);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Windows links and junctions are skipped during transfer.");

        if ((attributes & FileAttributes.Directory) == 0)
        {
            Upload(localPath, remoteDirectory, token, progress);
            return;
        }

        CheckDepth(depth);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(localPath));
        string destination = CombineRemote(remoteDirectory, name);
        CreateDirectory(remoteDirectory, name);
        foreach (string child in Directory.EnumerateFileSystemEntries(localPath))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                UploadTree(child, destination, token, progress, depth + 1);
        }
    }

    public void DownloadTree(FileEntry remote, string localDirectory, CancellationToken token,
        Action<string, long, long> progress, int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        if (!remote.IsDirectory)
        {
            Download(remote, localDirectory, token, progress);
            return;
        }

        CheckDepth(depth);
        string destination = Path.Combine(localDirectory, ValidateWindowsName(remote.Name));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"A file or folder named '{remote.Name}' already exists.");

        Directory.CreateDirectory(destination);
        foreach (var child in List(remote.Path).Where(entry => entry.CanCopy))
            DownloadTree(child, destination, token, progress, depth + 1);
    }

    public void Download(FileEntry remote, string localDirectory, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        if (!remote.CanTransfer)
            throw new IOException("The server entry cannot be saved as a regular Windows file.");

        string name = ValidateWindowsName(remote.Name);
        string destination = Path.Combine(localDirectory, name);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("A file with that name already exists in the local folder.");

        string temporary = Path.Combine(localDirectory, ".cloudcore-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                DownloadTo(remote, output, token, progress);
            }

            File.Move(temporary, destination);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    protected static void Copy(Stream source, Stream destination, string name, long length,
        CancellationToken token, Action<string, long, long>? progress)
    {
        var buffer = new byte[64 * 1024];
        long position = 0;
        long lastReport = Environment.TickCount64;
        progress?.Invoke(name, 0, length);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = source.ReadAsync(buffer.AsMemory(), token).AsTask().GetAwaiter().GetResult();
            if (count == 0)
                break;
            destination.WriteAsync(buffer.AsMemory(0, count), token).AsTask().GetAwaiter().GetResult();
            position += count;
            if (Environment.TickCount64 - lastReport >= 100)
            {
                progress?.Invoke(name, position, length);
                lastReport = Environment.TickCount64;
            }
        }
        token.ThrowIfCancellationRequested();
        progress?.Invoke(name, position, length);
    }

    private static void CheckDepth(int depth)
    {
        if (depth >= 128)
            throw new IOException("The folder tree exceeds the supported depth of 128 levels.");
    }

    protected static string ValidateRemoteName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/') || name.Contains('\0'))
            throw new IOException("Enter one server file or folder name without a slash.");
        return name;
    }

    public static string ValidateWindowsName(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' ') ||
            Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new IOException("The name cannot be used for a regular Windows file or folder.");
        return name;
    }

    public static string CombineRemote(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    protected static string ResolvePath(string directory, string path)
    {
        var segments = new List<string>();
        string absolute = path.StartsWith('/') ? path : CombineRemote(directory, path);
        foreach (string segment in absolute.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
            }
            else
                segments.Add(ValidateRemoteName(segment));
        }
        return "/" + string.Join('/', segments);
    }

    public abstract void Dispose();


}
