using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InternetTrafficMonitor;
using InternetTrafficMonitor.Core;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--store-screenshots", var directory])
            return StoreScreenshots.Export(directory);
        if (args is ["--etw"])
            return CheckWindowsTrace();
        if (args is ["--taskbar"])
            return CheckTaskbarLifecycle();
        if (args is ["--taskbar-modern"])
            return CheckTaskbarLifecycle(modern: true);

        CheckEndpoints(IPAddress.Loopback);
        CheckEndpoints(IPAddress.IPv6Loopback);
        CheckTrafficCounters();
        CheckUsageHistory();
        CheckApplicationUsage();
        CheckWebsiteFilter();
        CheckWebsiteActivity();
        CheckCapturePipeAsync().GetAwaiter().GetResult();
        UpdateSmoke.VerifyAsync().GetAwaiter().GetResult();

        var firewall = FirewallRules.Read();
        string unusedPath = Path.Combine(Path.GetTempPath(), $"internet-traffic-monitor-smoke-{Guid.NewGuid():N}.exe");
        Require(!firewall.Rules.Any(rule => rule.ExecutablePath == unusedPath), "Unexpected smoke test rule");
        Require(FirewallRules.SetBlock(unusedPath, blocked: true) == FirewallWriteResult.InvalidTarget,
            "A nonexistent executable was accepted for blocking");
        Require(FirewallRules.SetBlock(unusedPath, blocked: false) == FirewallWriteResult.Success,
            "Removing an absent rule was not treated as successful");
        Console.WriteLine($"Windows Firewall read succeeded ({firewall.Rules.Count} InternetTrafficMonitor rules, block availability: {firewall.BlockAvailability}). No rules changed.");

        var app = new Application();
        var window = new MainWindow(openTraffic: true);
        Require(window.Title == "CloudCore Internet Meter", "The window did not show the product name");
        Require(window.FindName("AboutTab") is TabItem { Header: "_About" }
            && window.FindName("PublisherLabel") is TextBlock { Text: "Publisher: CloudCoreSoft", Visibility: Visibility.Visible },
            "The About tab did not show the product publisher");
        Require(window.FindName("CheckForUpdatesButton") is Button { Content: "Check for Updates", IsEnabled: true } &&
            window.FindName("DownloadUpdateButton") is Button { Visibility: Visibility.Collapsed },
            "About should offer an update check and show the download only after finding an update.");
        var executable = Path.Combine(AppContext.BaseDirectory, "InternetTrafficMonitor.dll");
        var branding = System.Diagnostics.FileVersionInfo.GetVersionInfo(executable);
        Require(branding.ProductName == "CloudCore Internet Meter" && branding.CompanyName == "CloudCoreSoft",
            "Application product and company metadata did not match the displayed brand");
        Require(window.Background is SolidColorBrush { Color: { R: > 235, G: > 235, B: > 235 } },
            "The main window background is not light");
        Require(window.FindName("RuleButton") is null && window.FindName("TrafficBasis") is null
            && window.FindName("TrafficCards") is FrameworkElement,
            "The dashboard should show the speed cards without a caption or a separate firewall button");
        var applications = (DataGrid)window.FindName("ApplicationsGrid");
        var endpoints = (DataGrid)window.FindName("EndpointsGrid");
        var traffic = (DataGrid)window.FindName("TrafficGrid");
        Require(applications.Columns.Select(column => column.Header).Contains("Local TCP ports")
            && applications.Columns.Select(column => column.Header).Contains("Local UDP ports")
            && applications.Columns.Select(column => column.Header).Contains("Remote TCP ports"),
            "The application list is missing a port column");
        CheckRowRuleButton(applications);
        Require(endpoints.Columns.Select(column => column.Header).Contains("Local port")
            && endpoints.Columns.Select(column => column.Header).Contains("Remote port"),
            "The endpoint table is missing a port column");
        Require(((TabControl)window.FindName("Views")).SelectedIndex == 1
            && traffic.Columns.Select(column => column.Header).Contains("Remote IP")
            && traffic.Columns.Select(column => column.Header).Contains("Download (Mbps)")
            && window.FindName("TotalRate") is TextBlock, "Traffic view or total rate card did not load");
        Require(window.FindName("UsageGrid") is DataGrid usageGrid && usageGrid.Columns.Count == 5
            && window.FindName("DeveloperLink") is Hyperlink developerLink
            && developerLink.NavigateUri == new Uri("https://cloudcoresoft.com"), "Usage History or About did not load");
        Require(window.FindName("AdultFilterButton") is Button { Background: SolidColorBrush { Color: var offColor } }
            && offColor == Color.FromRgb(180, 35, 24), "Adult Filter OFF should be red");
        window.SetAdultFilterIndicator(true);
        Require(window.FindName("AdultFilterButton") is Button { Background: SolidColorBrush { Color: var onColor } }
            && onColor == Color.FromRgb(8, 116, 67), "Adult Filter ON should be green");
        Require(window.FindName("WebsiteActivityGrid") is DataGrid { Columns.Count: 4 }
            && window.FindName("WebsiteBlockedOnly") is CheckBox, "The website activity view is incomplete");
        Require(window.FindName("AppUsageGrid") is DataGrid { Columns.Count: 7 }
            && window.FindName("AppAlertsGrid") is DataGrid { Columns.Count: 3 }
            && window.FindName("ReportExportButton") is Button && window.FindName("WebsiteScheduleDays") is WrapPanel,
            "The new application usage, alerts, CSV, or schedule controls did not load.");
        var filterButton = (Button)window.FindName("AdultFilterButton");
        var blockListButton = (Button)window.FindName("AdultFilterBlocksButton");
        Require(filterButton.Parent is StackPanel { Parent: Grid toolbar } && toolbar.Name == "DashboardToolbar",
            "Adult Filter should be in the dashboard's top toolbar");
        blockListButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(Equals(((TabControl)window.FindName("Views")).SelectedItem, window.FindName("WebsiteBlockingTab"))
            && Equals(((TabControl)window.FindName("WebsiteViews")).SelectedItem, window.FindName("AdultFilterBlocksTab"))
            && window.FindName("AdultFilterBlocksGrid") is DataGrid { Columns.Count: 3 },
            "The dashboard shortcut should open the dedicated Adult Filter blocks view");
        var meter = new TaskbarMeterView();
        meter.SetRates(new TrafficRates(12.5, 0.125), "Network adapter");
        Require(((TextBlock)meter.FindName("DownloadValue")).Text == $"{12.5:0.00} Mbps"
            && ((TextBlock)meter.FindName("UploadValue")).Text == $"{125d:0.0} kbps",
            "The taskbar meter did not display download and upload rates");
        Require(Grid.GetRow((TextBlock)meter.FindName("DownloadValue")) == 0 &&
            Grid.GetRow((TextBlock)meter.FindName("UploadValue")) == 2, "Rates must be stacked in two rows");
        var gigabitRates = new TrafficRates(1024, 1000);
        window.ShowTrafficRates(gigabitRates);
        meter.SetRates(gigabitRates, "Network adapter");
        Require(((TextBlock)window.FindName("DownloadRate")).Text == $"{1.024:0.00} Gbps"
            && ((TextBlock)window.FindName("UploadRate")).Text == $"{1d:0.00} Gbps"
            && ((TextBlock)window.FindName("TotalRate")).Text == $"{2.024:0.00} Gbps"
            && ((TextBlock)meter.FindName("DownloadValue")).Text == ((TextBlock)window.FindName("DownloadRate")).Text
            && ((TextBlock)meter.FindName("UploadValue")).Text == ((TextBlock)window.FindName("UploadRate")).Text,
            "The dashboard and taskbar should display the same gigabit rates");
        window.ShowTrafficRates(new TrafficRates(750, 300));
        Require(((TextBlock)window.FindName("DownloadRate")).Text == $"{750d:0.00} Mbps"
            && ((TextBlock)window.FindName("TotalRate")).Text == $"{1.05:0.00} Gbps",
            "Total speed should switch units independently of the two directional rates");
        CheckTaskbarPlacement();
        window.Close();
        app.Shutdown();
        Console.WriteLine("WPF dashboard and taskbar speed units verified through gigabit rates.");
        return 0;
    }

    private static void CheckRowRuleButton(DataGrid applications)
    {
        var column = applications.Columns.OfType<DataGridTemplateColumn>()
            .Single(entry => Equals(entry.Header, "Outbound rule"));
        var button = (Button)column.CellTemplate.LoadContent();
        var row = new MainWindow.ApplicationRow("Sample.exe", "Sample.exe", @"C:\Sample.exe", "123",
            0, false, "—", "—", "—", false, null);
        void BindRow(MainWindow.ApplicationRow item)
        {
            button.DataContext = item;
            button.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        BindRow(row);
        Require(button.IsEnabled && Equals(button.Content, "Block")
            && System.Windows.Automation.AutomationProperties.GetName(button) == "Block Sample.exe",
            $"An unblocked row must show its own Block button. Content={button.Content}, enabled={button.IsEnabled}, name={System.Windows.Automation.AutomationProperties.GetName(button)}");
        BindRow(row with { IsBlocked = true });
        Require(button.IsEnabled && Equals(button.Content, "Unblock"),
            "An enabled InternetTrafficMonitor block must show an Unblock button");
        BindRow(row with { Path = null, RuleRestriction = "The executable path is unavailable." });
        Require(!button.IsEnabled && Equals(button.ToolTip, "The executable path is unavailable."),
            "Rows without an executable path must explain why blocking is unavailable");
        Console.WriteLine("The outbound column shows Block, Unblock, and unavailable states.");
    }

    private static int CheckTaskbarLifecycle(bool modern = false)
    {
        var temp = Directory.CreateTempSubdirectory("InternetTrafficMonitor-Smoke-");
        string historyPath = Path.Combine(temp.FullName, "usage.db");
        try
        {
            return CheckTaskbarLifecycle(new UsageHistoryStore(historyPath, TimeZoneInfo.Local), modern);
        }
        finally
        {
            File.Delete(historyPath);
            temp.Delete();
        }
    }

    private static int CheckTaskbarLifecycle(UsageHistoryStore historyStore, bool modern)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var shell = new Window
        {
            Width = 720, Height = 48, Left = 30, Top = 35, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            ShowActivated = false, ResizeMode = ResizeMode.NoResize, Topmost = modern, Opacity = modern ? 1 : 0
        };
        nint shellHandle = new WindowInteropHelper(shell).EnsureHandle();
        if (modern)
            shell.Show();

        var origin = modern ? shell.PointToScreen(new Point()) : new Point();
        double dpi = VisualTreeHelper.GetDpi(shell).DpiScaleX;
        var slot = modern
            ? new TaskbarSlot(shellHandle, (int)origin.X + (int)(400 * dpi), (int)origin.Y + (int)(7 * dpi),
                (int)(99 * dpi), (int)(34 * dpi), Overlay: true)
            : new TaskbarSlot(shellHandle, 480, 5, 99, 34);
        var peer = new PeerTraffic(IPAddress.Parse("192.0.2.55"), false, new(1, 0.5), new(1000, 500));
        var report = new CaptureServiceReport(new(new(1, 0.5), [peer], false), "Windows capture service is running.");
        var dashboard = new MainWindow(false, () => slot, historyStore,
            () => Task.FromResult(report))
        {
            ShowActivated = false
        };
        HwndSource? meterHost = null;
        dashboard.Loaded += async (_, _) =>
        {
            int exitCode = 1;
            try
            {
                var usageGrid = (DataGrid)dashboard.FindName("UsageGrid");
                for (int attempt = 0; attempt < 80 && (meterHost is null || usageGrid.Items.Count != 7); attempt++)
                {
                    await Task.Delay(20);
                    meterHost ??= PresentationSource.CurrentSources.OfType<HwndSource>()
                        .SingleOrDefault(source => source.RootVisual is TaskbarMeterView);
                }

                Require(usageGrid.Items.Count == 7, "The dashboard should load all usage periods from local storage");
                Require(((Button)dashboard.FindName("EnableTrafficButton")).Visibility == Visibility.Collapsed
                    && ((DataGrid)dashboard.FindName("TrafficGrid")).Items.Count == 1,
                    "The installed UI must display service IP data automatically and hide the elevation button");
                Require(((FrameworkElement)dashboard.FindName("TrafficCards")).ToolTip as string
                    == "Internet estimate from public IP traffic",
                    "The speed cards should keep the traffic source available in their tooltip");
                Require(meterHost is not null && (!modern || TaskbarDock.IsWindowVisible(meterHost.Handle)) &&
                    TaskbarDock.GetParent(meterHost.Handle) == (modern ? 0 : shellHandle),
                    "The meter HWND should be visible in the appropriate taskbar placement mode");
                var meter = (TaskbarMeterView)meterHost!.RootVisual;
                var open = (Button)meter.FindName("MeterButton");

                dashboard.WindowState = WindowState.Minimized;
                await dashboard.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Require(!dashboard.IsVisible && !meterHost.IsDisposed, "Minimizing the dashboard should keep the meter attached");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(dashboard.IsVisible && dashboard.WindowState == WindowState.Normal,
                    "Opening the dashboard from the meter should restore it");

                dashboard.Close();
                Require(!dashboard.IsVisible && !meterHost.IsDisposed, "Closing the dashboard should hide it to the tray");
                await dashboard.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(dashboard.IsVisible, "The meter did not reopen the dashboard");

                if (modern)
                {
                    shell.Hide();
                    for (int attempt = 0; attempt < 60 && !meterHost.IsDisposed; attempt++)
                        await Task.Delay(50);
                    Require(meterHost.IsDisposed, "The overlay should disappear when the taskbar is hidden");
                    shell.Show();
                    for (int attempt = 0; attempt < 60 && meterHost.IsDisposed; attempt++)
                    {
                        await Task.Delay(50);
                        meterHost = PresentationSource.CurrentSources.OfType<HwndSource>()
                            .SingleOrDefault(source => source.RootVisual is TaskbarMeterView) ?? meterHost;
                    }
                    Require(!meterHost.IsDisposed, "The overlay should return when the taskbar becomes visible");
                }

                exitCode = 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.Message);
            }
            finally
            {
                app.Shutdown(exitCode);
            }
        };
        int exitCode = app.Run(dashboard);
        if (exitCode != 0)
            return exitCode;
        Require(meterHost?.IsDisposed == true, "The meter did not close with the application");
        Console.WriteLine(modern
            ? "Visible top-level meter, dashboard restore, hide and reattach verified."
            : "Native child attachment, minimize, dashboard restore, and meter shutdown verified.");
        return 0;
    }

    private static async Task CheckCapturePipeAsync()
    {
        string name = $"InternetTrafficMonitor.Smoke.{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var server = CaptureServiceProtocol.CreateServer(name);
        var rates = new TrafficRates(1.25, 0.5);
        var peers = new PeerTraffic[]
        {
            new(IPAddress.Parse("203.0.113.20"), false, rates, new(1250, 500)),
            new(IPAddress.Parse("2001:db8::1"), false, new(0.25, 0.75), new(250, 750))
        };
        byte[] frame = CaptureServiceProtocol.Encode(new(new(rates, peers, true), "Capture ready"));
        using var identity = WindowsIdentity.GetCurrent();
        var settings = new WebsiteFilterState(true, [], ActivityOwner: identity.User?.Value, ActivitySession: Guid.NewGuid());
        var activity = new WebsiteActivityLog(() => settings);
        activity.Record(settings, "example.net", WebsiteActivityResult.Resolved);
        var serving = Task.Run(async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                await server.WaitForConnectionAsync(timeout.Token);
                try
                {
                    await CaptureServiceProtocol.SendSnapshotAsync(server, frame, timeout.Token,
                        () => activity.Read(CaptureServiceProtocol.IdentifyClient(server)));
                }
                catch (EndOfStreamException) when (i == 1)
                {
                    // The second connection rejects a server with an unexpected process ID.
                }
                finally
                {
                    server.Disconnect();
                }
            }
        });

        uint processId = (uint)Environment.ProcessId;
        var report = await CaptureServiceProtocol.ReadSnapshotAsync(name, processId, timeout.Token);
        Require(report.Snapshot is { PeerLimitReached: true } sample && sample.PublicRate == rates
            && sample.Peers.SequenceEqual(peers), "The pipe did not preserve IPv4, IPv6, rates, or byte counts");
        bool refused = false;
        try
        {
            await CaptureServiceProtocol.ReadSnapshotAsync(name, processId + 1, timeout.Token);
        }
        catch (IOException)
        {
            refused = true;
        }

        Require(refused, "A pipe from a process other than the registered service must be refused");
        Require((await CaptureServiceProtocol.ReadSnapshotAsync(name, processId, timeout.Token)).Snapshot is not null,
            "A refused connection must leave the next reader able to connect");
        var readActivity = await CaptureServiceProtocol.ReadWebsiteActivityAsync(name, processId, timeout.Token);
        Require(readActivity.Entries is [{ Domain: "example.net" }],
            $"The authenticated reader could not receive its activity report: {readActivity.Status}");
        await serving;
        Console.WriteLine("Windows capture pipe, IPv4/IPv6 snapshots, and server process verification passed.");
    }

    private static void CheckUsageHistory()
    {
        var temp = Directory.CreateTempSubdirectory("InternetTrafficMonitor-Smoke-");
        string path = Path.Combine(temp.FullName, "usage.db");
        string migratedPath = Path.Combine(temp.FullName, "migrated.db");
        try
        {
            var offset = TimeSpan.FromHours(6);
            var zone = TimeZoneInfo.CreateCustomTimeZone("TestDhaka", offset, "Test Dhaka", "Test Dhaka");
            DateTimeOffset boot = new(2025, 12, 20, 0, 0, 0, offset);
            var store = new UsageHistoryStore(path, zone);
            AdapterCounterSample Sample(DateTimeOffset time, string adapter, long down, long up, long? uptime = null) =>
                new(time.ToUniversalTime(), uptime ?? (long)(time - boot).TotalMilliseconds,
                    new Dictionary<string, TrafficBytes> { [adapter] = new(down, up) });

            DateTimeOffset lastWeek = new(2025, 12, 22, 8, 0, 0, offset);
            var baseline = store.Record(Sample(lastWeek, "ethernet", 60_000, 30_000));
            Require(baseline.Periods.All(period => period.Bytes == default), "The first record must exclude old usage");
            store.Record(Sample(lastWeek.AddSeconds(10), "ethernet", 60_090, 30_040));

            DateTimeOffset midnight = new(2026, 1, 1, 0, 0, 0, offset);
            store.Record(Sample(midnight.AddSeconds(-10), "wifi", 10_000, 1_000));
            var after = Sample(midnight.AddSeconds(10), "WiFi", 12_000, 1_800);
            store.Record(after);

            var reopened = new UsageHistoryStore(path, zone);
            var summary = reopened.Record(Sample(midnight.AddSeconds(20), "wifi", 12_250, 1_850));
            Require(summary.Since == new DateOnly(2025, 12, 22), "The recording start date did not persist");
            var values = summary.Periods.ToDictionary(period => period.Name, period => period.Bytes);
            Require(values.Count == 7 && values["Today"] == new TrafficBytes(1250, 450)
                && values["Yesterday"] == new TrafficBytes(1000, 400), "Traffic crossing local midnight was not split correctly");
            Require(values["Last week"] == new TrafficBytes(90, 40) && values["Last month"] == new TrafficBytes(1090, 440)
                && values["This month"] == new TrafficBytes(1250, 450) && values["This year"] == new TrafficBytes(1250, 450)
                && values["Lifetime"] == new TrafficBytes(2340, 890), "Stored date ranges or lifetime totals are wrong");
            Require(reopened.Record(after).Periods.Last().Bytes == values["Lifetime"],
                "An older sample should never be counted twice or replace a newer counter");
            Require(reopened.Record(Sample(midnight.AddMinutes(10), "wifi", 40, 10, uptime: 100)).Periods.Last().Bytes
                == values["Lifetime"], "A reboot should preserve the previous total and reset the counter baseline");
            Require(reopened.Record(Sample(midnight.AddMinutes(10).AddSeconds(1), "wifi", 70, 30, uptime: 1100))
                .Periods.Last().Bytes == new TrafficBytes(2370, 910), "Usage should continue accumulating after a reboot");
            var migrated = new UsageHistoryStore(migratedPath, zone, path);
            var migrationSample = Sample(midnight.AddMinutes(10).AddSeconds(2), "wifi", 80, 35, uptime: 2100);
            var migratedSummary = migrated.Record(migrationSample);
            Require(migratedSummary.Since == summary.Since &&
                migratedSummary.Periods.Last().Bytes == new TrafficBytes(2380, 915) && File.Exists(path),
                "Migration should preserve the date, lifetime total, last checkpoint, and original history");
            Require(new UsageHistoryStore(migratedPath, zone, path).Record(migrationSample).Periods.Last().Bytes
                == new TrafficBytes(2380, 915), "Reopening an upgraded database should not duplicate its old totals");
            Console.WriteLine("Seven usage periods, local midnight, persisted totals, duplicate sampling, and reboot handling verified.");
            Console.WriteLine("Previous usage history and the most recent adapter checkpoint survived migration.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(migratedPath);
            temp.Delete();
        }
    }

    private static void CheckApplicationUsage()
    {
        const string firstApp = @"C:\Apps\Browser.exe";
        const string secondApp = @"C:\Apps\Downloader.exe";
        var counters = new TrafficCounters();
        counters.Record(IPAddress.Parse("93.184.216.34"), 320, upload: false, executablePath: firstApp);
        counters.Record(IPAddress.Parse("2001:4860::8888"), 180, upload: true, executablePath: firstApp);
        counters.Record(IPAddress.Loopback, 1000, upload: false, executablePath: secondApp);
        var row = counters.Sample(TimeSpan.FromSeconds(2)).Applications!.Single();
        Require(row.Path == firstApp && row.Bytes == new TrafficBytes(320, 180) && row.Rate.UploadMbps > 0,
            "Application counters must group public IPv4/IPv6 traffic and preserve direction.");
        Require(counters.Sample(TimeSpan.FromSeconds(2)).Applications?.Count == 0,
            "An application interval cannot count the same events twice.");

        string temp = Path.Combine(Path.GetTempPath(), $"itm-app-usage-{Guid.NewGuid():N}.db");
        try
        {
            var today = new DateOnly(2026, 2, 28);
            var store = new ApplicationUsageStore(temp);
            store.Append(new Dictionary<(DateOnly, string), TrafficBytes>
            {
                [(today, firstApp)] = row.Bytes,
                [(today.AddDays(-1), firstApp)] = new(600, 40),
                [(new(2026, 1, 31), firstApp)] = new(120, 400)
            });
            store.Append(new Dictionary<(DateOnly, string), TrafficBytes> { [(today, firstApp)] = new(10, 20) });
            var saved = new ApplicationUsageStore(temp).Read(today.AddDays(-1), today.AddDays(-1), today).Single();
            Require(saved.Today == new TrafficBytes(330, 200) && saved.ThisMonth == new TrafficBytes(930, 240) &&
                saved.Lifetime == new TrafficBytes(1050, 640) && saved.Range == new TrafficBytes(600, 40),
                "Persistent application history must preserve exact byte counts and date ranges.");

            Require(BillingCycle.Start(today.AddDays(-1), 31) == new DateOnly(2026, 1, 31) &&
                BillingCycle.Start(today, 31) == today && BillingCycle.AlertLevel(80_000_000_000, 100) == 80 &&
                BillingCycle.AlertLevel(100_000_000_000, 100) == 100, "Billing days and thresholds are incorrect.");
            var schedule = new WebsiteSchedule(Guid.NewGuid(), "owner", 1 << (int)DayOfWeek.Monday, 20 * 60, 6 * 60);
            Require(!schedule.IsActive(new(2026, 11, 30, 19, 59, 0)) && schedule.IsActive(new(2026, 11, 30, 20, 0, 0)) &&
                schedule.IsActive(new(2026, 12, 1, 5, 59, 0)) && !schedule.IsActive(new(2026, 12, 1, 6, 0, 0)),
                "Overnight schedules must carry the selected weekday into the next morning.");
        }
        finally { File.Delete(temp); }
        Console.WriteLine("Per-app public traffic, persistent usage, date ranges, billing and overnight schedules verified.");
    }

    private static void CheckWebsiteFilter()
    {
        Require(WebsiteFilter.NormalizeDomain(" https://EXAMPLE.com/page?q=one ") == "example.com",
            "A website URL should be normalized to its domain");
        Require(WebsiteFilter.NormalizeDomain("bücher.de.") == "xn--bcher-kva.de",
            "International domain names should use their canonical ASCII form");
        Require(WebsiteFilter.NormalizeDomain("127.0.0.1") is null &&
            WebsiteFilter.NormalizeDomain("*.example.com") is null &&
            WebsiteFilter.NormalizeDomain("example.com; reset") is null, "Invalid DNS names were accepted");

        byte[] query = [0x19, 0x69, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
            3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 28, 0, 1];
        var blocked = WebsiteDns.BlockReply(query);
        Require(blocked is not null && blocked.AsSpan(0, 2).SequenceEqual(query.AsSpan(0, 2)) &&
            (blocked[2] & 0x80) != 0 && (blocked[3] & 15) == 3 &&
            blocked.AsSpan(12).SequenceEqual(query.AsSpan(12)), "A blocked AAAA query should return an NXDOMAIN response");
        Require(WebsiteDns.BlockReply(query.AsSpan(0, query.Length - 1)) is null,
            "A truncated DNS query should not get a response");
        Console.WriteLine("Website domain normalization and DNS block response verified.");
    }

    private static void CheckWebsiteActivity()
    {
        byte[] question = [0x19, 0x69, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0,
            3, (byte)'e', (byte)'x', (byte)'o', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0, 1, 0, 1];
        byte[] sinkhole = [.. question, 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0];
        Require(WebsiteDns.ClassifyActivity(sinkhole, fromFamilyResolver: true) == WebsiteActivityResult.BlockedByCloudflare
            && WebsiteDns.ClassifyActivity(sinkhole, fromFamilyResolver: false) == WebsiteActivityResult.Resolved,
            "Only a filter resolver's sinkhole response should be classified as a provider block");
        question[3] = 0x83;
        question[7] = 0;
        Require(WebsiteDns.ClassifyActivity(question, fromFamilyResolver: true) == WebsiteActivityResult.NoAnswer,
            "An ordinary NXDOMAIN must not be shown as a blocked website");
        question[11] = 1;
        byte[] filtered = [.. question, 0, 0, 41, 4, 208, 0, 0, 0, 0, 0, 6, 0, 15, 0, 2, 0, 17];
        Require(WebsiteDns.ClassifyActivity(filtered, fromFamilyResolver: true) == WebsiteActivityResult.BlockedByCloudflare,
            "A Cloudflare response carrying an explicit filtered error should be classified as blocked");
        string owner = "S-1-5-21-1-2-3-1001";
        var enabled = new WebsiteFilterState(true, [], ActivityOwner: owner, ActivitySession: Guid.NewGuid());
        var current = enabled;
        var log = new WebsiteActivityLog(() => current);
        log.Record(enabled, "exo.com", WebsiteActivityResult.BlockedByRule);
        log.Record(enabled, "exo.com", WebsiteActivityResult.BlockedByRule);
        log.Record(enabled, "exo.com", WebsiteActivityResult.Resolved);
        Require(log.Read(owner).Entries is [{ IsBlocked: false }, { IsBlocked: true, Requests: 2 }]
            && log.Read("S-1-5-21-1-2-3-1002").Entries is null, "The activity log must group and protect website entries");
        current = current with { AdultEnabled = false };
        log.Record(enabled, "ignored.example", WebsiteActivityResult.DnsError);
        Require(log.Read(owner).Entries?.Length == 2, "The off state must stop recording DNS attempts");
        current = enabled with { ActivitySession = Guid.NewGuid() };
        log.Record(enabled, "old.example", WebsiteActivityResult.BlockedByRule);
        Require(log.Read(owner).Entries?.Length == 0, "An in-flight query must not reach a new activity session");
        for (int i = 0; i <= WebsiteActivityLog.Capacity; i++)
            log.Record(current, $"d{i}.example", WebsiteActivityResult.Resolved);
        Require(log.Read(owner).Entries is { Length: WebsiteActivityLog.Capacity } bounded
            && bounded[0].Domain == $"d{WebsiteActivityLog.Capacity}.example" && bounded[^1].Domain == "d1.example",
            "The log must keep only its most recently used entries");

        WebsiteBlockHistory? saved = null;
        current = enabled with { ActivityHistory = Guid.NewGuid() };
        log = new WebsiteActivityLog(() => current, () => saved, value => saved = value);
        log.Record(current, "blocked.example", WebsiteActivityResult.BlockedByCloudflare);
        log.Record(current, "blocked.example", WebsiteActivityResult.BlockedByCloudflare);
        log.Record(current, "manual.example", WebsiteActivityResult.BlockedByRule);
        for (int i = 0; i <= WebsiteActivityLog.Capacity; i++)
            log.Record(current, $"allowed{i}.example", WebsiteActivityResult.Resolved);
        Require(log.Read(owner).AdultFilterBlocks is [{ Domain: "blocked.example", Requests: 2 }],
            "Adult Filter blocks must survive eviction from general activity and exclude manual blocks");
        log.PersistBlockedDomains();
        current = current with { AdultEnabled = false };
        log = new WebsiteActivityLog(() => current, () => saved, value => saved = value);
        Require(log.Read(owner) is { Entries: [], AdultFilterBlocks: [{ Domain: "blocked.example", Requests: 2 }] }
            && log.Read(null).AdultFilterBlocks is null, "A restarted service must restore blocks only for the owner");
        current = current with { AdultEnabled = true, ActivitySession = Guid.NewGuid() };
        Require(log.Read(owner).AdultFilterBlocks?.Length == 1, "A new activation by the same owner must preserve saved blocks");
        current = current with { ActivityOwner = null, ActivitySession = null, ActivityHistory = null };
        log.PersistBlockedDomains();
        Require(saved is null, "Resetting the filter must clear the saved blocks");
        Console.WriteLine("Website outcomes, activity privacy, and durable Adult Filter block history verified.");
    }

    private static void CheckTaskbarPlacement()
    {
        var bar = new Rect(0, 1040, 1920, 40);
        var tray = new Rect(1680, 1040, 240, 40);
        var slot = TaskbarDock.Fit(1, bar, tray, [], 96);
        Require(slot is { X: 1577, Y: 3, Width: 99, Height: 34 }, "The meter must fit inside the bar immediately left of the tray");
        Require(TaskbarDock.Fit(1, bar, tray, [new Rect(1560, 1040, 80, 40)], 96) is null,
            "The meter must leave occupied taskbar buttons clickable");
        Require(TaskbarDock.Fit(1, new Rect(0, 1020, 1920, 60), new Rect(1600, 1020, 320, 60), [], 144)
            is { Width: 148, Height: 51 }, "The slot must scale with the taskbar DPI");
        Require(TaskbarDock.Fit(1, bar, tray, [new Rect(1560, 1040, 80, 40)], 96, modern: true)
            is { X: 1457, Y: 1043, Overlay: true }, "The Windows 11 meter must find another safe gap if the preferred gap is taken");
        Require(TaskbarDock.Fit(1, bar, Rect.Empty, [new Rect(760, 1040, 345, 40)], 96, modern: true)
            is { X: 1657, Y: 1043, Overlay: true }, "The Windows 11 meter must preserve the clock area when the tray HWND is absent");
        Require(TaskbarDock.Fit(1, bar, tray, [new Rect(0, 1040, 1680, 40)], 96, modern: true) is null &&
            TaskbarDock.Fit(1, new Rect(0, 1078, 1920, 2), Rect.Empty, [], 96, modern: true) is null,
            "A full or hidden Windows 11 taskbar must not be covered");
        Require(TaskbarDock.Fit(1, new Rect(-1920, 1016, 1920, 64), new Rect(-300, 1016, 300, 64), [], 144, modern: true)
            is { X: -454, Y: 1022, Width: 148, Height: 51, Overlay: true }, "The Windows 11 overlay must use physical screen coordinates");
    }

    private static void CheckTrafficCounters()
    {
        var counters = new TrafficCounters();
        var publicV4 = IPAddress.Parse("8.8.8.8");
        var publicV6 = IPAddress.Parse("2606:4700:4700::1111");
        var privateV4 = IPAddress.Parse("192.168.1.2");
        var privateV6 = IPAddress.Parse("fd00::1");
        counters.Record(publicV4, 2_000_000, upload: false);
        counters.Record(publicV4.MapToIPv6(), 1_000_000, upload: true);
        counters.Record(publicV6, 1_000_000, upload: true);
        counters.Record(privateV4, 4_000_000, upload: false);
        counters.Record(privateV6, 1_000_000, upload: true);
        counters.Record(IPAddress.Loopback, 500_000, upload: false);

        var snapshot = counters.Sample(TimeSpan.FromSeconds(2));
        Require(snapshot.Peers.Count == 5, "IPv4-mapped IPv6 should be grouped into the same IP");
        var peer = snapshot.Peers.Single(row => row.Address.Equals(publicV4));
        Require(peer.IsPublic && peer.Rate == new TrafficRates(8, 4)
            && peer.SinceStart == new TrafficBytes(2_000_000, 1_000_000), "Wrong rates or totals for a single peer");
        Require(snapshot.PublicRate == new TrafficRates(8, 8) && snapshot.PublicRate.TotalMbps == 16,
            "Combined Mbps should include public IPv4 and IPv6 traffic and exclude local traffic");

        snapshot = counters.Sample(TimeSpan.FromSeconds(2));
        peer = snapshot.Peers.Single(row => row.Address.Equals(publicV4));
        Require(snapshot.PublicRate == default && peer.Rate == default
            && peer.SinceStart == new TrafficBytes(2_000_000, 1_000_000),
            "A quiet interval should reset live rates and preserve session totals");
        Console.WriteLine("Per-IP sent and received totals, public and local classification, and combined Mbps verified.");
    }

    private static int CheckWindowsTrace()
    {
        using var monitor = new EtwTrafficMonitor();
        if (!SpinWait.SpinUntil(() => monitor.Running || monitor.Error is not null, TimeSpan.FromSeconds(5))
            || !monitor.Running)
        {
            Console.WriteLine($"Windows capture did not start. {monitor.Error}");
            return 1;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        using var server = listener.AcceptTcpClient();
        client.GetStream().Write(new byte[4096]);
        server.GetStream().ReadTimeout = 2000;
        server.GetStream().ReadExactly(new byte[4096]);

        bool observed = SpinWait.SpinUntil(() => monitor.Sample().Peers.Any(peer =>
            IPAddress.IsLoopback(peer.Address) && peer.SinceStart.Download >= 4096
            && peer.SinceStart.Upload >= 4096), TimeSpan.FromSeconds(6));
        Console.WriteLine(observed ? "Windows ETW reported the loopback transfer in both directions."
            : $"Windows ETW did not report the loopback transfer. {monitor.Error}");
        return observed ? 0 : 1;
    }

    private static void CheckEndpoints(IPAddress address)
    {
        using var listener = new TcpListener(address, 0);
        listener.Start();
        var destination = (IPEndPoint)listener.LocalEndpoint;
        using var client = new TcpClient(address.AddressFamily);
        client.Connect(destination);
        using var server = listener.AcceptTcpClient();
        var local = (IPEndPoint)client.Client.LocalEndPoint!;
        using var udp = new UdpClient(new IPEndPoint(address, 0));
        var udpEndpoint = (IPEndPoint)udp.Client.LocalEndPoint!;

        var ownApp = NetworkSnapshot.Read().Single(app => app.ProcessIds.Contains(Environment.ProcessId));
        Require(string.Equals(ownApp.ExecutablePath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase),
            "The process executable path did not match");
        Require(ownApp.Endpoints.Any(endpoint => endpoint.Local.Equals(local)
            && endpoint.Remote?.Equals(destination) == true
            && endpoint.TcpState == TcpState.Established
            && endpoint.HasRemotePeer && !endpoint.HasNonLoopbackPeer), $"Missing connected TCP endpoint for {address}");
        Require(ownApp.Endpoints.Any(endpoint => endpoint.Local.Equals(destination)
            && endpoint.TcpState == TcpState.Listen && endpoint.Remote is null), $"Missing TCP listener for {address}");
        Require(ownApp.Endpoints.Any(endpoint => endpoint.Local.Equals(udpEndpoint)
            && endpoint.TcpState is null && endpoint.Remote is null), $"Missing UDP binding for {address}");
        Require(ownApp.LocalTcpPorts.Contains(local.Port) && ownApp.LocalTcpPorts.Contains(destination.Port)
            && ownApp.LocalUdpPorts.Contains(udpEndpoint.Port) && ownApp.RemoteTcpPorts.Contains(destination.Port),
            $"The per-app port summaries do not match the sockets on {address}");
        Console.WriteLine($"TCP and UDP endpoints and per-app port summaries verified on {address}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
