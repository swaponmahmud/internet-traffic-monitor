using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace CloudCorePcCare;

public partial class ScanDetailsWindow
{
    private RegistryDetailRow[] registryRows = [];
    private string? backupDirectory;

    private void DisplayRegistryReading(ScanReading reading)
    {
        registryRows = reading.Details
            .Where(detail => !machineReview || detail.Registry?.Hive != RegistryHive.CurrentUser)
            .Select(detail => new RegistryDetailRow(detail, UpdateDeleteButton))
            .ToArray();
        DetailsGrid.ItemsSource = registryRows;
        var hasCandidates = registryRows.Any(row => row.CanDelete);
        RegistrySelectionColumn.Visibility = hasCandidates ? Visibility.Visible : Visibility.Collapsed;
        DeleteRegistryButton.Visibility = hasCandidates ? Visibility.Visible : Visibility.Collapsed;
        var needsAdminReview = !machineReview && registryRows.Any(row => row.Candidate?.Hive == RegistryHive.LocalMachine)
            && !RegistryAdminReview.IsElevated;
        OpenRegistryAdminButton.Visibility = needsAdminReview ? Visibility.Visible : Visibility.Collapsed;
        if (needsAdminReview)
            DetailNote.Text += " If Windows denies access to a machine-wide value, open Review as administrator.";
        UpdateDeleteButton();
    }

    private void UpdateDeleteButton() =>
        DeleteRegistryButton.IsEnabled = !busy && registryRows.Any(row => row.IsSelected && row.CanDelete);

    internal async Task RefreshRegistryAsync(IReadOnlyList<ScanDetail>? outcomes = null)
    {
        ScanReading reading;
        try
        {
            reading = await Task.Run(() => ReferenceAudit.ScanRegistry(CancellationToken.None, machineReview));
        }
        catch
        {
            reading = new ScanReading(ScanArea.RegistryEntries, ScanState.Unavailable, "Registry scan unavailable",
                machineReview ? "Reopen administrator review to scan again." : "Run Scan PC for a current Registry report.", []);
        }

        summaryRow.Reading = reading;
        if (IsLoaded)
            DisplayReading(outcomes is { Count: > 0 }
                ? reading with { Details = [.. outcomes, .. reading.Details] } : reading);
    }

    private async void DeleteRegistryEntries(object sender, RoutedEventArgs e)
    {
        if (busy || summaryRow.Area != ScanArea.RegistryEntries)
            return;
        var selected = registryRows.Where(row => row.IsSelected).Select(row => row.Candidate)
            .OfType<RegistryCandidate>()
            .Where(value => !machineReview || value.Hive == RegistryHive.LocalMachine).ToArray();
        if (selected.Length == 0)
            return;

        var answer = MessageBox.Show(this,
            $"Delete {selected.Length:N0} selected Registry values? The app will back up and recheck each value before deletion.",
            "Confirm Registry cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        ShowRegistryStatus("Rechecking entries and saving a backup before deletion…");
        try
        {
            var result = await Task.Run(() => RegistryCleanup.Delete(selected));
            if (result.BackupDirectory is { } saved)
            {
                backupDirectory = saved;
                OpenBackupButton.Visibility = Visibility.Visible;
            }

            var status = $"Deleted {result.DeletedCount:N0} values. Skipped {result.SkippedCount:N0}.";
            var skipped = result.Skips ?? [];
            var needsPermission = skipped.Any(skip => skip.Reason == RegistrySkipReason.AccessDenied &&
                skip.Candidate.Hive == RegistryHive.LocalMachine);
            if (needsPermission && !machineReview && !RegistryAdminReview.IsElevated)
                status += " Select Review as administrator for the machine-wide values that Windows denied.";
            if (result.BackupDirectory is not null)
                status += " See Restore.txt in the backup folder.";
            ShowRegistryStatus(status);
            await RefreshRegistryAsync(skipped.Select(SkipDetail).ToArray());
        }
        catch (Exception error)
        {
            ShowRegistryStatus($"Registry cleanup stopped. {error.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ReviewRegistryAsAdministrator(object sender, RoutedEventArgs e)
    {
        if (busy || machineReview || summaryRow.Area != ScanArea.RegistryEntries ||
            !registryRows.Any(row => row.Candidate?.Hive == RegistryHive.LocalMachine))
            return;

        SetBusy(true);
        try
        {
            using var review = RegistryAdminReview.Open();
            ShowRegistryStatus("Administrator review opened. It will scan and let you select machine-wide values again.");
            await review.WaitForExitAsync();
            await RefreshRegistryAsync();
            ShowRegistryStatus("Administrator review closed. Registry results refreshed.");
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            ShowRegistryStatus("Administrator approval was canceled.");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowRegistryStatus($"Could not open administrator review. {error.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static ScanDetail SkipDetail(RegistrySkip skip)
    {
        var reason = skip.Reason switch
        {
            RegistrySkipReason.AccessDenied => "Windows denied permission.",
            RegistrySkipReason.EntryMissing => "The value was already absent.",
            RegistrySkipReason.ValueChanged => "The value changed since the scan.",
            RegistrySkipReason.TargetNotMissing => "The executable exists or Windows could not confirm it is missing.",
            RegistrySkipReason.OutOfScope => "The value falls outside the supported cleanup scope.",
            RegistrySkipReason.Duplicate => "The value was already selected.",
            _ => "Windows could not read or update the value."
        };
        var value = skip.Candidate;
        var name = value.ValueName.Length == 0 ? "(Default)" : value.ValueName;
        return new ScanDetail($"Skipped · {name}", $"{value.Hive}\\{value.KeyPath}\n{reason}");
    }

    private void ShowRegistryStatus(string message)
    {
        RegistryActionStatus.Text = message;
        RegistryActionStatus.Visibility = Visibility.Visible;
    }

    private void OpenBackupFolder(object sender, RoutedEventArgs e)
    {
        if (backupDirectory is not { } path)
            return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Backup folder: {path}\n\n{error.Message}", ProductInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    internal sealed class RegistryDetailRow(ScanDetail detail, Action selectionChanged)
    {
        private bool isSelected;
        public string Name => detail.Name;
        public string Detail => detail.Detail;
        public RegistryCandidate? Candidate => detail.Registry;
        public bool CanDelete => Candidate is not null;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                isSelected = value && CanDelete;
                selectionChanged();
            }
        }
    }
}
