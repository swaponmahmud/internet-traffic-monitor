using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using InternetTrafficMonitor.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace InternetTrafficMonitor;

public partial class MainWindow
{
    private readonly DashboardPreferences _preferences = DashboardPreferences.Read();
    private readonly HashSet<string> _knownApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ApplicationAlert> _appAlerts = [];
    private ApplicationTraffic[] _liveApps = [];
    private ApplicationUsage[] _appHistory = [];
    private ApplicationUsageRow[] _shownAppUsage = [];
    private long? _lastAppHistoryRead;
    private bool _readingAppUsage, _changingBandwidth, _changingSchedule;
    private WebsiteSchedule? _websiteSchedule;

    private void InitializeExtendedTools()
    {
        var now = DateTime.Today;
        var first = new DateTime(now.Year, now.Month, 1);
        AppUsageFrom.SelectedDate = ReportFrom.SelectedDate = first;
        AppUsageTo.SelectedDate = ReportTo.SelectedDate = now;
        if (_preferences.BillingDay is < 1 or > 31)
            _preferences.BillingDay = 1;
        if (_preferences.LimitGb is < 0 or > 1_000_000)
            _preferences.LimitGb = 0;
        BudgetDay.Text = _preferences.BillingDay.ToString(CultureInfo.CurrentCulture);
        BudgetLimit.Text = _preferences.LimitGb.ToString(CultureInfo.CurrentCulture);
        AppAlertsEnabled.IsChecked = _preferences.NewAppAlerts;
        _knownApps.UnionWith((_preferences.KnownExecutables ?? []).Take(4096));
        ReadWebsiteSchedule(loadEditor: true);
    }

    private async Task RefreshAppUsageAsync(bool force = false)
    {
        if (_closed || _readingAppUsage || (!force && (!IsVisible || Views.SelectedItem != AppUsageTab ||
            (_lastAppHistoryRead is long previous && Stopwatch.GetElapsedTime(previous) < TimeSpan.FromSeconds(10)))))
            return;
        if (!TryGetDates(AppUsageFrom, AppUsageTo, out var first, out var last))
        {
            AppUsageStatus.Text = "Select a valid start and end date.";
            return;
        }
        _readingAppUsage = true;
        _lastAppHistoryRead = Stopwatch.GetTimestamp();
        try
        {
            var result = await CaptureServiceClient.ReadApplicationUsageAsync(first, last);
            if (_closed)
                return;
            if (result.Available)
                _appHistory = result.Rows;
            AppUsageStatus.Text = result.Status;
            ShowAppUsage();
        }
        finally { _readingAppUsage = false; }
    }

    private void OnApplicationTraffic(IReadOnlyList<ApplicationTraffic>? apps)
    {
        _liveApps = apps?.ToArray() ?? [];
        if (Views.SelectedItem == AppUsageTab)
            ShowAppUsage();
        if (!_preferences.NewAppAlerts || apps is null)
            return;
        var fresh = apps.Where(app => _knownApps.Add(app.Path)).ToArray();
        if (fresh.Length == 0)
            return;
        foreach (var app in fresh)
            _appAlerts.Insert(0, new(DateTime.Now, app.Path, app.RemoteAddress));
        if (_appAlerts.Count > 100)
            _appAlerts.RemoveRange(100, _appAlerts.Count - 100);
        AppAlertsGrid.ItemsSource = _appAlerts.ToArray();
        _preferences.KnownExecutables = _knownApps.TakeLast(4096).ToArray();
        if (SavePreferences(out _))
            _taskbar?.Notify("New application traffic", fresh.Length == 1
                ? $"{Path.GetFileName(fresh[0].Path)} contacted {fresh[0].RemoteAddress}."
                : $"{fresh.Length} new applications used public internet traffic.");
    }

    private void ShowAppUsage()
    {
        string search = AppUsageSearch.Text.Trim();
        var live = _liveApps.ToDictionary(row => row.Path, StringComparer.OrdinalIgnoreCase);
        var historical = _appHistory.ToDictionary(row => row.Path, StringComparer.OrdinalIgnoreCase);
        var rows = live.Keys.Concat(historical.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => path.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(path => live.GetValueOrDefault(path)?.Rate.TotalMbps ?? 0)
            .ThenByDescending(path => Total(historical.GetValueOrDefault(path)?.Range ?? default))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new ApplicationUsageRow(path, live.GetValueOrDefault(path)?.Rate ?? default,
                historical.GetValueOrDefault(path))).ToArray();
        if (_shownAppUsage.SequenceEqual(rows))
            return;
        string? selection = (AppUsageGrid.SelectedItem as ApplicationUsageRow)?.Path;
        _shownAppUsage = rows;
        AppUsageGrid.ItemsSource = rows;
        AppUsageGrid.SelectedItem = rows.FirstOrDefault(row => StringComparer.OrdinalIgnoreCase.Equals(row.Path, selection));
    }

    private async void RefreshAppUsage_Click(object sender, RoutedEventArgs e) => await RefreshAppUsageAsync(force: true);
    private void AppUsageSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (AppUsageGrid is not null)
            ShowAppUsage();
    }

    private async void SetBandwidthLimit_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(AppBandwidthLimit.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out decimal megabits) ||
            megabits is < 0.01m or > 4000)
        {
            AppUsageStatus.Text = "Enter an upload cap between 0.01 and 4,000 Mbps.";
            return;
        }
        await ChangeBandwidthLimitAsync((uint)Math.Round(megabits * 1_000_000m));
    }

    private async void RemoveBandwidthLimit_Click(object sender, RoutedEventArgs e) => await ChangeBandwidthLimitAsync(0);

    private async Task ChangeBandwidthLimitAsync(uint bitsPerSecond)
    {
        if (_changingBandwidth)
            return;
        if (AppUsageGrid.SelectedItem is not ApplicationUsageRow row)
        {
            AppUsageStatus.Text = "Select an executable in App Usage.";
            return;
        }
        _changingBandwidth = true;
        try
        {
            int result = await RunElevatedAsync("--bandwidth-limit", row.Path, bitsPerSecond.ToString(CultureInfo.InvariantCulture));
            AppUsageStatus.Text = result switch
            {
                0 when bitsPerSecond == 0 => $"Upload cap removed for {row.Name}.",
                0 => $"Windows QoS set the upload cap for {row.Name}.",
                51 => "Windows QoS policy commands are unavailable on this PC.",
                52 => "Windows could not use the selected executable or cap.",
                _ => "Windows did not apply the QoS policy. Check administrator or enterprise policy settings."
            };
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            AppUsageStatus.Text = "Administrator approval was cancelled.";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            AppUsageStatus.Text = "Windows could not start the bandwidth policy command.";
        }
        finally { _changingBandwidth = false; }
    }

    private async void SaveBudget_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(BudgetLimit.Text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out decimal limit)
            || limit is < 0 or > 1_000_000 || !int.TryParse(BudgetDay.Text, out int day) || day is < 1 or > 31)
        {
            BudgetStatus.Text = "Enter a limit from 0 to 1,000,000 GB and a billing day from 1 to 31.";
            return;
        }
        if (_preferences.LimitGb != limit || _preferences.BillingDay != day)
            _preferences.LastAlertLevel = 0;
        _preferences.LimitGb = limit;
        _preferences.BillingDay = day;
        if (!SavePreferences(out string error))
        {
            BudgetStatus.Text = error;
            return;
        }
        await RefreshBudgetAsync();
    }

    private async Task RefreshBudgetAsync()
    {
        decimal limit = _preferences.LimitGb;
        if (limit <= 0)
        {
            BudgetProgress.Value = 0;
            BudgetStatus.Text = "Monthly data alerts are off.";
            return;
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        var start = BillingCycle.Start(today, _preferences.BillingDay);
        try
        {
            long bytes = await Task.Run(() => _historyStore.ReadDays(start, today).Sum(day => Total(day.Bytes)));
            if (_closed || limit != _preferences.LimitGb || start != BillingCycle.Start(today, _preferences.BillingDay))
                return;
            decimal used = bytes / 1_000_000_000m;
            BudgetProgress.Value = (double)Math.Min(100m, used / limit * 100);
            BudgetStatus.Text = $"{used:0.00} / {limit:0.##} GB since {start:dd MMM yyyy}. PC adapter totals include LAN usage.";
            if (_preferences.LastAlertCycle != start)
            {
                _preferences.LastAlertCycle = start;
                _preferences.LastAlertLevel = 0;
            }
            int level = BillingCycle.AlertLevel(bytes, limit);
            if (level > _preferences.LastAlertLevel && _taskbar is not null)
            {
                _preferences.LastAlertLevel = level;
                SavePreferences(out _);
                _taskbar.Notify("Monthly data limit", $"This billing period has reached the {level}% threshold.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            BudgetStatus.Text = "Monthly usage could not be read. Retrying with the next usage sample.";
        }
    }

    private void AppAlertsEnabled_Click(object sender, RoutedEventArgs e)
    {
        _preferences.NewAppAlerts = AppAlertsEnabled.IsChecked == true;
        _knownApps.UnionWith(_liveApps.Select(app => app.Path));
        _preferences.KnownExecutables = _knownApps.TakeLast(4096).ToArray();
        if (!SavePreferences(out string error))
            MessageBox.Show(this, error, "Application alerts", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void AlertBlock_Click(object sender, RoutedEventArgs e)
    {
        if (AppAlertsGrid.SelectedItem is ApplicationAlert alert)
            await ChangeRuleAsync(alert.Path, Path.GetFileName(alert.Path), block: true);
    }

    private bool SavePreferences(out string error)
    {
        try { _preferences.Save(); error = ""; return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = "Windows could not save the dashboard preferences.";
            return false;
        }
    }

    private async void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetDates(ReportFrom, ReportTo, out var first, out var last))
        {
            ReportStatus.Text = "Select a valid start and end date.";
            return;
        }
        int type = ReportType.SelectedIndex;
        var dialog = new SaveFileDialog
        {
            FileName = $"internet-traffic-{first:yyyy-MM-dd}-{last:yyyy-MM-dd}.csv",
            Filter = "CSV report (*.csv)|*.csv", DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        ReportExportButton.IsEnabled = false;
        try
        {
            string[] rows;
            string header;
            switch (type)
            {
                case 1:
                    var usage = await CaptureServiceClient.ReadApplicationUsageAsync(first, last);
                    if (!usage.Available)
                    {
                        ReportStatus.Text = usage.Status;
                        return;
                    }
                    header = "Executable,From,Through,Download bytes,Upload bytes,Total bytes";
                    rows = usage.Rows.Where(row => row.Range != default).Select(row => Csv(row.Path,
                        DateText(first), DateText(last), Count(row.Range.Download), Count(row.Range.Upload), Count(Total(row.Range)))).ToArray();
                    break;
                case 2:
                    var activity = await CaptureServiceClient.ReadWebsiteActivityAsync();
                    if (activity.Entries is null)
                    {
                        ReportStatus.Text = activity.Status;
                        return;
                    }
                    header = "Domain,Last blocked,Block requests,Result";
                    rows = (activity.AdultFilterBlocks ?? []).Where(row => IsInRange(row, first, last))
                        .Select(row => Csv(row.Domain, row.LastSeen.ToLocalTime().ToString("o", CultureInfo.InvariantCulture),
                            Count(row.Requests), row.Outcome)).ToArray();
                    break;
                default:
                    var days = await Task.Run(() => _historyStore.ReadDays(first, last));
                    header = "Date,Download bytes,Upload bytes,Total bytes";
                    rows = days.Select(row => Csv(DateText(row.Date), Count(row.Bytes.Download), Count(row.Bytes.Upload),
                        Count(Total(row.Bytes)))).ToArray();
                    break;
            }
            await File.WriteAllLinesAsync(dialog.FileName, rows.Prepend(header), new UTF8Encoding(true));
            ReportStatus.Text = $"Saved {rows.Length} row(s) to {dialog.FileName}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            ReportStatus.Text = "The report could not be exported. Check the selected file location.";
        }
        finally { ReportExportButton.IsEnabled = true; }
    }

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        RunDiagnosticsButton.IsEnabled = false;
        DiagnosticsGrid.ItemsSource = new[] { new NetworkDiagnostic("Network", "Checking DNS and gateway…") };
        try { DiagnosticsGrid.ItemsSource = await NetworkDiagnostics.RunAsync(); }
        catch (NetworkInformationException)
        {
            DiagnosticsGrid.ItemsSource = new[] { new NetworkDiagnostic("Network", "Windows network details are unavailable.") };
        }
        finally { RunDiagnosticsButton.IsEnabled = true; }
    }

    private void ReadWebsiteSchedule(bool loadEditor = false)
    {
        try
        {
            var schedule = WebsiteSchedule.Read();
            if (!loadEditor && Equals(_websiteSchedule, schedule))
            {
                if (schedule is not null)
                    WebsiteScheduleStatus.Text = schedule.ReadStatus();
                return;
            }
            _websiteSchedule = schedule;
            if (loadEditor && schedule is not null)
            {
                foreach (var day in WebsiteScheduleDays.Children.OfType<CheckBox>())
                    day.IsChecked = (schedule.Days & (1 << int.Parse((string)day.Tag, CultureInfo.InvariantCulture))) != 0;
                WebsiteScheduleStart.Text = TimeOnly.MinValue.AddMinutes(schedule.StartMinutes).ToString("HH:mm");
                WebsiteScheduleEnd.Text = TimeOnly.MinValue.AddMinutes(schedule.EndMinutes).ToString("HH:mm");
            }
            WebsiteScheduleStatus.Text = schedule?.ReadStatus() ?? "Schedule is off.";
            RefreshWebsiteFilter();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or System.Security.SecurityException)
        {
            WebsiteScheduleStatus.Text = "The Windows filter schedule could not be read.";
        }
    }

    private void PollWebsiteSchedule()
    {
        ReadWebsiteSchedule();
        if (_websiteSchedule is not null && !_applyingWebsitePolicy)
        {
            try
            {
                bool active = WebsiteFilter.Read().AdultEnabled;
                if (active != _websiteState.AdultEnabled)
                    RefreshWebsiteFilter();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                or System.Security.SecurityException) { }
        }
    }

    private async void SaveWebsiteSchedule_Click(object sender, RoutedEventArgs e)
    {
        int days = WebsiteScheduleDays.Children.OfType<CheckBox>().Where(check => check.IsChecked == true)
            .Sum(check => 1 << int.Parse((string)check.Tag, CultureInfo.InvariantCulture));
        if (!TimeOnly.TryParseExact(WebsiteScheduleStart.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(WebsiteScheduleEnd.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
            !WebsiteSchedule.IsValid(days, Minutes(start), Minutes(end)))
        {
            WebsiteScheduleStatus.Text = "Select at least one day and enter two different times in HH:mm format.";
            return;
        }
        if (MessageBox.Show(this, "Let the Windows service enable Adult Filter during these hours? " +
            "Applicable DNS queries go to Cloudflare Families while filtering is active. The approving Windows account can see recent blocked domains.",
            "Save Adult Filter schedule", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await ChangeWebsiteScheduleAsync(Count(days), Count(Minutes(start)), Count(Minutes(end)));
    }

    private async void DisableWebsiteSchedule_Click(object sender, RoutedEventArgs e) =>
        await ChangeWebsiteScheduleAsync("off");

    private async Task ChangeWebsiteScheduleAsync(params string[] values)
    {
        if (_changingSchedule)
            return;
        _changingSchedule = true;
        try
        {
            int result = await RunElevatedAsync(["--website-schedule", .. values]);
            ReadWebsiteSchedule(loadEditor: true);
            if (result != 0)
                WebsiteScheduleStatus.Text = "Windows did not save the schedule.";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            WebsiteScheduleStatus.Text = "Administrator approval was cancelled.";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            WebsiteScheduleStatus.Text = "Windows could not start the schedule command.";
        }
        finally { _changingSchedule = false; }
    }

    private void AdultBlockFilter_Changed(object sender, RoutedEventArgs e) => ApplyAdultBlockFilters();

    private void ApplyAdultBlockFilters()
    {
        if (AdultFilterBlocksGrid?.ItemsSource is not { } rows)
            return;
        string domain = AdultBlockSearch.Text.Trim();
        var first = DateOnly.FromDateTime(AdultBlockFrom.SelectedDate ?? DateTime.MinValue);
        var last = DateOnly.FromDateTime(AdultBlockTo.SelectedDate ?? DateTime.MaxValue);
        CollectionViewSource.GetDefaultView(rows).Filter = item => item is WebsiteActivityEntry entry &&
            entry.Domain.Contains(domain, StringComparison.OrdinalIgnoreCase) && IsInRange(entry, first, last);
    }

    private static int Minutes(TimeOnly time) => time.Hour * 60 + time.Minute;
    private static bool IsInRange(WebsiteActivityEntry entry, DateOnly first, DateOnly last)
    {
        DateOnly day = DateOnly.FromDateTime(entry.LocalTime);
        return day >= first && day <= last;
    }

    private static bool TryGetDates(DatePicker from, DatePicker through, out DateOnly first, out DateOnly last)
    {
        first = DateOnly.FromDateTime(from.SelectedDate ?? DateTime.MinValue);
        last = DateOnly.FromDateTime(through.SelectedDate ?? DateTime.MaxValue);
        return from.SelectedDate.HasValue && through.SelectedDate.HasValue && first <= last;
    }

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Count(long count) => count.ToString(CultureInfo.InvariantCulture);
    private static long Total(TrafficBytes bytes) => bytes.Download + bytes.Upload;
    private static string Csv(params string[] fields) => string.Join(',', fields.Select(field =>
    {
        string safe = field.Length != 0 && "=+-@\t\r\n".Contains(field[0]) ? "'" + field : field;
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }));

    private sealed record ApplicationAlert(DateTime Time, string Path, string Remote);

    private sealed record ApplicationUsageRow(string Path, TrafficRates Rate, ApplicationUsage? Usage)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public string DownloadRate => TrafficRateDisplay.Format(Rate.DownloadMbps);
        public string UploadRate => TrafficRateDisplay.Format(Rate.UploadMbps);
        public string Today => FormatBytes(Total(Usage?.Today ?? default));
        public string Month => FormatBytes(Total(Usage?.ThisMonth ?? default));
        public string Lifetime => FormatBytes(Total(Usage?.Lifetime ?? default));
        public string Range => FormatBytes(Total(Usage?.Range ?? default));
    }
}
