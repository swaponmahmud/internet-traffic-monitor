using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InternetTrafficMonitor;
using InternetTrafficMonitor.Core;

internal static class StoreScreenshots
{
    public static int Export(string directory)
    {
        Directory.CreateDirectory(directory);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new MainWindow();
        T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);

        var views = Find<TabControl>("Views");
        var apps = Find<DataGrid>("ApplicationsGrid");
        var rows = new MainWindow.ApplicationRow[]
        {
            new("browser", "SampleBrowser.exe", @"C:\Program Files\SampleBrowser\SampleBrowser.exe",
                "6128", 5, true, "51082, 51083, 51084", "54103", "443", false, null),
            new("sync", "SyncClient.exe", @"C:\Program Files\SyncClient\SyncClient.exe",
                "6840", 2, true, "51207, 51208", "—", "443", false, null),
            new("meeting", "MeetingDesk.exe", @"C:\Program Files\MeetingDesk\MeetingDesk.exe",
                "8732", 2, true, "52612, 52613", "53480", "443, 8443", false, null),
            new("updater", "SampleUpdater.exe", @"C:\Program Files\SampleUpdater\SampleUpdater.exe",
                "9016", 0, false, "—", "—", "—", true, null)
        };
        apps.ItemsSource = rows;
        apps.SelectedItem = rows[0];
        Find<DataGrid>("EndpointsGrid").ItemsSource = new[]
        {
            new { ProcessId = 6128, Protocol = "TCP IPv4", LocalAddress = "10.0.0.44", LocalPort = 51082,
                RemoteAddress = "203.0.113.42", RemotePort = (int?)443, State = "Established" },
            new { ProcessId = 6128, Protocol = "TCP IPv4", LocalAddress = "10.0.0.44", LocalPort = 51083,
                RemoteAddress = "198.51.100.71", RemotePort = (int?)443, State = "Established" },
            new { ProcessId = 6128, Protocol = "TCP IPv6", LocalAddress = "2001:db8:1::44", LocalPort = 51084,
                RemoteAddress = "2001:db8:2::72", RemotePort = (int?)443, State = "Established" },
            new { ProcessId = 6128, Protocol = "UDP IPv4", LocalAddress = "10.0.0.44", LocalPort = 54103,
                RemoteAddress = "—", RemotePort = (int?)null, State = "Bound" }
        };
        Find<TextBlock>("AppCount").Text = "4";
        Find<TextBlock>("PeerCount").Text = "3";
        Find<TextBlock>("RuleCount").Text = "1";
        Find<Button>("EnableTrafficButton").Visibility = Visibility.Collapsed;
        Find<TextBlock>("TaskbarStatus").Text = "Live speed in the notification area";
        Find<TextBlock>("StatusText").Text = "Example data";
        window.ShowTrafficRates(new(92.4, 16.8));

        Find<DataGrid>("TrafficGrid").ItemsSource = new[]
        {
            new { Address = "203.0.113.42", Scope = "Public", Download = 58.920, Upload = 8.600,
                Received = "1.82 GB", Sent = "289.40 MB" },
            new { Address = "198.51.100.71", Scope = "Public", Download = 22.480, Upload = 5.200,
                Received = "736.20 MB", Sent = "162.40 MB" },
            new { Address = "2001:db8:2::72", Scope = "Public", Download = 11.000, Upload = 3.000,
                Received = "489.80 MB", Sent = "72.68 MB" },
            new { Address = "10.0.0.12", Scope = "Local / other", Download = .268, Upload = .380,
                Received = "29.30 MB", Sent = "11.80 MB" }
        };
        Find<TextBlock>("TrafficStatus").Text = "Windows service · IPv4 and IPv6 · since capture started · VPNs and proxies may affect totals.";
        Find<DataGrid>("UsageGrid").ItemsSource = new[]
        {
            new History("Today", "30 Nov 2026", "4.86 GB", "1.32 GB", "6.18 GB"),
            new History("Yesterday", "29 Nov 2026", "8.24 GB", "2.53 GB", "10.77 GB"),
            new History("Last week", "23 Nov 2026 – 29 Nov 2026", "42.68 GB", "9.72 GB", "52.40 GB"),
            new History("This month", "01 Nov 2026 – 30 Nov 2026", "163.52 GB", "29.80 GB", "193.32 GB"),
            new History("Last month", "01 Oct 2026 – 31 Oct 2026", "189.02 GB", "34.48 GB", "223.50 GB"),
            new History("This year", "01 Jan 2026 – 30 Nov 2026", "352.54 GB", "64.28 GB", "416.82 GB"),
            new History("Lifetime", "01 Oct 2026 – 30 Nov 2026", "352.54 GB", "64.28 GB", "416.82 GB")
        };
        Find<TextBlock>("HistoryStatus").Text = "Recording since 01 Oct 2026";
        Find<DatePicker>("AppUsageFrom").SelectedDate = new DateTime(2026, 11, 1);
        Find<DatePicker>("AppUsageTo").SelectedDate = new DateTime(2026, 11, 30);
        Find<DataGrid>("AppUsageGrid").ItemsSource = new[]
        {
            new { Name = "SampleBrowser.exe", DownloadRate = "58.92 Mbps", UploadRate = "8.60 Mbps",
                Today = "1.82 GB", Month = "42.32 GB", Lifetime = "103.81 GB", Range = "42.32 GB" },
            new { Name = "SyncClient.exe", DownloadRate = "22.48 Mbps", UploadRate = "5.20 Mbps",
                Today = "736.20 MB", Month = "16.77 GB", Lifetime = "29.20 GB", Range = "16.77 GB" },
            new { Name = "MeetingDesk.exe", DownloadRate = "11.00 Mbps", UploadRate = "3.00 Mbps",
                Today = "489.80 MB", Month = "12.50 GB", Lifetime = "26.14 GB", Range = "12.50 GB" }
        };
        Find<TextBlock>("AppUsageStatus").Text = "Public IPv4/IPv6 traffic attributed to executables on this PC.";

        // Render the shipping WPF view without raising the window's Loaded event and starting capture.
        var dashboard = (UIElement)window.Content;
        window.Content = null;
        var surface = new Border { Background = window.Background, Child = dashboard, Resources = window.Resources };
        surface.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        surface.SetValue(TextElement.FontSizeProperty, window.FontSize);
        surface.SetValue(TextElement.ForegroundProperty, window.Foreground);
        surface.UseLayoutRounding = window.UseLayoutRounding;
        using var host = new HwndSource(new HwndSourceParameters("Store screenshot rendering")
        {
            Width = 1280,
            Height = 720,
            WindowStyle = 0x00800000 // WS_BORDER, without WS_VISIBLE
        });
        host.RootVisual = surface;

        string[] files = ["01-Applications.png", "02-IP-Traffic.png", "03-Usage-History.png",
            "04-Website-Blocking.png", "05-Website-Activity.png", "06-Adult-Filter-Blocks.png", "07-Application-Usage.png",
            "08-About.png"];
        for (int index = 0; index < files.Length; index++)
        {
            if (index == 7)
                views.SelectedItem = Find<TabItem>("AboutTab");
            else if (index == 6)
                views.SelectedItem = Find<TabItem>("AppUsageTab");
            else
                views.SelectedIndex = Math.Min(index, 3);
            if (index == 5)
                Find<TabControl>("WebsiteViews").SelectedItem = Find<TabItem>("AdultFilterBlocksTab");
            else if (index == 4)
                Find<TabControl>("WebsiteViews").SelectedIndex = 2;
            var size = new Size(1280, 720);
            surface.Measure(size);
            surface.Arrange(new Rect(size));
            surface.Dispatcher.Invoke(() => surface.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            if (index == 3)
            {
                window.SetAdultFilterIndicator(false);
                Find<DataGrid>("WebsiteRulesGrid").ItemsSource = new InternetTrafficMonitor.Core.WebsiteRule[]
                {
                    new("example.com", true, false),
                    new("www.example.com", false, true),
                    new("sample.example.org", false, false)
                };
                surface.Dispatcher.Invoke(() => surface.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            }
            if (index == 5)
            {
                window.SetAdultFilterIndicator(true);
                Find<DataGrid>("AdultFilterBlocksGrid").ItemsSource = new WebsiteActivityEntry[]
                {
                    new("nudity.testcategory.com", new DateTimeOffset(2026, 11, 30, 12, 5, 12, TimeSpan.Zero),
                        WebsiteActivityResult.BlockedByCloudflare, 2)
                };
                Find<TextBlock>("AdultFilterBlocksStatus").Text = "Showing 1 domain blocked by Adult Filter.";
                surface.Dispatcher.Invoke(() => surface.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            }
            if (index == 4)
            {
                window.SetAdultFilterIndicator(true);
                var sampleTime = new DateTimeOffset(2026, 11, 30, 12, 5, 18, TimeSpan.Zero);
                Find<DataGrid>("WebsiteActivityGrid").ItemsSource = new WebsiteActivityEntry[]
                {
                    new("example.net", sampleTime, WebsiteActivityResult.Resolved, 3),
                    new("nudity.testcategory.com", sampleTime.AddSeconds(-6), WebsiteActivityResult.BlockedByCloudflare, 2),
                    new("sample.example.org", sampleTime.AddSeconds(-12), WebsiteActivityResult.BlockedByRule, 1),
                    new("missing.example", sampleTime.AddSeconds(-19), WebsiteActivityResult.NoAnswer, 1)
                };
                Find<TextBlock>("WebsiteActivityStatus").Text = "Recording requests that reach the local DNS filter.";
                surface.Dispatcher.Invoke(() => surface.UpdateLayout(), DispatcherPriority.ApplicationIdle);
            }
            var bitmap = new RenderTargetBitmap(1920, 1080, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, files[index]));
            encoder.Save(file);
        }

        app.Shutdown();
        return 0;
    }

    private sealed record History(string Period, string Dates, string Download, string Upload, string Total);
}
