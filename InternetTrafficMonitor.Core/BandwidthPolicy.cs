using System.Security.Cryptography;
using System.Text;

namespace InternetTrafficMonitor.Core;

public static class BandwidthPolicy
{
    public static Task<int> ClearOwnedAsync() =>
        WindowsPolicyCommand.RunAsync("BandwidthPolicy.ps1", new { clearOwned = true });

    public static async Task<int> SetAsync(string path, uint bitsPerSecond)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            (bitsPerSecond > 0 && (!File.Exists(path) || bitsPerSecond < 10_000)))
            return 52;

        string name = "CloudCoreSoft.ITM." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        return await WindowsPolicyCommand.RunAsync("BandwidthPolicy.ps1", new { path, name, bitsPerSecond })
            .ConfigureAwait(false);
    }
}
