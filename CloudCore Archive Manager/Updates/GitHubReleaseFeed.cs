using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CloudCoreArchiveManager.Updates;

internal sealed record AvailableRelease(Version Version, Uri Page);

internal static class GitHubReleaseFeed
{
    private const string Repository = "swaponmahmud/internet-traffic-monitor";
    private const string ApiBase = "https://api.github.com/repos/" + Repository;
    private const string ReleasePage = "https://github.com/" + Repository + "/releases";
    private const string TagPrefix = "cloudcore-archive-manager-v";
    private const string TagReferencePrefix = "refs/tags/";
    private const int MaxCandidateChecks = 6;

    internal static HttpClient CreateClient(Version installedVersion)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        };
        var client = new HttpClient(handler) { MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"CloudCoreArchiveManager/{installedVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    internal static async Task<AvailableRelease?> GetNewestAsync(
        HttpClient client, Version installedVersion, CancellationToken cancellationToken)
    {
        using var tagsResponse = await client.GetAsync(ApiBase + "/git/matching-refs/tags/" + TagPrefix, cancellationToken)
            .ConfigureAwait(false);
        using var tags = await ReadResponseAsync(tagsResponse, cancellationToken).ConfigureAwait(false);
        if (tags.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GitHub returned an unexpected project tag list.");

        var candidates = new SortedDictionary<Version, string>();
        foreach (var item in tags.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || ReadString(item, "ref") is not { } reference ||
                !reference.StartsWith(TagReferencePrefix + TagPrefix, StringComparison.Ordinal))
                continue;
            var tag = reference[TagReferencePrefix.Length..];
            var versionText = tag[TagPrefix.Length..];
            if (Version.TryParse(versionText, out var version) && version.Build >= 0 && version.Revision == -1 &&
                version.ToString(3) == versionText && version > installedVersion)
            {
                candidates.TryAdd(version, tag);
            }
        }

        foreach (var (version, tag) in candidates.Reverse().Take(MaxCandidateChecks))
        {
            using var response = await client.GetAsync($"{ApiBase}/releases/tags/{tag}", cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                continue;
            using var release = await ReadResponseAsync(response, cancellationToken).ConfigureAwait(false);
            if (ReadRelease(release.RootElement, tag, version) is { } available)
                return available;
        }

        if (candidates.Count > MaxCandidateChecks)
            throw new InvalidDataException("Several recent project tags have no published installer. Check the GitHub releases page for more information.");
        return null;
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests ||
            response.StatusCode == HttpStatusCode.Forbidden && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
            remaining.Contains("0", StringComparer.Ordinal))
        {
            throw new HttpRequestException("GitHub is limiting public update requests. Try again later.",
                inner: null, response.StatusCode);
        }
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static AvailableRelease? ReadRelease(JsonElement item, string tag, Version version)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !item.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False ||
            ReadString(item, "tag_name") != tag)
            return null;

        var page = $"{ReleasePage}/tag/{tag}";
        if (ReadString(item, "html_url") != page || !item.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || ReadString(asset, "name") is not { } name ||
                name is not ("Setup.exe" or "CloudCore-Archive-Manager-Setup.exe") ||
                ReadString(asset, "state") != "uploaded" ||
                ReadString(asset, "browser_download_url") is not { } download)
                continue;

            if (download == $"{ReleasePage}/download/{tag}/{name}")
                return new AvailableRelease(version, new Uri(page));
        }
        return null;
    }

    private static string? ReadString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
