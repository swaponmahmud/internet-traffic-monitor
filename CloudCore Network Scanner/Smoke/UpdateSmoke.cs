using System.Net;
using System.Text;
using System.Text.Json;
using CloudCoreNetworkScanner.Updates;

internal static class UpdateSmoke
{
    private const string Prefix = "cloudcore-ip-port-scanner-v";
    private const string InstallerName = "CloudCoreIPPortScannerSetup.exe";

    internal static async Task RunAsync()
    {
        using var client = new HttpClient(new ReleaseHandler());
        var checker = new GitHubUpdateChecker(client);
        var result = await checker.CheckAsync(new Version(1, 2, 0, 0), CancellationToken.None);
        Require(result?.Version == new Version(1, 10, 0), "Highest stable app version across pages");
        Require(result?.ReleasePage.AbsoluteUri ==
            "https://github.com/swaponmahmud/internet-traffic-monitor/releases/tag/cloudcore-ip-port-scanner-v1.10.0",
            "Canonical GitHub release page");
        Require(await checker.CheckAsync(new Version(1, 10, 0, 0), CancellationToken.None) is null,
            "Current build matching a stable tag does not prompt");

        using var failedClient = new HttpClient(new ReleaseHandler(HttpStatusCode.Forbidden));
        try
        {
            await new GitHubUpdateChecker(failedClient).CheckAsync(new Version(1, 0, 0), CancellationToken.None);
            throw new InvalidOperationException("An HTTP failure was reported as no update.");
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden)
        {
        }

        await RequireCancellationAsync(checker);
        Console.WriteLine("GitHub update checks passed with offline release fixtures.");
    }

    private static async Task RequireCancellationAsync(GitHubUpdateChecker checker)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await checker.CheckAsync(new Version(1, 0, 0), cancellation.Token);
            throw new InvalidOperationException("The update check ignored cancellation.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private static void Require(bool condition, string check)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Update check failed: {check}.");
        }
    }

    private sealed class ReleaseHandler(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Require(request.Method == HttpMethod.Get && request.Headers.Authorization is null,
                "Read-only anonymous request");
            Require(uri.GetLeftPart(UriPartial.Path) == "https://api.github.com/repos/swaponmahmud/internet-traffic-monitor/releases",
                "All pages use the intended GitHub repository endpoint");
            Require(request.Headers.UserAgent.Count > 0 && request.Headers.Accept.Any(value => value.MediaType == "application/vnd.github+json"),
                "GitHub request headers");

            var response = new HttpResponseMessage(status);
            object[] releases;
            if (uri.Query == "?per_page=100&page=1")
            {
                response.Headers.TryAddWithoutValidation("Link", "<https://example.invalid/untrusted>; rel=\"next\", <https://example.invalid/untrusted>; rel=\"last\"");
                releases =
                [
                    Release("another-app-v99.0.0"), Release(Prefix + "99.0.0", draft: true),
                    Release(Prefix + "98.0.0", prerelease: true), Release(Prefix + "97.0.0", assetName: "different.exe"),
                    Release(Prefix + "96.0.0", assetState: "new"), Release(Prefix + "95.0.0", size: 0),
                    Release(Prefix + "94.0.0", published: false), Release(Prefix + "93.0.0.0"),
                    Release(Prefix + "92.0.0-rc.1"), Release(Prefix + "091.0.0"), Release(Prefix + "1.3.0")
                ];
            }
            else
            {
                Require(uri.Query == "?per_page=100&page=2", "Requests next numbered page");
                response.Headers.TryAddWithoutValidation("Link", "<https://example.invalid/untrusted>; rel=\"prev\"");
                releases = [Release(Prefix + "1.10.0"), Release(Prefix + "1.9.0")];
            }

            response.Content = new StringContent(JsonSerializer.Serialize(releases), Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }
    }

    private static object Release(string tag, bool draft = false, bool prerelease = false, bool published = true,
        string assetName = InstallerName, string assetState = "uploaded", int size = 100) => new
    {
        tag_name = tag,
        draft,
        prerelease,
        published_at = published ? "2026-11-20T08:00:00Z" : null,
        html_url = "https://example.invalid/untrusted",
        assets = new[] { new { name = assetName, state = assetState, size } }
    };
}
