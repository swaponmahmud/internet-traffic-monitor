using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using InternetTrafficMonitor;

internal static class UpdateSmoke
{
    internal static async Task VerifyAsync()
    {
        var handler = new ReleaseHandler();
        using var http = new HttpClient(handler);
        var checker = new GitHubMeterUpdates(http);

        var update = await checker.CheckAsync(new Version(1, 1, 6, 0), CancellationToken.None);
        const string url = "https://github.com/swaponmahmud/internet-traffic-monitor/releases/download/v1.10.0/CloudCoreInternetMeter-Setup-1.10.0-x64.exe";
        if (update?.Version != new Version(1, 10, 0) || update.InstallerUrl.AbsoluteUri != url || handler.Requests != 2)
            throw new InvalidOperationException("Update checker did not pick the newest stable Internet Meter installer.");

        if (await checker.CheckAsync(new Version(1, 10, 0, 0), CancellationToken.None) is not null)
            throw new InvalidOperationException("Update checker offered a current, older, prerelease or unrelated release.");

        Console.WriteLine("GitHub update selection, pagination, and the installer URL passed.");
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (request.RequestUri is not { Host: "api.github.com", AbsolutePath: "/repos/swaponmahmud/internet-traffic-monitor/releases" })
                throw new InvalidOperationException("Update checker sent a request to an unexpected endpoint.");

            bool firstPage = request.RequestUri.Query.EndsWith("page=1", StringComparison.Ordinal);
            var releases = firstPage
                ? new[]
                {
                    Release("v1.9.0", "CloudCoreInternetMeter-Setup-1.9.0-x64.exe"),
                    Release("v5.0.0", "CloudCoreInternetMeter-Setup-5.0.0-x64.exe", prerelease: true),
                    Release("v4.0.0", "CloudCoreInternetMeter-Setup-4.0.0-x64.exe", draft: true),
                    Release("v3.0.0", "CloudCoreInternetMeter-Setup-3.0.0-x64.exe", state: "new"),
                    Release("v2.0.0", "Unrelated-Setup-2.0.0-x64.exe"),
                    Release("cloudcore-netflow-monitor-v2.2.0", "CloudCoreInternetMeter-Setup-2.2.0-x64.exe")
                }
                : new[]
                {
                    Release("v1.10.0", "CloudCoreInternetMeter-Setup-1.10.0-x64.exe"),
                    Release("v1.1.6", "CloudCoreInternetMeter-Setup-1.1.6-x64.exe")
                };
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(releases), Encoding.UTF8, "application/json")
            };
            if (firstPage)
                response.Headers.TryAddWithoutValidation("Link", "<https://example.invalid/elsewhere>; rel=\"next\"");
            return Task.FromResult(response);
        }
    }

    private static object Release(string tag, string installer, bool draft = false, bool prerelease = false, string state = "uploaded") =>
        new
        {
            tag_name = tag,
            draft,
            prerelease,
            published_at = "2026-12-08T00:00:00Z",
            assets = new[] { new { name = installer, state, size = 1, browser_download_url = "https://example.invalid/setup.exe" } }
        };
}
