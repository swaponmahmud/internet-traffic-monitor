using System.IO;
using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace CloudCoreSftp;

public sealed class S3Session : RemoteSession
{
    private readonly IAmazonS3 client;
    private readonly string bucket;
    private string directory = "/";
    private bool disposed;

    private S3Session(string bucket, IAmazonS3 client)
    {
        this.bucket = bucket;
        this.client = client;
    }

    public override bool IsConnected => !disposed;
    public override string WorkingDirectory => directory;
    public override bool SupportsRename => false;

    public static S3Session Connect(string bucket, string region, string accessKey, string secret, string sessionToken)
    {
        AWSCredentials credentials = sessionToken.Length == 0
            ? new BasicAWSCredentials(accessKey, secret)
            : new SessionAWSCredentials(accessKey, secret, sessionToken);
        return Connect(bucket, new AmazonS3Client(credentials, RegionEndpoint.GetBySystemName(region)));
    }

    public static S3Session Connect(string bucket, IAmazonS3 client)
    {
        try
        {
            client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 1 }).GetAwaiter().GetResult();
            return new S3Session(bucket, client);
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
        string prefix = Prefix(absolute);
        var entries = new List<FileEntry>();
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix, Delimiter = "/" };
        do
        {
            var page = client.ListObjectsV2Async(request).GetAwaiter().GetResult();
            foreach (string child in page.CommonPrefixes ?? [])
            {
                if (child.StartsWith(prefix, StringComparison.Ordinal) && child.Length > prefix.Length)
                {
                    string name = child[prefix.Length..].TrimEnd('/');
                    if (IsBrowserName(name))
                        entries.Add(new FileEntry(name, "/" + child.TrimEnd('/'), true, false, null));
                }
            }
            foreach (var item in page.S3Objects ?? [])
            {
                if (item.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string name = item.Key[prefix.Length..];
                    if (IsBrowserName(name))
                        entries.Add(new FileEntry(name, "/" + item.Key, false, true, item.Size, item.LastModified?.ToLocalTime()));
                }
            }
            if (page.IsTruncated == true && (string.IsNullOrEmpty(page.NextContinuationToken) ||
                page.NextContinuationToken == request.ContinuationToken))
                throw new IOException("S3 returned an invalid folder listing continuation token.");
            request.ContinuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (request.ContinuationToken is not null);

        return entries.DistinctBy(entry => (entry.Path, entry.IsDirectory)).OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }

    public override void ChangeDirectory(string path)
    {
        string absolute = ResolvePath(directory, path);
        if (absolute != "/" && !ContainsObjects(Prefix(absolute)))
            throw new IOException("The S3 folder does not exist.");
        directory = absolute;
    }

    public override void CreateDirectory(string parent, string name)
    {
        string prefix = Prefix(CombineRemote(parent, ValidateRemoteName(name)));
        if (ContainsObjects(prefix))
            throw new IOException("An S3 folder with that name already exists.");
        using var marker = new MemoryStream();
        Put(prefix, marker, CancellationToken.None);
    }

    public override void Rename(FileEntry entry, string parent, string name) =>
        throw new NotSupportedException("Amazon S3 renaming is unavailable.");

    public override void Delete(FileEntry entry)
    {
        if (entry.IsDirectory && List(entry.Path).Length != 0)
            throw new IOException("Only empty S3 folders can be deleted.");
        string key = entry.IsDirectory ? Prefix(entry.Path) : entry.Path[1..];
        client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }).GetAwaiter().GetResult();
    }

    public override void Upload(string localPath, string parent, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        string name = Path.GetFileName(localPath);
        using var input = File.OpenRead(localPath);
        long length = input.Length;
        if (length > 5L * 1024 * 1024 * 1024)
            throw new IOException("Single-object S3 uploads are limited to 5 GiB.");
        progress?.Invoke(name, 0, length);
        Put(Prefix(parent) + name, input, token);
        progress?.Invoke(name, length, length);
    }

    protected override void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress)
    {
        using var response = client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = remote.Path[1..] }, token)
            .GetAwaiter().GetResult();
        Copy(response.ResponseStream, output, remote.Name, remote.Length ?? response.ContentLength, token, progress);
    }

    private void Put(string key, Stream stream, CancellationToken token)
    {
        try
        {
            client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = bucket,
                Key = key,
                InputStream = stream,
                AutoCloseStream = false,
                IfNoneMatch = "*"
            }, token).GetAwaiter().GetResult();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new IOException("An S3 object with that name already exists.", ex);
        }
    }

    private bool ContainsObjects(string prefix) => client.ListObjectsV2Async(new ListObjectsV2Request
        { BucketName = bucket, Prefix = prefix, MaxKeys = 1 }).GetAwaiter().GetResult().S3Objects?.Count > 0;

    private static string Prefix(string path) => path == "/" ? "" : path.Trim('/') + "/";
    private static bool IsBrowserName(string name) => name.Length > 0 && name is not ("." or "..") &&
        !name.Contains('/') && !name.Contains('\0');

    public override void Dispose()
    {
        disposed = true;
        client.Dispose();
    }
}
