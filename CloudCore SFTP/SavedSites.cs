using System.IO;
using System.Text.Json;

namespace CloudCoreSftp;

internal sealed record SavedSite(string Name, string Host, int Port, string User, string KeyPath, string Fingerprint,
    ConnectionProtocol Protocol = ConnectionProtocol.Sftp, string Region = "us-east-1");

internal static class SavedSites
{
    private static readonly string Store = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CloudCoreSoft", "CloudCore SFTP", "sites.json");

    public static List<SavedSite> Read()
    {
        try
        {
            return JsonSerializer.Deserialize<List<SavedSite>>(File.ReadAllText(Store)) ?? [];
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public static List<SavedSite> Update(string name, SavedSite? replacement, SavedSite? expected, bool ignoreConflict = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
        // Synchronize updates from multiple instances without discarding changes to other sites.
        using var updateLock = new FileStream(Store + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var sites = Read();
        int index = sites.FindIndex(site => string.Equals(site.Name, name, StringComparison.OrdinalIgnoreCase));
        var current = index >= 0 ? sites[index] : null;
        if (current != expected)
        {
            if (ignoreConflict)
                return sites;
            throw new IOException("The saved site changed in another window. Reopen Site Manager and try again.");
        }
        if (index >= 0)
            sites.RemoveAt(index);
        if (replacement is not null)
            sites.Add(replacement);

        string temporary = Store + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(sites));
            File.Move(temporary, Store, overwrite: true);
            return sites;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
