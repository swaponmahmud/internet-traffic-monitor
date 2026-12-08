using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CloudCoreNetworkScanner.Updates;

internal sealed record ScannerUpdate(Version Version, Uri ReleasePage);

internal sealed class GitHubUpdateChecker(HttpClient httpClient)
{
    private const string Repository = "swaponmahmud/internet-traffic-monitor";
    private const string TagPrefix = "cloudcore-ip-port-scanner-v";
    private const string InstallerName = "CloudCoreIPPortScannerSetup.exe";
    private const string ReleasesEndpoint = $"https://api.github.com/repos/{Repository}/releases";
    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly Regex NextPageLink = new(@"(?:^|,)\s*<[^>]+>\s*;\s*rel=""next""(?:\s*;|\s*,|\s*$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public GitHubUpdateChecker() : this(SharedHttpClient)
    {
    }

    public async Task<ScannerUpdate?> CheckAsync(Version currentVersion, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));

        var bestVersion = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        ScannerUpdate? update = null;
        for (var page = 1; ; page++)
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReleasesEndpoint}?per_page=100&page={page}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd($"CloudCoreIPPortScanner/{currentVersion}");
            request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var releases = await JsonSerializer.DeserializeAsync<Release[]>(body, cancellationToken: deadline.Token)
                .ConfigureAwait(false) ?? throw new JsonException("GitHub did not return a release list.");

            foreach (var release in releases)
            {
                if (release is not { Draft: false, Prerelease: false, PublishedAt: not null, TagName: { } tag }
                    || !tag.StartsWith(TagPrefix, StringComparison.Ordinal)
                    || !Version.TryParse(tag.AsSpan(TagPrefix.Length), out var version)
                    || version.Build < 0 || version.Revision >= 0 || version <= bestVersion
                    || !tag.AsSpan(TagPrefix.Length).SequenceEqual(version.ToString(3))
                    || release.Assets?.Any(asset => asset is { Name: InstallerName, State: "uploaded", Size: > 0 }) != true)
                {
                    continue;
                }

                bestVersion = version;
                update = new ScannerUpdate(version, new Uri($"https://github.com/{Repository}/releases/tag/{tag}"));
            }

            // Request the next page from the same endpoint instead of navigating to a URL from a response header.
            if (!response.Headers.TryGetValues("Link", out var links) || !links.Any(NextPageLink.IsMatch))
            {
                return update;
            }
        }
    }

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
        [property: JsonPropertyName("assets")] ReleaseAsset[]? Assets);

    private sealed record ReleaseAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("size")] long Size);
}
