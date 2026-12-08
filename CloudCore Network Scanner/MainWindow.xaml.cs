using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CloudCoreNetworkScanner.Scanner;
using CloudCoreNetworkScanner.Updates;

namespace CloudCoreNetworkScanner;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ScanRow> _results = [];
    private readonly GitHubUpdateChecker _updates = new();
    private readonly CancellationTokenSource _windowLifetime = new();
    private readonly DispatcherTimer _resultsTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(100)
    };

    private ConcurrentQueue<ScanResult>? _pending;
    private ScanPlan? _activePlan;
    private CancellationTokenSource? _scanCancellation;
    private int _pingReplyCount;
    private Uri? _releasePage;

    public MainWindow()
    {
        InitializeComponent();
        Title = ProductInfo.Name;
        ProductTitle.Text = ProductInfo.Name;
        ResultsGrid.ItemsSource = _results;
        _resultsTimer.Tick += (_, _) => PublishResults();
        Loaded += (_, _) => TargetsInput.Focus();
        ContentRendered += CheckForUpdatesOnLaunch;
    }

    private async void CheckForUpdatesOnLaunch(object? sender, EventArgs e)
    {
        ContentRendered -= CheckForUpdatesOnLaunch;
        await RefreshUpdateAsync(showStatus: false);
    }

    private async void CheckForUpdates(object sender, RoutedEventArgs e) => await RefreshUpdateAsync(showStatus: true);

    private async Task RefreshUpdateAsync(bool showStatus)
    {
        if (!CheckUpdatesButton.IsEnabled)
        {
            return;
        }

        var cancellationToken = _windowLifetime.Token;
        CheckUpdatesButton.IsEnabled = false;
        if (showStatus)
        {
            ShowUpdateMessage("Checking GitHub for updates…");
        }

        try
        {
            var update = await _updates.CheckAsync(ProductInfo.Version, cancellationToken);
            if (update is not null)
            {
                ShowUpdateMessage($"Version {update.Version.ToString(3)} is available.", update.ReleasePage);
            }
            else if (showStatus)
            {
                ShowUpdateMessage("You have the latest version.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            if (showStatus)
            {
                ShowUpdateMessage("Could not check GitHub for updates. Try again later.");
            }
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                CheckUpdatesButton.IsEnabled = true;
            }
        }
    }

    private void ShowUpdateMessage(string message, Uri? releasePage = null)
    {
        _releasePage = releasePage;
        UpdateMessage.Text = message;
        ReleaseButton.Visibility = releasePage is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void OpenRelease(object sender, RoutedEventArgs e)
    {
        if (_releasePage is not { } page)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowUpdateMessage("Could not open the GitHub release in the default browser.", page);
        }
    }

    private async void StartScan(object sender, RoutedEventArgs e)
    {
        if (_scanCancellation is not null || sender is not Button { Tag: ScanMode mode })
        {
            return;
        }

        ValidationMessage.Visibility = Visibility.Collapsed;
        if (!int.TryParse(TimeoutInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var timeout))
        {
            ShowMessage("Enter the timeout as a whole number of milliseconds.");
            TimeoutInput.Focus();
            return;
        }

        ScanPlan plan;
        try
        {
            plan = ScanPlan.Create(TargetsInput.Text, PortsInput.Text, mode, timeout);
        }
        catch (ArgumentException ex)
        {
            ShowMessage(ex.Message);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        var pending = new ConcurrentQueue<ScanResult>();
        _scanCancellation = cancellation;
        _activePlan = plan;
        _pending = pending;
        _results.Clear();
        _pingReplyCount = 0;
        PingColumn.Visibility = mode == ScanMode.Tcp ? Visibility.Collapsed : Visibility.Visible;
        OpenPortsColumn.Visibility = mode == ScanMode.Ping ? Visibility.Collapsed : Visibility.Visible;
        ResultsTitle.Text = mode switch
        {
            ScanMode.Ping => "IP scan results",
            ScanMode.Tcp => "TCP scan results",
            _ => "IP and TCP scan results"
        };
        EmptyResults.Text = "Waiting for the first result…";
        EmptyResults.Visibility = Visibility.Visible;
        ScanProgress.Value = 0;
        ScanProgress.Maximum = plan.TargetCount;
        InputsPanel.IsEnabled = false;
        ScanActions.IsEnabled = false;
        CancelButton.IsEnabled = true;
        UpdateScanStatus(plan, "Scanning");
        _resultsTimer.Start();

        var outcome = "Completed";
        try
        {
            await NetworkScanner.RunAsync(plan, pending.Enqueue, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                outcome = "Canceled";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            outcome = "Canceled";
        }
        catch (Exception ex)
        {
            outcome = "Scan failed";
            ShowMessage(ex.GetBaseException().Message);
        }
        finally
        {
            _resultsTimer.Stop();
            PublishResults();
            UpdateScanStatus(plan, outcome);
            EmptyResults.Text = "No scan results.";
            _pending = null;
            _activePlan = null;
            _scanCancellation = null;
            InputsPanel.IsEnabled = true;
            ScanActions.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void PublishResults()
    {
        if (_pending is not { } pending || _activePlan is not { } plan)
        {
            return;
        }

        while (pending.TryDequeue(out var result))
        {
            _results.Add(new ScanRow(result));
            if (result.PingSucceeded == true)
            {
                _pingReplyCount++;
            }
        }

        if (_results.Count > 0)
        {
            EmptyResults.Visibility = Visibility.Collapsed;
        }

        ScanProgress.Value = _results.Count;
        var status = _scanCancellation?.IsCancellationRequested == true ? "Canceling" : "Scanning";
        UpdateScanStatus(plan, status);
    }

    private void UpdateScanStatus(ScanPlan plan, string status)
    {
        var progress = $"{status} · {_results.Count:N0} / {plan.TargetCount:N0} addresses";
        ScanStatus.Text = plan.Mode == ScanMode.Tcp ? progress : $"{progress} · {_pingReplyCount:N0} replied";
    }

    private void CancelScan(object sender, RoutedEventArgs e)
    {
        _scanCancellation?.Cancel();
        CancelButton.IsEnabled = false;
        PublishResults();
    }

    private void ShowAbout(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    private void ShowMessage(string message)
    {
        ValidationMessage.Text = message;
        ValidationMessage.Visibility = Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
        _windowLifetime.Cancel();
        _windowLifetime.Dispose();
        _resultsTimer.Stop();
        _scanCancellation?.Cancel();
        base.OnClosed(e);
    }

    private sealed class ScanRow(ScanResult result)
    {
        public string Address { get; } = result.Address;

        public uint AddressSortKey { get; } = BinaryPrimitives.ReadUInt32BigEndian(
            IPAddress.Parse(result.Address).GetAddressBytes());

        public string PingStatus { get; } = result.PingSucceeded switch
        {
            true => $"Reply · {result.PingMilliseconds.GetValueOrDefault()} ms",
            false => "No reply",
            null => "Not checked"
        };

        public string OpenPorts { get; } = result.OpenPorts.Count == 0 ? "None detected" : string.Join(", ", result.OpenPorts);
    }
}
