namespace CloudCorePcCare;

internal enum ScanArea
{
    PrivacyTraces,
    JunkFiles,
    InvalidShortcuts,
    RegistryEntries,
    AntivirusProtection,
    Firewall,
    OutdatedDrivers,
    OutdatedSoftware,
    SpywareThreats
}

internal enum ScanState { Pending, Complete, Attention, Partial, Unavailable }

internal sealed record ScanDetail(string Name, string Detail, RegistryCandidate? Registry = null, SoftwareOffer? Software = null);

internal sealed record ScanReading(ScanArea Area, ScanState State, string Status, string Note,
    IReadOnlyList<ScanDetail> Details);
