using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace CloudCorePcCare;

public partial class MainWindow : Window
{
    private readonly CleanupService cleanup = new();
    private readonly SummaryRow[] summary = Enum.GetValues<ScanArea>().Select(area => new SummaryRow(area)).ToArray();
    private readonly CancellationTokenSource closing = new();
    private CleanupScan? scan;
    private bool busy;
    private bool startupLoaded;

    public MainWindow()
    {
        InitializeComponent();
        Title = ProductInfo.Name;
        SummaryRows.ItemsSource = summary;
        foreach (var row in summary)
            row.PropertyChanged += OnSummarySelectionChanged;
    }

    private void WindowLoaded(object sender, RoutedEventArgs e) => UpdateSystemSnapshot();
    private void WindowClosing(object? sender, CancelEventArgs e) => closing.Cancel();

    private async void Navigate(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || e.Source != Navigation)
            return;

        OverviewPage.Visibility = Navigation.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartupPage.Visibility = Navigation.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ToolsPage.Visibility = Navigation.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
        if (Navigation.SelectedIndex == 1 && !startupLoaded)
            await LoadStartupAsync();
        if (Navigation.SelectedIndex == 0)
            UpdateSystemSnapshot();
    }

    private async void ScanClick(object sender, RoutedEventArgs e)
    {
        scan = null;
        foreach (var row in summary)
        {
            row.IsSelected = false;
            row.Reading = new ScanReading(row.Area, ScanState.Pending, "Checking…", string.Empty, []);
        }
        SetBusy(true);
        ScanStatus.Text = "Checking files, registry, Windows security and updates…";

        try
        {
            var progress = new Progress<ScanReading>(reading => summary[(int)reading.Area].Reading = reading);
            scan = await new ScanCoordinator(cleanup).ScanAsync(progress, closing.Token);
            ScanStatus.Text = "Scan complete. Open Details for the result and coverage of each check.";
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            ScanStatus.Text = $"The scan stopped. {error.Message}";
            foreach (var row in summary.Where(row => !row.HasResult))
                row.Reading = new ScanReading(row.Area, ScanState.Unavailable, "Check unavailable", "The scan stopped before this result was returned.", []);
        }
        finally
        {
            SetBusy(false);
            UpdateSystemSnapshot();
        }
    }

    private async void CleanClick(object sender, RoutedEventArgs e)
    {
        if (scan is not { } reviewedScan)
            return;

        var categories = SelectedCategories();
        var eligibleFiles = reviewedScan.Files.Where(file => categories.Contains(file.Category)).ToArray();
        if (eligibleFiles.Length == 0)
            return;

        var review = new ReviewWindow(eligibleFiles, categories, chooseSources: true) { Owner = this };
        if (review.ShowDialog() != true)
            return;

        categories = review.SelectedCategories();
        var selected = reviewedScan.Categories.Where(group => categories.Contains(group.Category)).ToArray();
        if (selected.Length == 0)
            return;
        var count = selected.Sum(group => group.FileCount);
        var bytes = selected.Sum(group => group.Bytes);
        var names = string.Join(", ", selected.Select(group => CategoryName(group.Category)));
        var answer = MessageBox.Show(this,
            $"Permanently remove {count:N0} scanned files ({FormatBytes(bytes)})?\n\n{names}",
            "Confirm cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        ScanStatus.Text = "Removing selected files…";
        try
        {
            var result = await Task.Run(() => cleanup.Clean(reviewedScan, categories, closing.Token));
            var action = result.WasCanceled ? "Cleanup stopped." : "Cleanup complete.";
            ScanStatus.Text = $"{action} Removed {result.DeletedCount:N0} files ({FormatBytes(result.DeletedBytes)}).";
            if (result.SkippedCount != 0)
                ScanStatus.Text += $" Skipped {result.SkippedCount:N0} files that were locked, changed, missing, or no longer safe to remove.";
            ScanStatus.Text += " Scan again for current file results.";
        }
        catch (Exception error)
        {
            ScanStatus.Text = $"Cleanup stopped. Scan again to see what remains. {error.Message}";
        }
        finally
        {
            scan = null;
            foreach (var row in summary.Where(row => row.CanClean))
            {
                row.IsSelected = false;
                row.Reading = new ScanReading(row.Area, ScanState.Pending, "Scan to refresh", string.Empty, []);
            }
            SetBusy(false);
            UpdateSystemSnapshot();
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        ScanButton.IsEnabled = !value;
        ScanProgressBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in summary)
            row.CanSelect = !value && row.CanClean &&
                scan?.Categories.Any(group => SummaryRow.AreaFor(group.Category) == row.Area && group.FileCount > 0) == true;
        UpdateSelection();
    }

    private void OnSummarySelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SummaryRow.IsSelected))
            UpdateSelection();
    }

    private CleanupCategory[] SelectedCategories() =>
        scan?.Categories.Where(group => summary[(int)SummaryRow.AreaFor(group.Category)].IsSelected && group.FileCount > 0)
            .Select(group => group.Category).ToArray() ?? [];

    private void UpdateSelection()
    {
        var categories = SelectedCategories();
        var selected = scan?.Categories.Where(group => categories.Contains(group.Category)).ToArray() ?? [];
        var count = selected.Sum(group => group.FileCount);
        ReviewButton.IsEnabled = !busy && scan?.Files.Count > 0;
        CleanButton.IsEnabled = !busy && count > 0;
        SelectionSummary.Text = busy ? "Working…" : count == 0 ? "Nothing selected"
            : $"{count:N0} selected  ·  {FormatBytes(selected.Sum(group => group.Bytes))}";
    }

    private void ReviewFiles(object sender, RoutedEventArgs e)
    {
        if (scan is { } result)
            new ReviewWindow(result.Files, SelectedCategories()) { Owner = this }.ShowDialog();
    }

    private void ShowScanDetails(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SummaryRow row } && row.HasResult)
            new ScanDetailsWindow(row) { Owner = this }.ShowDialog();
    }

    private async void RefreshStartup(object sender, RoutedEventArgs e) => await LoadStartupAsync();

    private async Task LoadStartupAsync()
    {
        startupLoaded = true;
        RefreshStartupButton.IsEnabled = false;
        StartupStatus.Text = "Loading entries…";
        try
        {
            var inventory = await Task.Run(WindowsTools.ReadStartupEntries);
            StartupGrid.ItemsSource = inventory.Entries;
            StartupStatus.Text = $"{inventory.Entries.Count:N0} registered entries";
            if (inventory.UnreadableSources != 0)
                StartupStatus.Text += $" · {inventory.UnreadableSources:N0} sources unavailable";
        }
        catch (Exception error)
        {
            StartupStatus.Text = $"Could not load startup entries. {error.Message}";
        }
        finally
        {
            RefreshStartupButton.IsEnabled = true;
        }
    }

    private void OpenTool(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<WindowsTool>(tag, out var tool))
            return;
        try
        {
            WindowsTools.Open(tool);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open Windows Settings. {error.Message}", ProductInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ShowAbout(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void UpdateSystemSnapshot()
    {
        if (Path.GetPathRoot(Environment.SystemDirectory) is { } root)
        {
            try
            {
                var systemDrive = new DriveInfo(root);
                DiskFree.Text = FormatBytes(systemDrive.AvailableFreeSpace);
                DiskDetail.Text = $"{systemDrive.Name}  ·  {FormatBytes(systemDrive.TotalSize)} total";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                DiskDetail.Text = "System drive information unavailable";
            }
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory))
        {
            MemoryLoad.Text = $"{memory.Load}%";
            MemoryDetail.Text = $"{FormatBytes((long)memory.AvailablePhysical)} available  ·  {FormatBytes((long)memory.TotalPhysical)} total";
        }
        else
        {
            MemoryDetail.Text = "Physical memory information unavailable";
        }
    }

    internal static string CategoryName(CleanupCategory category) => category switch
    {
        CleanupCategory.TemporaryFiles => "Temporary files",
        CleanupCategory.ChromeCache => "Google Chrome cache",
        CleanupCategory.EdgeCache => "Microsoft Edge cache",
        CleanupCategory.RecentItems => "Windows Recent Items",
        CleanupCategory.InvalidShortcuts => "Invalid shortcuts",
        _ => category.ToString()
    };

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value.ToString(unit == 0 ? "N0" : "0.##")} {units[unit]}";
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}
