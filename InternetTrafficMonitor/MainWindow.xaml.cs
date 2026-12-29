using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly AdapterTrafficMeter _adapterMeter = new();
    private readonly UsageHistoryStore _historyStore;
    private AdapterCounterSample? _latestCounters;
    private AdapterCounterSample? _lastSavedCounters;
    private long? _historyWriteStarted;
    private bool _writingHistory;
    private TaskbarMeter? _taskbar;
    private WindowState _restoreState = WindowState.Normal;
    private EtwTrafficMonitor? _ipMonitor;
    private Func<Task<CaptureServiceReport>>? _readCaptureService;
    private bool _updatingTraffic;
    private TrafficSnapshot? _lastTraffic;
    private Dictionary<string, NetworkApplication> _apps = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, OutboundBlockRule> _rules = new(StringComparer.OrdinalIgnoreCase);
    private ApplicationRow[] _rows = [];
    private IReadOnlyList<NetworkEndpoint> _shownEndpoints = [];
    private bool _ready, _reading, _changingRule, _rulesAvailable, _updatingRows;
    private long _firewallReadVersion;
    private FirewallWriteResult _blockAvailability;
    private bool _closed, _started, _exiting;

    public MainWindow(bool openTraffic = false) : this(openTraffic, null)
    {
    }

    internal MainWindow(bool openTraffic, Func<TaskbarSlot?>? findTaskbarSlot, UsageHistoryStore? historyStore = null,
        Func<Task<CaptureServiceReport>>? readCaptureService = null)
    {
        _historyStore = historyStore ?? UsageHistoryStore.OpenDefault(TimeZoneInfo.Local);
        InitializeComponent();
        InstalledVersionText.Text = $"Version {InstalledVersion.ToString(3)}";
        _ready = true;
        if (openTraffic)
            Views.SelectedIndex = 1;
        Loaded += async (_, _) => await StartMonitoringAsync(findTaskbarSlot, readCaptureService, startInTray: false);
        _timer.Tick += async (_, _) =>
        {
            await UpdateTrafficAsync();
            if (WebsiteActivityGrid.IsVisible || AdultFilterBlocksGrid.IsVisible)
                await RefreshWebsiteActivityAsync();
            PollWebsiteSchedule();
            await RefreshAppUsageAsync();
            if (IsVisible && LiveToggle.IsChecked == true && !_changingRule)
                await RefreshAsync(includeRules: false);
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                if (_taskbar is not null && !_exiting)
                    Hide();
            }
            else
            {
                _restoreState = WindowState;
            }
        };
        Closing += (_, args) =>
        {
            if (_taskbar is null || _exiting)
                return;

            args.Cancel = true;
            Hide();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _updateLifetime.Cancel();
            _updateLifetime.Dispose();
            _timer.Stop();
            FlushUsageHistory();
            _ipMonitor?.Dispose();
            _taskbar?.Dispose();
        };
    }

    internal Task StartInTrayAsync() => StartMonitoringAsync(null, null, startInTray: true);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (WindowBackdrop.TryApply(PresentationSource.FromVisual(this) as HwndSource, WindowBackdrop.Material.Mica))
            Background = Brushes.Transparent;
    }

    private void GlassMenu_Opened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: Border surface } &&
            WindowBackdrop.TryApply(PresentationSource.FromVisual(surface) as HwndSource, WindowBackdrop.Material.Acrylic))
            surface.Background = (Brush)FindResource("GlassMenuTint");
    }

    private async Task StartMonitoringAsync(Func<TaskbarSlot?>? findTaskbarSlot,
        Func<Task<CaptureServiceReport>>? readCaptureService, bool startInTray)
    {
        if (_started)
            return;

        _started = true;
        InitializeExtendedTools();
        try
        {
            _taskbar = new TaskbarMeter(ShowDashboard, ExitMonitor, findTaskbarSlot);
            TaskbarStatus.Text = _taskbar.PlacementStatus;
#if !MICROSOFT_STORE
            _taskbar.PlacementChanged += status => TaskbarStatus.Text = status;
#endif
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                             or System.Runtime.InteropServices.ExternalException)
        {
            TaskbarStatus.Text = "Taskbar meter unavailable";
            TaskbarStatus.ToolTip = exception.Message;
            if (startInTray)
                Show();
        }

        _readCaptureService = readCaptureService;
        if (_readCaptureService is null && CaptureServiceClient.IsInstalled())
            _readCaptureService = CaptureServiceClient.ReadAsync;
        if (_readCaptureService is not null)
        {
            EnableTrafficButton.Visibility = Visibility.Collapsed;
            TrafficStatus.Text = "Connecting to the Windows capture service…";
        }
        else
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                EnableTrafficButton.Visibility = Visibility.Collapsed;
                _ipMonitor = new EtwTrafficMonitor();
            }
        }

        await UpdateTrafficAsync();
        await RefreshAsync(includeRules: true);
        if (!_closed)
            _timer.Start();
    }

    internal void ShowDashboard()
    {
        if (_closed)
            return;
        if (!IsVisible)
            Show();
        WindowState = _restoreState;
        Activate();
        if (LiveToggle.IsChecked == true)
            _ = RefreshAsync(includeRules: false);
    }

    internal void ExitMonitor()
    {
        _exiting = true;
        Close();
    }

    private async Task UpdateTrafficAsync()
    {
        if (_closed || _updatingTraffic)
            return;

        _updatingTraffic = true;
        try
        {
            var report = _readCaptureService is null ? null : await _readCaptureService();
            if (!_closed)
                UpdateTraffic(report);
        }
        finally
        {
            _updatingTraffic = false;
        }
    }

    private void UpdateTraffic(CaptureServiceReport? report)
    {
        TrafficRates? adapterRates = null;
        bool adaptersUnavailable = false;
        try
        {
            var reading = _adapterMeter.Sample();
            adapterRates = reading.Rates;
            TrackUsage(reading.Counters);
        }
        catch (NetworkInformationException)
        {
            adaptersUnavailable = true;
        }

        TrafficRates? rates = null;
        string trafficBasis;
        var snapshot = report is not null ? report.Snapshot
            : _ipMonitor is { Running: true, Error: null } monitor ? monitor.Sample() : null;
        OnApplicationTraffic(snapshot?.Applications);
        if (snapshot is not null)
        {
            _lastTraffic = snapshot;
            rates = snapshot.PublicRate;
            trafficBasis = "Internet estimate from public IP traffic";
            string captureStatus = snapshot.Peers.Count == 0
                ? "Waiting for Windows TCP and UDP traffic."
                : "IPv4 and IPv6 · since capture started · VPNs and proxies may affect totals.";
            TrafficStatus.Text = report is null ? captureStatus : $"Windows service · {captureStatus}";
            if (snapshot.PeerLimitReached)
                TrafficStatus.Text += " The 4,096-address table is full.";
            ApplyTrafficFilters();
        }
        else
        {
            trafficBasis = adaptersUnavailable ? "Windows network adapter statistics are unavailable."
                : "Network adapter traffic including LAN";
            if (report is not null)
                TrafficStatus.Text = report.Status;
            else if (_ipMonitor is not null)
            {
                TrafficStatus.Text = _ipMonitor.Error is { } error
                    ? $"Windows IP capture unavailable: {error}"
                    : "Starting Windows IP traffic capture…";
            }

            if (_lastTraffic is not null)
            {
                _lastTraffic = null;
                ApplyTrafficFilters();
            }

            rates = adapterRates;
        }

        ShowTrafficRates(rates);
        TrafficCards.ToolTip = trafficBasis;
        _taskbar?.Update(rates, trafficBasis);
    }

    internal void ShowTrafficRates(TrafficRates? rates)
    {
        DownloadRate.Text = TrafficRateDisplay.Format(rates?.DownloadMbps);
        UploadRate.Text = TrafficRateDisplay.Format(rates?.UploadMbps);
        TotalRate.Text = TrafficRateDisplay.Format(rates?.TotalMbps);
    }

    private void TrackUsage(AdapterCounterSample sample)
    {
        _latestCounters = sample;
        if (_writingHistory || (_historyWriteStarted is long last &&
            Stopwatch.GetElapsedTime(last) < TimeSpan.FromSeconds(10)))
            return;

        _writingHistory = true;
        _historyWriteStarted = Stopwatch.GetTimestamp();
        _ = RecordUsageAsync(sample);
    }

    private async Task RecordUsageAsync(AdapterCounterSample sample)
    {
        try
        {
            var summary = await Task.Run(() => _historyStore.Record(sample));
            if (_closed)
                return;

            _lastSavedCounters = sample;
            HistoryStatus.Text = $"Recording since {summary.Since:dd MMM yyyy}";
            HistoryStatus.ToolTip = null;
            UsageGrid.ItemsSource = summary.Periods.Select(period => new UsageRow(period.Name,
                period.Start == period.End ? $"{period.Start:dd MMM yyyy}" : $"{period.Start:dd MMM yyyy} – {period.End:dd MMM yyyy}",
                FormatBytes(period.Bytes.Download), FormatBytes(period.Bytes.Upload),
                FormatBytes(period.Bytes.Download + period.Bytes.Upload))).ToArray();
            await RefreshBudgetAsync();
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            if (!_closed)
            {
                HistoryStatus.Text = "Unable to save usage history. Retrying…";
                HistoryStatus.ToolTip = exception.Message;
            }
        }
        finally
        {
            _writingHistory = false;
        }
    }

    private void FlushUsageHistory()
    {
        if (_latestCounters is not { } sample || ReferenceEquals(sample, _lastSavedCounters))
            return;

        try
        {
            _historyStore.Record(sample);
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(exception.Message);
        }
    }

    private void DeveloperLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            AboutStatus.Text = "";
        }
        catch (Win32Exception)
        {
            AboutStatus.Text = "Windows could not open the developer website.";
        }
    }

    private void IpSearch_Changed(object sender, TextChangedEventArgs e) => ApplyTrafficFilters();
    private void IpScope_Changed(object sender, SelectionChangedEventArgs e) => ApplyTrafficFilters();

    private void ApplyTrafficFilters()
    {
        if (!_ready)
            return;

        string query = IpSearchBox.Text.Trim();
        string? selected = (TrafficGrid.SelectedItem as TrafficRow)?.Address;
        var rows = (_lastTraffic?.Peers ?? [])
            .Where(peer => IpScope.SelectedIndex switch
            {
                1 => peer.IsPublic,
                2 => !peer.IsPublic,
                _ => true
            })
            .Select(peer => (Address: peer.Address.ToString(), Peer: peer))
            .Where(entry => entry.Address.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.Peer.Rate.TotalMbps)
            .ThenByDescending(entry => entry.Peer.SinceStart.Download + entry.Peer.SinceStart.Upload)
            .ThenBy(entry => entry.Address, StringComparer.Ordinal)
            .Select(entry => new TrafficRow(entry.Address, entry.Peer.IsPublic ? "Public" : "Local / other",
                entry.Peer.Rate.DownloadMbps, entry.Peer.Rate.UploadMbps,
                FormatBytes(entry.Peer.SinceStart.Download), FormatBytes(entry.Peer.SinceStart.Upload)))
            .ToArray();
        TrafficGrid.ItemsSource = rows;
        if (selected is not null)
            TrafficGrid.SelectedItem = rows.FirstOrDefault(row => row.Address == selected);
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_000_000_000_000 => $"{bytes / 1_000_000_000_000d:0.00} TB",
        >= 1_000_000_000 => $"{bytes / 1_000_000_000d:0.00} GB",
        >= 1_000_000 => $"{bytes / 1_000_000d:0.00} MB",
        >= 1_000 => $"{bytes / 1_000d:0.00} KB",
        _ => $"{bytes} B"
    };

    private void EnableTraffic_Click(object sender, RoutedEventArgs e)
    {
        if (Environment.ProcessPath is not { } executable)
        {
            StatusText.Text = "The application executable path is unavailable.";
            return;
        }

        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add("--ip-traffic");
        try
        {
            using var process = Process.Start(start);
            if (process is not null)
                ExitMonitor();
            else
                StatusText.Text = "Windows did not start the app with administrator permissions.";
        }
        catch (Win32Exception exception)
        {
            StatusText.Text = exception.NativeErrorCode == 1223
                ? "IP traffic remains off because administrator approval was cancelled."
                : exception.Message;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(includeRules: true);

    private async Task RefreshAsync(bool includeRules)
    {
        if (_reading || _changingRule)
            return;

        _reading = true;
        RefreshButton.IsEnabled = false;
        string? networkError = null;
        try
        {
            try
            {
                var apps = await Task.Run(NetworkSnapshot.Read);
                if (_closed)
                    return;

                _apps = apps.ToDictionary(app => app.Key, StringComparer.OrdinalIgnoreCase);
                AppCount.Text = _apps.Count.ToString();
                PeerCount.Text = _apps.Values.Count(app => app.HasNonLoopbackPeer).ToString();
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                networkError = exception.Message;
            }

            if (includeRules && !_changingRule)
                await RefreshRulesAsync();

            if (!_closed)
            {
                ApplyFilters();
                StatusText.Text = networkError is not null
                    ? $"Network refresh failed: {networkError}"
                    : !_rulesAvailable
                        ? "Windows Firewall rules could not be read. Rule editing is unavailable."
                        : $"Updated {DateTime.Now:T}  ·  TCP peers can be LAN or internet. UDP bindings show local endpoints.";
            }
        }
        finally
        {
            _reading = false;
            RefreshButton.IsEnabled = !_changingRule;
            UpdateSelection();
        }
    }

    private async Task RefreshRulesAsync()
    {
        long readVersion = ++_firewallReadVersion;
        try
        {
            var firewall = await Task.Run(FirewallRules.Read);
            if (_closed || readVersion != _firewallReadVersion)
                return;

            _rules = firewall.Rules.ToDictionary(rule => rule.ExecutablePath, StringComparer.OrdinalIgnoreCase);
            _blockAvailability = firewall.BlockAvailability;
            _rulesAvailable = true;
            RuleCount.Text = _rules.Values.Count(rule => rule.Enabled).ToString();
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException
                                             or UnauthorizedAccessException
                                             or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            if (_closed || readVersion != _firewallReadVersion)
                return;

            _rulesAvailable = false;
            RuleCount.Text = "—";
        }
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilters();
    private void Scope_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (!_ready)
            return;

        string? selectedKey = (ApplicationsGrid.SelectedItem as ApplicationRow)?.Key;
        string query = SearchBox.Text.Trim();
        var rows = _apps.Values.Select(app => ToRow(app.Key, app))
            .Concat(_rules.Keys.Where(path => !_apps.ContainsKey(path)).Select(path => ToRow(path, null)))
            .Where(row => ScopeFilter.SelectedIndex switch
            {
                1 => row.HasNonLoopbackPeer,
                2 => _rules.ContainsKey(row.Key),
                _ => true
            })
            .Where(row => query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Path?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                || row.Pids.Split(", ").Contains(query))
            .OrderByDescending(row => row.HasNonLoopbackPeer)
            .ThenByDescending(row => row.TcpPeers)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!_rows.SequenceEqual(rows))
        {
            _updatingRows = true;
            try
            {
                _rows = rows;
                ApplicationsGrid.ItemsSource = _rows;
                if (selectedKey is not null)
                    ApplicationsGrid.SelectedItem = _rows.FirstOrDefault(row =>
                        string.Equals(row.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _updatingRows = false;
            }
        }

        UpdateSelection();
    }

    private ApplicationRow ToRow(string key, NetworkApplication? app)
    {
        _rules.TryGetValue(key, out var rule);
        string? path = app?.ExecutablePath ?? rule?.ExecutablePath;
        string name = app?.Name ?? Path.GetFileName(path) ?? key;
        bool isBlocked = rule?.Enabled == true;
        return new(key, name, path, app is null ? "" : string.Join(", ", app.ProcessIds),
            app?.TcpPeers ?? 0, app?.HasNonLoopbackPeer == true,
            FormatPorts(app?.LocalTcpPorts), FormatPorts(app?.LocalUdpPorts), FormatPorts(app?.RemoteTcpPorts),
            isBlocked, RuleActionRestriction(path, block: !isBlocked));
    }

    private static string FormatPorts(IReadOnlyList<int>? ports) =>
        ports is { Count: > 0 } ? string.Join(", ", ports) : "—";

    private void Application_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_updatingRows)
            UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = ApplicationsGrid.SelectedItem as ApplicationRow;
        SelectedName.Text = selected?.Name ?? "Select an app to view its connections";
        SelectedPath.Text = selected is null ? ""
            : selected.Path ?? $"Executable path unavailable  ·  PID {selected.Pids}";

        IReadOnlyList<NetworkEndpoint> endpoints = selected is not null
            && _apps.TryGetValue(selected.Key, out var app) ? app.Endpoints : [];
        if (!_shownEndpoints.SequenceEqual(endpoints))
        {
            _shownEndpoints = endpoints;
            EndpointsGrid.ItemsSource = endpoints;
        }
    }

    private string? RuleActionRestriction(string? path, bool block)
    {
        if (!_rulesAvailable)
            return "Windows Firewall rules are unavailable.";
        if (path is null)
            return "The executable path is unavailable.";
        if (!block)
            return null;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            return "This executable cannot be blocked here.";

        return _blockAvailability switch
        {
            FirewallWriteResult.Success => null,
            FirewallWriteResult.PolicyManaged => "An administrator policy overrides local firewall rules.",
            FirewallWriteResult.ProfileDisabled => "Windows Firewall is off for an active network profile.",
            _ => "Windows Firewall blocking is unavailable."
        };
    }

    private async void RowRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApplicationRow row })
            await ChangeRuleAsync(row, block: !row.IsBlocked);
    }

    private Task ChangeRuleAsync(ApplicationRow row, bool block) => ChangeRuleAsync(row.Path, row.Name, block);

    private async Task ChangeRuleAsync(string? executablePath, string name, bool block)
    {
        if (_changingRule || executablePath is not { } path || RuleActionRestriction(path, block) is not null)
            return;

        string action = block ? "Block outbound traffic" : "Remove outbound block rule";
        string question = block
            ? $"Block outbound traffic for {name}, including local network traffic?\n\n{path}"
            : $"Remove the outbound block rule for {name}?\n\n{path}";
        if (MessageBox.Show(this, question, action, MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _changingRule = true;
        ApplicationsGrid.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        try
        {
            int exitCode = await RunElevatedAsync(block ? "--block-outbound" : "--remove-outbound-block", path);
            await RefreshRulesAsync();
            ApplyFilters();
            if (_closed)
                return;

            StatusText.Text = exitCode switch
            {
                0 => block ? $"Outbound block rule enabled for {name}." : $"Outbound block rule removed for {name}.",
                App.FirewallExitBase + (int)FirewallWriteResult.InvalidTarget => "The selected executable is unavailable or unsupported.",
                App.FirewallExitBase + (int)FirewallWriteResult.AccessDenied => "Windows denied permission to change the firewall rule.",
                App.FirewallExitBase + (int)FirewallWriteResult.PolicyManaged => "An administrator policy overrides local firewall rules.",
                App.FirewallExitBase + (int)FirewallWriteResult.ProfileDisabled => "Windows Firewall is off for an active network profile.",
                _ => "Windows could not apply and verify the firewall change."
            };
            if (exitCode != 0)
                MessageBox.Show(this, StatusText.Text, action, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            StatusText.Text = "Administrator approval was cancelled.";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            _changingRule = false;
            ApplicationsGrid.IsEnabled = true;
            RefreshButton.IsEnabled = !_reading;
        }
    }

    private static async Task<int> RunElevatedAsync(params string[] arguments)
    {
        string executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("The application executable path is unavailable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Windows did not start the administrator command.");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    internal sealed record ApplicationRow(string Key, string Name, string? Path, string Pids,
        int TcpPeers, bool HasNonLoopbackPeer, string LocalTcpPorts, string LocalUdpPorts,
        string RemoteTcpPorts, bool IsBlocked, string? RuleRestriction)
    {
        public string RuleAction => IsBlocked ? "Unblock" : "Block";
        public string RuleActionName => $"{RuleAction} {Name}";
        public bool RuleActionEnabled => RuleRestriction is null;
        public string RuleTooltip => RuleRestriction ?? (IsBlocked
            ? $"Remove the outbound block for {Name}"
            : $"Block outbound traffic for {Name}");
    }
    private sealed record TrafficRow(string Address, string Scope, double Download, double Upload,
        string Received, string Sent);
    private sealed record UsageRow(string Period, string Dates, string Download, string Upload, string Total);
}
