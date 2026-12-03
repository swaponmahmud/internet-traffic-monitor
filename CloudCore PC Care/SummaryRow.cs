using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CloudCorePcCare;

internal sealed class SummaryRow(ScanArea area) : INotifyPropertyChanged
{
    private ScanReading reading = new(area, ScanState.Pending, "Ready to scan", string.Empty, []);
    private bool isSelected;
    private bool canSelect;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ScanArea Area { get; } = area;
    public string Title => Area switch
    {
        ScanArea.PrivacyTraces => "Privacy traces",
        ScanArea.JunkFiles => "Junk files",
        ScanArea.InvalidShortcuts => "Invalid shortcuts",
        ScanArea.RegistryEntries => "Registry entries",
        ScanArea.AntivirusProtection => "Antivirus protection",
        ScanArea.Firewall => "Firewall",
        ScanArea.OutdatedDrivers => "Outdated drivers",
        ScanArea.OutdatedSoftware => "Outdated software",
        ScanArea.SpywareThreats => "Spyware threats",
        _ => throw new ArgumentOutOfRangeException(nameof(Area))
    };
    public bool CanClean => Area is ScanArea.PrivacyTraces or ScanArea.JunkFiles or ScanArea.InvalidShortcuts;
    public string DetailsLabel => Area is ScanArea.RegistryEntries or ScanArea.OutdatedSoftware ? "Review" : "Details";
    public string DetailsName => Area switch
    {
        ScanArea.RegistryEntries => "Review Registry entries and cleanup options",
        ScanArea.OutdatedSoftware => "Review software update offers",
        _ => $"Details for {Title}"
    };
    public ScanReading Reading
    {
        get => reading;
        set
        {
            reading = value;
            Notify();
            Notify(nameof(HasResult));
        }
    }
    public bool HasResult => Reading.State != ScanState.Pending;
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value)
                return;
            isSelected = value;
            Notify();
        }
    }
    public bool CanSelect
    {
        get => canSelect;
        set
        {
            canSelect = value;
            Notify();
        }
    }

    public static ScanArea AreaFor(CleanupCategory category) => category switch
    {
        CleanupCategory.RecentItems => ScanArea.PrivacyTraces,
        CleanupCategory.InvalidShortcuts => ScanArea.InvalidShortcuts,
        _ => ScanArea.JunkFiles
    };

    private void Notify([CallerMemberName] string property = "") =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
