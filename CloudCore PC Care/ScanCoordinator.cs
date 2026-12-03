namespace CloudCorePcCare;

internal sealed class ScanCoordinator(CleanupService cleanup)
{
    private static readonly CleanupCategory[] JunkCategories =
        [CleanupCategory.TemporaryFiles, CleanupCategory.ChromeCache, CleanupCategory.EdgeCache];

    public async Task<CleanupScan> ScanAsync(IProgress<ScanReading> progress, CancellationToken cancellationToken)
    {
        var files = Task.Run(() => ReadFiles(progress, cancellationToken), cancellationToken);
        var shortcuts = Task.Run(() => ReadShortcuts(progress, cancellationToken), cancellationToken);
        var registry = Task.Run(() => ReadRegistry(progress, cancellationToken), cancellationToken);
        var security = ReadProviders(SecurityAudit.ScanAsync,
            [ScanArea.AntivirusProtection, ScanArea.Firewall, ScanArea.SpywareThreats], progress, cancellationToken);
        var updates = ReadProviders(UpdateAudit.ScanAsync,
            [ScanArea.OutdatedDrivers, ScanArea.OutdatedSoftware], progress, cancellationToken);

        await Task.WhenAll(files, shortcuts, registry, security, updates).ConfigureAwait(false);
        var scanned = await files.ConfigureAwait(false) ?? new CleanupScan(cleanup, [], [], 0, false);
        return cleanup.IncludeInvalidShortcuts(scanned, await shortcuts.ConfigureAwait(false));
    }

    private CleanupScan? ReadFiles(IProgress<ScanReading> progress, CancellationToken token)
    {
        try
        {
            var scan = cleanup.Scan(token);
            progress.Report(FileReading(ScanArea.PrivacyTraces, scan, [CleanupCategory.RecentItems],
                "Current-user Windows Recent Items shortcuts. The original documents and browser history stay intact."));
            progress.Report(FileReading(ScanArea.JunkFiles, scan, JunkCategories,
                "Old temporary files and disk/code caches in supported Chrome and Edge profiles."));
            return scan;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            progress.Report(Unavailable(ScanArea.PrivacyTraces, error.Message));
            progress.Report(Unavailable(ScanArea.JunkFiles, error.Message));
            return null;
        }
    }

    private IReadOnlyList<CleanupFile> ReadShortcuts(IProgress<ScanReading> progress, CancellationToken token)
    {
        var candidates = new List<CleanupFile>();
        try
        {
            var report = ReferenceAudit.ScanShortcuts(token, shortcut =>
            {
                if (cleanup.SnapshotShortcut(shortcut) is { } candidate)
                    candidates.Add(candidate);
            });
            progress.Report(report);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            progress.Report(Unavailable(ScanArea.InvalidShortcuts, error.Message));
            return [];
        }
        return candidates;
    }

    private static void ReadRegistry(IProgress<ScanReading> progress, CancellationToken token)
    {
        try
        {
            progress.Report(ReferenceAudit.ScanRegistry(token));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            progress.Report(Unavailable(ScanArea.RegistryEntries, error.Message));
        }
    }

    private static async Task ReadProviders(Func<CancellationToken, Task<IReadOnlyList<ScanReading>>> provider,
        ScanArea[] areas, IProgress<ScanReading> progress, CancellationToken token)
    {
        IReadOnlyList<ScanReading> reports;
        try
        {
            reports = await Task.Run(() => provider(token), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
        {
            reports = areas.Select(area => Unavailable(area, error.Message)).ToArray();
        }
        foreach (var area in areas)
        {
            var reading = reports.FirstOrDefault(result => result.Area == area);
            progress.Report(reading ?? Unavailable(area, "The Windows provider did not return a result."));
        }
    }

    private static ScanReading FileReading(ScanArea area, CleanupScan scan, CleanupCategory[] categories, string scope)
    {
        var groups = scan.Categories.Where(group => categories.Contains(group.Category)).ToArray();
        var details = groups.Select(group =>
        {
            var text = group.BrowserRunning ? "Close the browser and its background processes, then scan again."
                : $"{group.FileCount:N0} files · {MainWindow.FormatBytes(group.Bytes)}";
            if (group.LimitReached)
                text += " · Scan limit reached";
            if (group.SkippedCount > 0)
                text += $" · {group.SkippedCount:N0} skipped";
            return new ScanDetail(MainWindow.CategoryName(group.Category), text);
        }).ToArray();
        var count = groups.Sum(group => group.FileCount);
        var state = groups.Any(group => group.BrowserRunning || group.LimitReached || group.SkippedCount != 0)
            ? ScanState.Partial : count > 0 ? ScanState.Attention : ScanState.Complete;
        var status = count > 0 ? $"{count:N0} files · {MainWindow.FormatBytes(groups.Sum(group => group.Bytes))}"
            : state == ScanState.Partial ? "Check incomplete" : "No files found";
        return new ScanReading(area, state, status, scope, details);
    }

    private static ScanReading Unavailable(ScanArea area, string message) =>
        new(area, ScanState.Unavailable, "Check unavailable", message, []);
}
