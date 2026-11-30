using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace InternetTrafficMonitor.Core;

public sealed record WebsiteRule(string Domain, bool IncludeSubdomains, bool Allowed)
{
    public string Action => Allowed ? "Allow" : "Block";
    public string Scope => IncludeSubdomains ? "Domain and subdomains" : "Domain only";
}

public sealed record WebsiteAdapter(string Id, string? Suffix, string[] OriginalV4, string[] Upstream);
public sealed record WebsiteFilterState(bool AdultEnabled, WebsiteRule[] Rules, WebsiteAdapter[]? Adapters = null,
    string? ActivityOwner = null, Guid? ActivitySession = null, bool ManualFilteringPaused = false,
    Guid? ActivityHistory = null)
{
    public bool Active => AdultEnabled || (!ManualFilteringPaused && Rules.Any(rule => !rule.Allowed));
}

public enum WebsiteFilterResult
{
    Success = 0,
    InvalidDomain = 40,
    ConflictingRule = 41,
    NoConnectedAdapter = 42,
    BlockResponderUnavailable = 43,
    FamilyDnsUnavailable = 44,
    Failed = 45,
    WindowsResolverBypassed = 46,
    DnsRestoreIncomplete = 47
}

public static class WebsiteFilter
{
    private const string StatePath = @"HKEY_LOCAL_MACHINE\SOFTWARE\CloudCoreSoft\InternetTrafficMonitor";
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static WebsiteFilterState Read()
    {
        string? saved = Registry.GetValue(StatePath, "WebsiteFilter", null) as string;
        return saved is null ? new(false, []) : JsonSerializer.Deserialize<WebsiteFilterState>(saved, Json) ?? new(false, []);
    }

    public static bool NeedsBlockResponder()
    {
        try
        {
            var settings = Read();
            return (Registry.GetValue(StatePath, "PrepareWebsiteBlock", null) is long deadline &&
                deadline > DateTime.UtcNow.Ticks) || settings.Active || settings.Adapters is { Length: > 0 };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                             or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static string? NormalizeDomain(string value)
    {
        string host = value.Trim();
        if (host.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
                return null;
            host = uri.Host;
        }

        if (host.EndsWith('.'))
            host = host[..^1];
        if (!host.Contains('.') || IPAddress.TryParse(host, out _))
            return null;

        string ascii;
        try { ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }

        return ascii.Length <= 253 && ascii.Split('.').All(label =>
            label is { Length: > 0 and <= 63 } && label[0] != '-' && label[^1] != '-' &&
            label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ? ascii : null;
    }

    public static async Task<WebsiteFilterResult> ChangeAsync(string action, string? value = null, bool subdomains = false)
    {
        if (action is not ("adult-on" or "adult-off" or "manual-on" or "block" or "allow" or "remove" or "reset"))
            return WebsiteFilterResult.Failed;
        string? domain = value is null ? null : NormalizeDomain(value);
        if ((action is "block" or "allow" or "remove") && domain is null)
            return WebsiteFilterResult.InvalidDomain;
        if (action is "block" or "adult-on" or "manual-on")
        {
            try
            {
                Registry.SetValue(StatePath, "PrepareWebsiteBlock", DateTime.UtcNow.AddSeconds(30).Ticks,
                    RegistryValueKind.QWord);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                or System.Security.SecurityException)
            {
                return WebsiteFilterResult.Failed;
            }

            bool ready = false;
            var deadline = Stopwatch.StartNew();
            do
            {
                ready = await WebsiteDns.CheckResponderAsync().ConfigureAwait(false);
                if (!ready)
                    await Task.Delay(400).ConfigureAwait(false);
            }
            while (!ready && deadline.Elapsed < TimeSpan.FromSeconds(7));
            if (!ready)
                return WebsiteFilterResult.BlockResponderUnavailable;
        }

        var request = JsonSerializer.Serialize(new { action, domain, subdomains });
        string encodedRequest = Convert.ToBase64String(Encoding.UTF8.GetBytes(request));
        var assembly = typeof(WebsiteFilter).Assembly;
        using var resource = assembly.GetManifestResourceStream("InternetTrafficMonitor.Core.WebsiteFilterPolicy.ps1")
            ?? throw new InvalidOperationException("Website filtering policy script is missing.");
        using var reader = new StreamReader(resource);
        string script = "$encodedRequest = '" + encodedRequest + "'\n" + reader.ReadToEnd();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return WebsiteFilterResult.Failed;
            await process.WaitForExitAsync().ConfigureAwait(false);
            return Enum.IsDefined(typeof(WebsiteFilterResult), process.ExitCode)
                ? (WebsiteFilterResult)process.ExitCode : WebsiteFilterResult.Failed;
        }
        catch (Win32Exception)
        {
            return WebsiteFilterResult.Failed;
        }
    }
}
