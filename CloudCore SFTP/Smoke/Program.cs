using CloudCoreSftp;
using Amazon.Runtime;
using Amazon.S3;
using FluentFTP;
using System.Text.Json;

if (args[0] == "protocols")
{
    string mode = args[1];
    using RemoteSession session = mode switch
    {
        "ftp" => FtpSession.Connect("127.0.0.1", int.Parse(args[2]), "fixture", "test-password", false),
        "ftps" => ConnectFixtureFtps(int.Parse(args[2]), args[4]),
        "webdav" => WebDavSession.Connect(new Uri(args[2]), "fixture", "test-password"),
        "scp" => ScpSession.Connect("127.0.0.1", int.Parse(args[2]), "fixture", "test-password", "", args[4]),
        "s3" => S3Session.Connect("fixture-bucket", new AmazonS3Client(
            new BasicAWSCredentials("fixture-key", "fixture-secret"), new AmazonS3Config
            {
                ServiceURL = args[2], ForcePathStyle = true, AuthenticationRegion = "us-east-1"
            })),
        _ => throw new ArgumentException(mode)
    };
    ExerciseSession(session, args[3], mode);
    return;
}

int port = int.Parse(args[0]);
string fingerprint = args[1];
string key = args[2];
string folder = args[3];

const string legacySite = """
    {"Name":"Legacy","Host":"example.test","Port":22,"User":"test","KeyPath":"","Fingerprint":""}
    """;
var savedSiteType = typeof(RemoteSession).Assembly.GetType("CloudCoreSftp.SavedSite")!;
var legacy = JsonSerializer.Deserialize(legacySite, savedSiteType);
Require(savedSiteType.GetProperty("Protocol")?.GetValue(legacy)?.ToString() == "Sftp" &&
    savedSiteType.GetProperty("Region")?.GetValue(legacy)?.ToString() == "us-east-1",
    "Older saved sites without a protocol still open as SFTP sites");

Require(SftpSession.ProbeHostFingerprint("127.0.0.1", port) == fingerprint,
    "First connection can read the server key before authentication");

ExpectIOException(() => SftpSession.Connect("127.0.0.1", port, "fixture", "test-password", "",
    _ => false).Dispose(), "Server identity was declined");

using (var session = SftpSession.Connect("127.0.0.1", port, "fixture", "test-password", "",
           actual => actual == fingerprint))
{
    Require(session.List("/").Any(entry => entry is { Name: "files", IsDirectory: true }), "Root folder list");
    session.ChangeDirectory("/files");
    Require(session.WorkingDirectory == "/files", "Remote folder navigation");
    string local = Path.Combine(folder, "বাংলা file.bin");
    var data = new byte[300_007];
    new Random(2026).NextBytes(data);
    File.WriteAllBytes(local, data);
    session.Upload(local, session.WorkingDirectory);
    ExpectIOException(() => session.Upload(local, session.WorkingDirectory), "already exists");
    var remote = session.List(".").Single(entry => entry.Name == Path.GetFileName(local));
    Require(remote.Length == data.Length && remote.CanTransfer, "Remote file metadata");

    var destinationFolder = Directory.CreateDirectory(Path.Combine(folder, "download"));
    session.Download(remote, destinationFolder.FullName);
    string destination = Path.Combine(destinationFolder.FullName, remote.Name);
    Require(File.ReadAllBytes(destination).SequenceEqual(data), "Binary upload/download round trip");
    ExpectIOException(() => session.Download(remote, destinationFolder.FullName), "already exists");
    ExpectIOException(() => session.Download(remote with { Name = "../escape" }, destinationFolder.FullName),
        "regular Windows file");
    Require(!session.List(".").Any(entry => entry.Name.EndsWith(".part")), "Remote staging cleanup");
    Require(!destinationFolder.EnumerateFiles("*.part").Any(), "Local staging cleanup");

    var tree = Directory.CreateDirectory(Path.Combine(folder, "tree"));
    tree.CreateSubdirectory("empty");
    File.WriteAllBytes(Path.Combine(tree.CreateSubdirectory("nested").FullName, "data.bin"), data);
    session.UploadTree(tree.FullName, session.WorkingDirectory, default, (_, _, _) => { });
    var remoteTree = session.List(".").Single(entry => entry is { Name: "tree", IsDirectory: true });
    session.DownloadTree(remoteTree, destinationFolder.FullName, default, (_, _, _) => { });
    string restored = Path.Combine(destinationFolder.FullName, "tree");
    Require(File.ReadAllBytes(Path.Combine(restored, "nested", "data.bin")).SequenceEqual(data), "Nested transfer");
    Require(Directory.Exists(Path.Combine(restored, "empty")), "Empty directory transfer");
    ExpectIOException(() => session.DownloadTree(remoteTree, destinationFolder.FullName, default, (_, _, _) => { }),
        "already exists");

    session.CreateDirectory(session.WorkingDirectory, "rename-me");
    var entry = session.List(".").Single(entry => entry.Name == "rename-me");
    session.Rename(entry, session.WorkingDirectory, "renamed");
    session.Delete(session.List(".").Single(entry => entry.Name == "renamed"));
    Require(!session.List(".").Any(entry => entry.Name is "rename-me" or "renamed"), "Remote folder management");

    string interrupted = Path.Combine(folder, "cancelled.bin");
    File.WriteAllBytes(interrupted, data);
    using var cancelUpload = new CancellationTokenSource();
    RequireCancelled(() => session.Upload(interrupted, session.WorkingDirectory, cancelUpload.Token,
        (_, _, _) => cancelUpload.Cancel()));
    Require(!session.List(".").Any(entry => entry.Name == "cancelled.bin" || entry.Name.EndsWith(".part")),
        "Cancelled upload cleans staging");

    var cancelledDownload = Directory.CreateDirectory(Path.Combine(folder, "cancelled download"));
    using var cancelDownload = new CancellationTokenSource();
    RequireCancelled(() => session.Download(remote, cancelledDownload.FullName, cancelDownload.Token,
        (_, _, _) => cancelDownload.Cancel()));
    Require(!cancelledDownload.EnumerateFileSystemInfos().Any(), "Cancelled download cleans staging");
}

using (var session = SftpSession.Connect("127.0.0.1", port, "fixture", "test-passphrase", key,
           actual => actual == fingerprint))
{
    Require(session.IsConnected, "Encrypted private key login");
}

Console.WriteLine("Passed SFTP authentication, folder navigation and management, recursive transfers, and cancellation cleanup.");

static void Require(bool passed, string detail)
{
    if (!passed)
        throw new InvalidOperationException(detail);
}

static void ExpectIOException(Action action, string detail)
{
    try
    {
        action();
    }
    catch (IOException ex) when (ex.Message.Contains(detail, StringComparison.Ordinal))
    {
        return;
    }
    throw new InvalidOperationException($"Expected transfer failure containing '{detail}'.");
}

static void RequireCancelled(Action action)
{
    try { action(); }
    catch (OperationCanceledException) { return; }
    throw new InvalidOperationException("Transfer should have been cancelled.");
}

static void ExerciseSession(RemoteSession session, string scratch, string mode)
{
    string original = session.WorkingDirectory;
    session.CreateDirectory(original, "test-folder");
    session.ChangeDirectory("test-folder");
    string destination = session.WorkingDirectory;
    string file = Path.Combine(scratch, "sample file.bin");
    var bytes = new byte[122_013];
    new Random(42).NextBytes(bytes);
    File.WriteAllBytes(file, bytes);
    session.UploadTree(file, destination, default, (_, _, _) => { });
    var remote = session.List(".").Single(entry => entry is { Name: "sample file.bin", CanTransfer: true });
    var parent = session.List(original).Single(entry => entry is { Name: "test-folder", IsDirectory: true });
    try
    {
        session.Delete(parent);
        throw new InvalidOperationException($"{mode} deleted a nonempty folder.");
    }
    catch (IOException) { }
    var downloads = Directory.CreateDirectory(Path.Combine(scratch, "downloads"));
    session.DownloadTree(remote, downloads.FullName, default, (_, _, _) => { });
    Require(File.ReadAllBytes(Path.Combine(downloads.FullName, remote.Name)).SequenceEqual(bytes), $"{mode} byte-for-byte transfer");
    try
    {
        session.Upload(file, destination);
        throw new InvalidOperationException($"{mode} overwrote the original file.");
    }
    catch (IOException) { }
    if (session.SupportsRename)
    {
        session.Rename(remote, destination, "renamed.bin");
        remote = session.List(".").Single(entry => entry.Name == "renamed.bin");
    }
    session.Delete(remote);
    Require(session.List(".").Length == 0, $"{mode} file removed");
    session.ChangeDirectory(original);
    session.Delete(parent);
    Console.WriteLine($"Passed {mode}: browsing, non-overwriting transfer, byte-for-byte download, and cleanup.");
}

static FtpSession ConnectFixtureFtps(int port, string thumbprint)
{
    var config = new FtpConfig { EncryptionMode = FtpEncryptionMode.Explicit, DataConnectionEncryption = true };
    var client = new AsyncFtpClient("127.0.0.1", "fixture", "test-password", port, config);
    client.ValidateCertificate += (_, e) => e.Accept =
        string.Equals(e.Certificate?.GetCertHashString(), thumbprint, StringComparison.OrdinalIgnoreCase);
    return FtpSession.Connect(client);
}
