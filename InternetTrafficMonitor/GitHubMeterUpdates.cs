using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InternetTrafficMonitor;

internal sealed record MeterUpdate(Version Version, Uri InstallerUrl);

internal sealed class GitHubMeterUpdates(HttpClient httpClient)
{
    private const string Repository = "swaponmahmud/internet-traffic-monitor";
    private const string ReleasesApi = $"https://api.github.com/repos/{Repository}/releases";
    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12)
    };
    private static readonly Regex NextPageLink = new(@"<[^>]+>\s*;\s*rel=""next""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal GitHubMeterUpdates() : this(SharedHttpClient)
    {
    }

    internal async Task<MeterUpdate?> CheckAsync(Version installedVersion, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var bestVersion = new Version(installedVersion.Major, installedVersion.Minor, installedVersion.Build);
        MeterUpdate? update = null;
        for (int page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReleasesApi}?per_page=100&page={page}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd($"CloudCoreInternetMeter/{installedVersion.ToString(3)}");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var releases = await JsonSerializer.DeserializeAsync<Release[]>(body, cancellationToken: deadline.Token)
                .ConfigureAwait(false) ?? throw new JsonException("GitHub did not return a release list.");

            foreach (var release in releases)
            {
                if (release is not { Draft: false, Prerelease: false, PublishedAt: not null, TagName: { } tag }
                    || !tag.StartsWith('v')
                    || !Version.TryParse(tag.AsSpan(1), out var version)
                    || version.Build < 0 || version.Revision >= 0 || version <= bestVersion
                    || !tag.AsSpan(1).SequenceEqual(version.ToString(3)))
                {
                    continue;
                }

                string installer = $"CloudCoreInternetMeter-Setup-{version.ToString(3)}-x64.exe";
                if (release.Assets?.Any(asset => asset is { State: "uploaded", Size: > 0 } && asset.Name == installer) != true)
                    continue;

                bestVersion = version;
                // Use the expected GitHub path for this product. Never open a URL from the response body.
                update = new MeterUpdate(version, new Uri($"https://github.com/{Repository}/releases/download/{tag}/{installer}"));
            }

            if (!response.Headers.TryGetValues("Link", out var links) || !links.Any(NextPageLink.IsMatch))
                return update;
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
