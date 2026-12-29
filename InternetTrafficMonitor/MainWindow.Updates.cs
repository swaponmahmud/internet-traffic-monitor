using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class MainWindow
{
    private static readonly Version InstalledVersion = typeof(MainWindow).Assembly.GetName().Version!;
    private readonly GitHubMeterUpdates _updates = new();
    private readonly CancellationTokenSource _updateLifetime = new();
    private MeterUpdate? _availableUpdate;
    private bool _checkingForUpdates;
    private bool _updateCheckCompleted;

    internal async Task CheckForUpdatesAtStartupAsync()
    {
        var cancellationToken = _updateLifetime.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken);
            if (!_updateCheckCompleted)
                await CheckForUpdatesAsync(notify: true, cancellationToken);

            // The network can take longer than the desktop to come up after sign-in.
            if (!_updateCheckCompleted)
            {
                await Task.Delay(TimeSpan.FromSeconds(45), cancellationToken);
                if (!_updateCheckCompleted)
                    await CheckForUpdatesAsync(notify: true, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(notify: false, _updateLifetime.Token);

    private async Task CheckForUpdatesAsync(bool notify, CancellationToken cancellationToken)
    {
        if (_checkingForUpdates || cancellationToken.IsCancellationRequested)
            return;

        _checkingForUpdates = true;
        CheckForUpdatesButton.IsEnabled = false;
        UpdateStatus.Text = "Checking GitHub for updates…";
        try
        {
            var update = await _updates.CheckAsync(InstalledVersion, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return;

            _updateCheckCompleted = true;
            _availableUpdate = update;
            DownloadUpdateButton.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
            UpdateStatus.Text = update is null
                ? "You have the latest version."
                : $"Version {update.Version} is available.";
            if (notify && update is not null)
                _taskbar?.Notify($"{MonitorProduct.Name} update", $"Version {update.Version} is available. Open About to download it.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException or System.IO.IOException)
        {
            if (!cancellationToken.IsCancellationRequested)
                UpdateStatus.Text = "Could not check GitHub for updates. Try again in a moment.";
        }
        finally
        {
            _checkingForUpdates = false;
            if (!cancellationToken.IsCancellationRequested)
                CheckForUpdatesButton.IsEnabled = true;
        }
    }

    private void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not { } update)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(update.InstallerUrl.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            UpdateStatus.Text = $"Opened the GitHub download for version {update.Version}.";
        }
        catch (Win32Exception)
        {
            UpdateStatus.Text = "Could not open the browser. Try Download update again.";
        }
    }
}
