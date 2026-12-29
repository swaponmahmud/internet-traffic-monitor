using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace CloudCoreSftp;

public sealed class WebDavSession : RemoteSession
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly HttpMethod PropFind = new("PROPFIND");
    private readonly Uri endpoint;
    private readonly HttpClient client;
    private string directory = "/";
    private bool disposed;

    private WebDavSession(Uri endpoint, HttpClient client)
    {
        this.endpoint = endpoint;
        this.client = client;
    }

    public override bool IsConnected => !disposed;
    public override string WorkingDirectory => directory;

    public static WebDavSession Connect(Uri endpoint, string user, string secret)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        if (user.Length > 0)
        {
            if (user.Contains(':'))
            {
                client.Dispose();
                throw new IOException("A WebDAV username cannot contain a colon.");
            }
            string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        }

        try
        {
            var session = new WebDavSession(new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/"), client);
            session.ChangeDirectory("/");
            return session;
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
        var entries = new List<FileEntry>();
        foreach (var response in ReadProperties(absolute, 1))
        {
            string? target = ReadChildPath(response, absolute);
            var properties = ReadSuccessfulProperties(response);
            if (target is null || properties is null)
                continue;

            string name = target[(target.LastIndexOf('/') + 1)..];
            if (name.Length == 0)
                continue;
            bool folder = properties.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null;
            long? size = !folder && long.TryParse((string?)properties.Element(Dav + "getcontentlength"),
                NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) ? bytes : null;
            DateTime? modified = DateTimeOffset.TryParse((string?)properties.Element(Dav + "getlastmodified"),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.LocalDateTime : null;
            entries.Add(new FileEntry(name, target, folder, !folder, size, modified));
        }

        return entries.DistinctBy(entry => entry.Path).OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }

    public override void ChangeDirectory(string path)
    {
        string target = ResolvePath(directory, path);
        if (!ReadProperties(target, 0).Any(item =>
            ReadSuccessfulProperties(item)?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is not null))
            throw new IOException("The WebDAV path is not a folder.");
        directory = target;
    }

    public override void CreateDirectory(string parent, string name)
    {
        using var request = new HttpRequestMessage(new HttpMethod("MKCOL"), ToUri(CombineRemote(parent, ValidateRemoteName(name)), true));
        using var response = Send(request);
    }

    public override void Rename(FileEntry entry, string parent, string name)
    {
        using var request = new HttpRequestMessage(new HttpMethod("MOVE"), ToUri(entry.Path, entry.IsDirectory));
        request.Headers.TryAddWithoutValidation("Destination", ToUri(CombineRemote(parent, ValidateRemoteName(name)), entry.IsDirectory).AbsoluteUri);
        request.Headers.TryAddWithoutValidation("Overwrite", "F");
        using var response = Send(request);
    }

    public override void Delete(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            // A normal DAV DELETE removes the entire collection. Inspect raw members,
            // including names the Windows file browser cannot represent.
            var members = ReadProperties(entry.Path, 1);
            if (members.Length != 1 ||
                ReadSuccessfulProperties(members[0])?.Element(Dav + "resourcetype")?.Element(Dav + "collection") is null)
                throw new IOException("Only empty folders can be deleted.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Delete, ToUri(entry.Path, entry.IsDirectory));
        using var response = Send(request);
    }

    public override void Upload(string localPath, string parent, CancellationToken token = default,
        Action<string, long, long>? progress = null)
    {
        string name = Path.GetFileName(localPath);
        using var stream = File.OpenRead(localPath);
        using var request = new HttpRequestMessage(HttpMethod.Put, ToUri(CombineRemote(parent, ValidateRemoteName(name)), false))
            { Content = new StreamContent(stream) };
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        progress?.Invoke(name, 0, stream.Length);
        using var response = Send(request, token);
        progress?.Invoke(name, stream.Length, stream.Length);
    }

    protected override void DownloadTo(FileEntry remote, Stream output, CancellationToken token,
        Action<string, long, long>? progress)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ToUri(remote.Path, false));
        using var response = Send(request, token);
        using var source = response.Content.ReadAsStream(token);
        Copy(source, output, remote.Name, remote.Length ?? response.Content.Headers.ContentLength ?? 0, token, progress);
    }

    private XElement[] ReadProperties(string path, int depth)
    {
        const string body = """
            <d:propfind xmlns:d="DAV:"><d:prop>
            <d:resourcetype/><d:getcontentlength/><d:getlastmodified/>
            </d:prop></d:propfind>
            """;
        using var request = new HttpRequestMessage(PropFind, ToUri(path, true))
            { Content = new StringContent(body, Encoding.UTF8, "application/xml") };
        request.Headers.TryAddWithoutValidation("Depth", depth.ToString(CultureInfo.InvariantCulture));
        using var response = Send(request);
        using var stream = response.Content.ReadAsStream();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32_000_000 });
        var root = XDocument.Load(xml).Root;
        if (root?.Name != Dav + "multistatus")
            throw new IOException("The HTTP server did not return a WebDAV folder listing.");
        return root.Elements(Dav + "response").ToArray();
    }

    private static XElement? ReadSuccessfulProperties(XElement response) => response.Elements(Dav + "propstat")
        .Where(status => ((string?)status.Element(Dav + "status"))?.Split(' ').ElementAtOrDefault(1) == "200")
        .Select(status => status.Element(Dav + "prop")).FirstOrDefault(prop => prop is not null);

    private string? ReadChildPath(XElement response, string folder)
    {
        if (!Uri.TryCreate(ToUri(folder, true), (string?)response.Element(Dav + "href"), out Uri? href) ||
            href.Scheme != endpoint.Scheme || href.IdnHost != endpoint.IdnHost || href.Port != endpoint.Port ||
            !href.AbsolutePath.StartsWith(endpoint.AbsolutePath, StringComparison.Ordinal))
            return null;

        var parts = href.AbsolutePath[endpoint.AbsolutePath.Length..].TrimEnd('/').Split('/');
        var decoded = parts.Select(Uri.UnescapeDataString).ToArray();
        if (decoded.Any(part => part is "" or "." or ".." || part.Contains('/') || part.Contains('\\') || part.Contains('\0')))
            return null;
        var path = "/" + string.Join('/', decoded);
        string parent = path[..(path.LastIndexOf('/') + 1)].TrimEnd('/');
        return parent == folder.TrimEnd('/') ? path : null;
    }

    private Uri ToUri(string path, bool folder)
    {
        string relative = string.Join('/', path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        return new Uri(endpoint.AbsoluteUri + relative + (folder && relative.Length > 0 ? "/" : ""));
    }

    private HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token = default)
    {
        var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).GetAwaiter().GetResult();
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
                throw new IOException("A file or folder with that name already exists on the WebDAV server.");
            throw new IOException($"WebDAV {request.Method} failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }
    }

    public override void Dispose()
    {
        disposed = true;
        client.Dispose();
    }
}
