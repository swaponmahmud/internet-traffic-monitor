using System.IO;
using System.Windows;
using CloudCorePcCare;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--verify-packaged-icons", .. var executables] && executables.Length > 0)
        {
            foreach (var executable in executables)
                BrandingChecks.ValidateExecutable(executable);
            return;
        }
        if (args.Length != 0)
            throw new ArgumentException("Use --verify-packaged-icons with executable paths or run without arguments.");

        BrandingChecks.ValidateExecutable(Path.Combine(AppContext.BaseDirectory, "CloudCorePcCare.exe"));
        CleanupChecks.Run();
        Console.WriteLine("PASS: cleanup scan and deletion fixtures.");
        ReferenceAuditChecks.Run();
        RegistryCleanupChecks.Run();
        SecurityAuditChecks.Run();
        UpdateAuditChecks.Run();
        SoftwareUpdateQueueChecks.RunAsync().GetAwaiter().GetResult();

        var inventory = WindowsTools.ReadStartupEntries();
        if (inventory.Entries.Any(entry => string.IsNullOrWhiteSpace(entry.Name)))
            throw new InvalidOperationException("A startup entry has no name.");
        Console.WriteLine($"PASS: Windows startup inventory ({inventory.Entries.Count} entries).");

        var registryReport = ReferenceAudit.ScanRegistry(CancellationToken.None);
        if (registryReport.Area != ScanArea.RegistryEntries ||
            registryReport.Details.Any(detail => detail.Registry is { } value && !RegistryCleanup.IsEligible(value)))
            throw new InvalidOperationException("The read-only registry scan exposed an ineligible cleanup candidate.");
        Console.WriteLine("PASS: live Windows registry scan exposes only eligible cleanup candidates.");

        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var main = new MainWindow();
        main.Show();
        try
        {
            var rows = ((IEnumerable<SummaryRow>)main.SummaryRows.ItemsSource).ToArray();
            if (rows.Length != 9 || rows.Select(row => row.Area).Distinct().Count() != 9 ||
                rows.Where(row => row.CanClean).Select(row => row.Area).SequenceEqual(
                    [ScanArea.PrivacyTraces, ScanArea.JunkFiles, ScanArea.InvalidShortcuts]) == false)
                throw new InvalidOperationException("The Summary does not expose all nine checks with the correct cleanup options.");
            var registry = rows.Single(row => row.Area == ScanArea.RegistryEntries);
            const string target = @"C:\PcCareFixture\Sample.exe";
            var candidate = new RegistryCandidate(RegistryHive.CurrentUser, RegistryView.Registry64,
                @"Software\Microsoft\Windows\CurrentVersion\Run", "Fixture", target, RegistryValueKind.String, target);
            var machineCandidate = candidate with { Hive = RegistryHive.LocalMachine, ValueName = "Machine fixture" };
            registry.Reading = new(ScanArea.RegistryEntries, ScanState.Attention, "3 potential stale references",
                "Choose values to back up and delete.",
                [new("Fixture", target, candidate), new("Report-only fixture", target), new("Machine fixture", target, machineCandidate)]);
            var details = new ScanDetailsWindow(registry) { Owner = main };
            details.Show();
            try
            {
                details.UpdateLayout();
                if (!details.DetailTitle.IsVisible || details.DetailTitle.Text != "Registry entries" ||
                    details.OpenSettingsButton.IsVisible || details.DetailsGrid.Items.Count != 3 ||
                    !details.DeleteRegistryButton.IsVisible || details.DeleteRegistryButton.IsEnabled ||
                    details.RegistrySelectionColumn.Visibility != Visibility.Visible ||
                    details.OpenRegistryAdminButton.IsVisible == RegistryAdminReview.IsElevated)
                    throw new InvalidOperationException("The Registry report did not render correctly.");

                var cleanupRows = details.DetailsGrid.Items.Cast<ScanDetailsWindow.RegistryDetailRow>().ToArray();
                cleanupRows[1].IsSelected = true;
                if (cleanupRows[1].IsSelected || details.DeleteRegistryButton.IsEnabled)
                    throw new InvalidOperationException("A report-only Registry row must be excluded from cleanup.");
                cleanupRows[0].IsSelected = true;
                if (!details.DeleteRegistryButton.IsEnabled)
                    throw new InvalidOperationException("Selecting an eligible Registry value must enable its Delete option.");
            }
            finally
            {
                details.Close();
            }
            Console.WriteLine("PASS: nine Summary rows, displayed Registry selection, and explicit enablement of Delete.");

            var machineDetails = new ScanDetailsWindow(registry, machineReview: true) { Owner = main };
            machineDetails.Show();
            try
            {
                machineDetails.UpdateLayout();
                if (machineDetails.OpenRegistryAdminButton.IsVisible ||
                    machineDetails.DetailsGrid.Items.Cast<ScanDetailsWindow.RegistryDetailRow>()
                        .Any(item => item.Candidate?.Hive == RegistryHive.CurrentUser && item.CanDelete))
                    throw new InvalidOperationException("The machine Registry review must exclude per-user deletion and repeated elevation.");
            }
            finally
            {
                machineDetails.Close();
            }
            Console.WriteLine("PASS: machine Registry review isolates elevated cleanup from per-user entries.");

            CheckSoftwareUpdateDetails(main, rows.Single(row => row.Area == ScanArea.OutdatedSoftware));

            var about = new AboutWindow { Owner = main };
            about.Show();
            try
            {
                about.UpdateLayout();
                PublisherChecks.Validate(about, Path.Combine(AppContext.BaseDirectory, "CloudCorePcCare.exe"));
                BrandingChecks.ValidateWindowIcons(main, about);
                Console.WriteLine($"PASS: rendered About and app metadata ({ProductInfo.PublisherLabel}).");
            }
            finally
            {
                about.Close();
            }
        }
        finally
        {
            main.Close();
            app.Shutdown();
        }
    }

    private static void CheckSoftwareUpdateDetails(Window owner, SummaryRow row)
    {
        var offer = new SoftwareOffer("Fixture.DesktopApp", "1.0.0", "1.1.0");
        var second = new SoftwareOffer("Fixture.SecondApp", "2.0.0", "2.1.0");
        row.Reading = new(ScanArea.OutdatedSoftware, ScanState.Attention, "3 offers found",
            "Only matched WinGet offers can be updated here.",
            [new("Fixture desktop app", "WinGet · Fixture.DesktopApp · 1.0.0 → 1.1.0", Software: offer),
             new("Windows-managed fixture", "Windows Update cache"),
             new("Second fixture app", "WinGet · Fixture.SecondApp · 2.0.0 → 2.1.0", Software: second)]);
        var details = new ScanDetailsWindow(row) { Owner = owner };
        details.Show();
        try
        {
            details.UpdateLayout();
            if (!details.DetailTitle.IsVisible || details.DetailTitle.Text != "Outdated software" ||
                details.OpenSettingsButton.IsVisible || details.DetailsGrid.Items.Count != 3 ||
                !details.UpdateSoftwareButton.IsVisible || details.UpdateSoftwareButton.IsEnabled ||
                !details.UpdateAllSoftwareButton.IsVisible || !details.UpdateAllSoftwareButton.IsEnabled ||
                details.SoftwareSelectionColumn.Visibility != Visibility.Visible ||
                details.SoftwareStatusColumn.Visibility != Visibility.Visible)
                throw new InvalidOperationException("The in-app software update controls did not render correctly.");

            var updateRows = details.DetailsGrid.Items.Cast<ScanDetailsWindow.SoftwareDetailRow>().ToArray();
            updateRows[1].IsSelected = true;
            if (updateRows[1].IsSelected || details.UpdateSoftwareButton.IsEnabled)
                throw new InvalidOperationException("A Windows-managed report-only offer must be excluded from in-app updates.");
            updateRows[0].IsSelected = true;
            if (!details.UpdateSoftwareButton.IsEnabled ||
                !details.SoftwareSelection(includeAll: false).Select(item => item.Offer).SequenceEqual([offer]) ||
                !details.SoftwareSelection(includeAll: true).Select(item => item.Offer).SequenceEqual([offer, second]))
                throw new InvalidOperationException("Selecting an eligible WinGet offer must enable Update.");
            updateRows[0].IsSelected = false;
            if (details.UpdateSoftwareButton.IsEnabled)
                throw new InvalidOperationException("Clearing the selection must disable Update.");

            details.ShowCurrentSoftwareProgress("1 of 2 · Fixture desktop app", new(SoftwareUpdateStage.Downloading));
            if (!details.SoftwareProgressPanel.IsVisible || !details.SoftwareProgressBar.IsIndeterminate ||
                !details.SoftwareProgressDetail.Text.Contains("Downloading", StringComparison.Ordinal))
                throw new InvalidOperationException("The update UI must visibly show a download when the size is unavailable.");
            details.ShowCurrentSoftwareProgress("1 of 2 · Fixture desktop app",
                new(SoftwareUpdateStage.Downloading, 37, "37 MiB / 100 MiB"));
            if (details.SoftwareProgressBar.IsIndeterminate || details.SoftwareProgressBar.Value != 37 ||
                !details.SoftwareProgressDetail.Text.Contains("37%", StringComparison.Ordinal))
                throw new InvalidOperationException("The update UI must display actual download progress when available.");
            details.ShowCurrentSoftwareProgress("1 of 2 · Fixture desktop app", new(SoftwareUpdateStage.Installing));
            if (!details.SoftwareProgressBar.IsIndeterminate ||
                !details.SoftwareProgressDetail.Text.Contains("Installing", StringComparison.Ordinal))
                throw new InvalidOperationException("The update UI must distinguish installation from completed download.");
        }
        finally
        {
            details.Close();
        }
        Console.WriteLine("PASS: Update all and selected exclude report-only rows; download progress and install status render.");
    }
}
