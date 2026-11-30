using System.IO;
using System.Text.Json;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

internal sealed class DashboardPreferences
{
    private static readonly string FilePath = Path.Combine(Path.GetDirectoryName(UsageHistoryStore.DefaultPath)!,
        "dashboard-preferences.json");
    public decimal LimitGb { get; set; }
    public int BillingDay { get; set; } = 1;
    public DateOnly LastAlertCycle { get; set; }
    public int LastAlertLevel { get; set; }
    public bool NewAppAlerts { get; set; }
    public string[] KnownExecutables { get; set; } = [];

    public static DashboardPreferences Read()
    {
        try
        {
            return JsonSerializer.Deserialize<DashboardPreferences>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temporaryFile = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryFile, JsonSerializer.Serialize(this));
            File.Move(temporaryFile, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }
}
