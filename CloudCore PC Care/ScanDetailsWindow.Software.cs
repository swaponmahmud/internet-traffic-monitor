using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace CloudCorePcCare;

public partial class ScanDetailsWindow
{
    private SoftwareDetailRow[] softwareRows = [];
    private CancellationTokenSource? stopSoftwareUpdates;

    private void DisplaySoftwareReading(ScanReading reading, IReadOnlyList<SoftwareDetailRow>? outcomes = null)
    {
        softwareRows = reading.Details.Select(detail => new SoftwareDetailRow(detail, UpdateSoftwareButtonState)).ToArray();
        DetailsGrid.ItemsSource = outcomes is { Count: > 0 } ? outcomes.Concat(softwareRows).ToArray() : softwareRows;
        DetailsGrid.Visibility = DetailsGrid.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var count = softwareRows.Count(row => row.CanUpdate);
        SoftwareSelectionColumn.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SoftwareStatusColumn.Visibility = Visibility.Visible;
        UpdateSoftwareButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAllSoftwareButton.Visibility = UpdateSoftwareButton.Visibility;
        UpdateAllSoftwareButton.Content = $"Update _all ({count:N0})";
        UpdateSoftwareButtonState();
    }

    private void UpdateSoftwareButtonState()
    {
        UpdateSoftwareButton.IsEnabled = !busy && softwareRows.Any(row => row.IsSelected && row.CanUpdate);
        UpdateAllSoftwareButton.IsEnabled = !busy && softwareRows.Any(row => row.CanUpdate);
    }

    internal SoftwareDetailRow[] SoftwareSelection(bool includeAll) => DetailsGrid.Items.OfType<SoftwareDetailRow>()
        .Where(row => row.CanUpdate && (includeAll || row.IsSelected)).ToArray();

    private async void UpdateSelectedSoftware(object sender, RoutedEventArgs e) =>
        await RunSoftwareSelectionAsync(includeAll: false);

    private async void UpdateAllSoftware(object sender, RoutedEventArgs e) =>
        await RunSoftwareSelectionAsync(includeAll: true);

    private async Task RunSoftwareSelectionAsync(bool includeAll)
    {
        if (busy || machineReview || summaryRow.Area != ScanArea.OutdatedSoftware)
            return;

        var selected = SoftwareSelection(includeAll);
        if (selected.Length == 0)
            return;
        if (selected.Select(row => row.Offer!.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length)
        {
            ShowSoftwareStatus("Choose only one reviewed offer per app.");
            return;
        }

        var preview = selected.Take(8).Select(row => $"{row.Name} · {row.Offer!.InstalledVersion} → {row.Offer!.AvailableVersion}");
        var remaining = selected.Length > 8 ? $"\n…and {selected.Length - 8:N0} more apps from this list." : string.Empty;
        var answer = MessageBox.Show(this,
            $"Update {selected.Length:N0} apps through Microsoft WinGet? Updates run one at a time. Some installers may ask for approval.\n\n{string.Join("\n", preview)}{remaining}",
            "Confirm software updates", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        using var stopping = new CancellationTokenSource();
        stopSoftwareUpdates = stopping;
        SetBusy(true);
        foreach (var row in selected)
            row.QueueStatus = "Queued";
        ShowSoftwareStatus($"{selected.Length:N0} apps in the update queue.");
        StopUpdatesButton.Visibility = Visibility.Visible;
        StopUpdatesButton.IsEnabled = true;

        var results = new SoftwareQueueEvent?[selected.Length];
        var progress = new Progress<SoftwareQueueEvent>(update => DisplayQueueEvent(selected, results, update));
        string? queueError = null;
        try
        {
            var items = selected.Select(row => new SoftwareQueueItem(row.Name, row.Offer!)).ToArray();
            await SoftwareUpdateQueue.RunAsync(items, UpdateAudit.UpgradeAsync, progress, stopping.Token);
            // Process the final WPF progress event even if the queue's last task completed synchronously.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        catch (Exception error)
        {
            queueError = $"The update queue stopped. {error.Message}";
        }
        finally
        {
            stopSoftwareUpdates = null;
            StopUpdatesButton.Visibility = Visibility.Collapsed;
            SoftwareProgressPanel.Visibility = Visibility.Collapsed;
            try
            {
                var outcomes = selected.Select((row, index) => CreateOutcome(row, results[index])).ToArray();
                ShowSoftwareStatus("Refreshing software offers…");
                ScanReading reading;
                try
                {
                    reading = await UpdateAudit.ScanSoftwareAsync(CancellationToken.None);
                }
                catch
                {
                    reading = new(ScanArea.OutdatedSoftware, ScanState.Unavailable, "Scan to refresh",
                        "Run Scan PC for current software offers.", []);
                }
                summaryRow.Reading = reading;
                DisplaySoftwareReading(reading, outcomes);

                var completed = results.Count(result => result is { Stage: SoftwareQueueStage.Finished, Result.Succeeded: true });
                var notStarted = results.Count(result => result?.Stage != SoftwareQueueStage.Finished);
                var status = $"Updated {completed:N0} of {selected.Length:N0} apps.";
                if (notStarted > 0)
                    status += $" {notStarted:N0} not started.";
                var failed = selected.Length - completed - notStarted;
                if (failed > 0)
                    status += $" {failed:N0} did not complete.";
                ShowSoftwareStatus(queueError is null ? status : $"{queueError} {status}");
            }
            finally
            {
                SetBusy(false);
            }
        }
    }

    private void DisplayQueueEvent(SoftwareDetailRow[] selected, SoftwareQueueEvent?[] results, SoftwareQueueEvent update)
    {
        var row = selected[update.Index];
        switch (update.Stage)
        {
            case SoftwareQueueStage.Queued:
                row.QueueStatus = "Queued";
                break;
            case SoftwareQueueStage.Running:
                var progress = update.Progress ?? new SoftwareUpdateProgress(SoftwareUpdateStage.Checking);
                row.QueueStatus = FormatSoftwareStage(progress);
                ShowCurrentSoftwareProgress($"{update.Index + 1:N0} of {selected.Length:N0} · {row.Name}", progress);
                if (DetailsGrid.SelectedItem != row)
                {
                    DetailsGrid.SelectedItem = row;
                    DetailsGrid.ScrollIntoView(row);
                }
                break;
            case SoftwareQueueStage.Finished:
            case SoftwareQueueStage.Skipped:
                results[update.Index] = update;
                row.QueueStatus = OutcomeStatus(update);
                break;
        }
    }

    internal void ShowCurrentSoftwareProgress(string name, SoftwareUpdateProgress progress)
    {
        SoftwareProgressPanel.Visibility = Visibility.Visible;
        SoftwareCurrentItem.Text = name;
        SoftwareProgressDetail.Text = FormatSoftwareStage(progress) +
            (string.IsNullOrWhiteSpace(progress.Detail) ? string.Empty : $" · {progress.Detail}");
        var percent = DownloadPercent(progress);
        SoftwareProgressBar.IsIndeterminate = percent is null;
        SoftwareProgressBar.Value = percent ?? 0;
    }

    private static string FormatSoftwareStage(SoftwareUpdateProgress progress) => progress.Stage switch
    {
        SoftwareUpdateStage.Checking => "Checking the selected version…",
        SoftwareUpdateStage.Starting => "Starting WinGet…",
        SoftwareUpdateStage.Downloading => DownloadPercent(progress) is { } percent
            ? $"Downloading · {percent:0.#}%" : "Downloading…",
        SoftwareUpdateStage.Verifying => "Download verified · preparing installation…",
        SoftwareUpdateStage.Installing => "Installing…",
        _ => "Waiting for WinGet…"
    };

    private static double? DownloadPercent(SoftwareUpdateProgress progress) =>
        progress.Stage == SoftwareUpdateStage.Downloading && progress.Percent is { } percent &&
        double.IsFinite(percent) && percent is >= 0 and <= 100 ? percent : null;

    private static SoftwareDetailRow CreateOutcome(SoftwareDetailRow row, SoftwareQueueEvent? update)
    {
        var finding = $"{row.Offer!.InstalledVersion} → {row.Offer.AvailableVersion}\n" +
            (update?.Result?.Message ?? "This update did not start.");
        return new SoftwareDetailRow(new ScanDetail(row.Name, finding), () => { }, OutcomeStatus(update));
    }

    private static string OutcomeStatus(SoftwareQueueEvent? update) => update switch
    {
        { Stage: SoftwareQueueStage.Finished, Result.RestartRequired: true } => "Restart required",
        { Stage: SoftwareQueueStage.Finished, Result.Succeeded: true } => "Updated",
        { Stage: SoftwareQueueStage.Finished } => "Did not complete",
        _ => "Not started"
    };

    private void StopSoftwareUpdates(object sender, RoutedEventArgs e)
    {
        stopSoftwareUpdates?.Cancel();
        StopUpdatesButton.IsEnabled = false;
        ShowSoftwareStatus("Stop requested. The next update will wait. An installer already started can finish.");
    }

    private void ShowSoftwareStatus(string message)
    {
        SoftwareActionStatus.Text = message;
        SoftwareActionStatus.Visibility = Visibility.Visible;
    }

    internal sealed class SoftwareDetailRow(ScanDetail detail, Action selectionChanged, string? initialStatus = null)
        : INotifyPropertyChanged
    {
        private bool isSelected;
        private string queueStatus = initialStatus ?? (detail.Software is null ? "Report only" : "Available");

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name => detail.Name;
        public string Detail => detail.Detail;
        public SoftwareOffer? Offer => detail.Software;
        public bool CanUpdate => Offer is not null;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                var selected = value && CanUpdate;
                if (isSelected == selected)
                    return;
                isSelected = selected;
                Notify();
                selectionChanged();
            }
        }

        public string QueueStatus
        {
            get => queueStatus;
            set
            {
                if (queueStatus == value)
                    return;
                queueStatus = value;
                Notify();
            }
        }

        private void Notify([CallerMemberName] string property = "") =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
