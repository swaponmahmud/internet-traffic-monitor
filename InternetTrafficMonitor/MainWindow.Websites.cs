using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class MainWindow
{
    private WebsiteFilterState _websiteState = new(false, []);
    private WebsiteActivityEntry[] _websiteActivity = [];
    private WebsiteActivityEntry[] _adultFilterBlocks = [];
    private bool _applyingWebsitePolicy;
    private bool _readingWebsiteActivity;

    private void WebsiteTab_Loaded(object sender, RoutedEventArgs e) => RefreshWebsiteFilter();

    private void RefreshWebsiteFilter()
    {
        try
        {
            _websiteState = WebsiteFilter.Read();
            WebsiteRulesGrid.ItemsSource = _websiteState.Rules.OrderBy(rule => rule.Domain).ToArray();
            SetAdultFilterIndicator(_websiteState.AdultEnabled);
            bool hasSavedDns = _websiteState.Adapters is { Length: > 0 };
            bool hasBlocks = _websiteState.Rules.Any(rule => !rule.Allowed);
            WebsiteDnsButton.Content = hasSavedDns ? "Restore original DNS" : "Resume manual blocks";
            WebsiteDnsButton.Visibility = !_websiteState.AdultEnabled && (hasSavedDns || hasBlocks)
                ? Visibility.Visible : Visibility.Collapsed;
            AdultFilterButton.IsEnabled = !_applyingWebsitePolicy && _websiteSchedule is null;
            AdultFilterButton.ToolTip = _websiteSchedule is null
                ? "Toggle adult-site and malware filtering for Windows DNS"
                : "Change or disable the schedule in Website Blocking → Schedule.";
            WebsiteControls.IsEnabled = !_applyingWebsitePolicy;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                             or System.Security.SecurityException)
        {
            WebsiteStatus.Text = "Windows website filter settings could not be read.";
            AdultFilterButton.IsEnabled = false;
            WebsiteControls.IsEnabled = false;
        }
    }

    internal void SetAdultFilterIndicator(bool enabled)
    {
        AdultFilterButton.Content = enabled ? "Adult Filter · ON" : "Adult Filter · OFF";
        AdultFilterButton.Tag = enabled ? "On" : "Off";
    }

    private async void WebsiteActivity_Loaded(object sender, RoutedEventArgs e) => await RefreshWebsiteActivityAsync();

    private async void AdultFilterBlocks_Click(object sender, RoutedEventArgs e)
    {
        Views.SelectedItem = WebsiteBlockingTab;
        WebsiteViews.SelectedItem = AdultFilterBlocksTab;
        await RefreshWebsiteActivityAsync();
    }

    private bool WebsiteReportIsVisible => IsVisible && (WebsiteActivityGrid.IsVisible || AdultFilterBlocksGrid.IsVisible);

    private async Task RefreshWebsiteActivityAsync()
    {
        if (_closed || _readingWebsiteActivity || !WebsiteReportIsVisible)
            return;
        _readingWebsiteActivity = true;
        try
        {
            var report = await CaptureServiceClient.ReadWebsiteActivityAsync();
            if (_closed || !WebsiteReportIsVisible)
                return;
            var entries = report.Entries ?? [];
            if (!_websiteActivity.SequenceEqual(entries))
            {
                _websiteActivity = entries;
                WebsiteActivityGrid.ItemsSource = _websiteActivity;
                ApplyWebsiteActivityFilter();
            }
            WebsiteActivityStatus.Text = report.Status;
            var blocks = report.AdultFilterBlocks ?? entries.Where(entry => entry.Result == WebsiteActivityResult.BlockedByCloudflare).ToArray();
            if (!_adultFilterBlocks.SequenceEqual(blocks))
            {
                _adultFilterBlocks = blocks;
                AdultFilterBlocksGrid.ItemsSource = blocks;
                ApplyAdultBlockFilters();
            }
            AdultFilterBlocksStatus.Text = report.AdultFilterBlocksStatus ?? report.Status;
        }
        finally { _readingWebsiteActivity = false; }
    }

    private void WebsiteBlockedOnly_Changed(object sender, RoutedEventArgs e) => ApplyWebsiteActivityFilter();

    private void ApplyWebsiteActivityFilter()
    {
        if (WebsiteActivityGrid?.ItemsSource is { } entries)
            CollectionViewSource.GetDefaultView(entries).Filter =
                WebsiteBlockedOnly.IsChecked == true ? item => item is WebsiteActivityEntry { IsBlocked: true } : null;
    }

    private async void AdultFilter_Click(object sender, RoutedEventArgs e)
    {
        bool enable = !_websiteState.AdultEnabled;
        if (enable && MessageBox.Show(this,
                "Send Windows DNS queries to Cloudflare Families to filter adult sites and malware?\n\n" +
                "The filter applies across Windows accounts. Activity keeps recent DNS requests in memory. " +
                "The most recent 500 domains blocked by Adult Filter stay on this PC until you reset filters. " +
                "Only the Windows account approving this change can view the lists. Allowed websites use your previous resolver.",
                "Enable Adult Filter", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            != MessageBoxResult.Yes)
            return;

        AdultFilterNotice.Text = "Applying Windows DNS policy…";
        await ChangeWebsiteFilterAsync([enable ? "adult-on" : "adult-off"],
            enable ? "Adult Filter enabled through Cloudflare Families." : "Original Windows DNS restored. Website blocks are paused.");
        if (!_closed)
            AdultFilterNotice.Text = WebsiteStatus.Text;
    }

    private async void WebsiteDns_Click(object sender, RoutedEventArgs e)
    {
        if (_websiteState.Adapters is { Length: > 0 })
            await ChangeWebsiteFilterAsync(["adult-off"], "Original Windows DNS restored. Website blocks are paused.");
        else
            await ChangeWebsiteFilterAsync(["manual-on"], "Saved manual website blocks are active.");
    }

    private async void WebsiteBlock_Click(object sender, RoutedEventArgs e) => await AddWebsiteAsync(allowed: false);
    private async void WebsiteAllow_Click(object sender, RoutedEventArgs e) => await AddWebsiteAsync(allowed: true);

    private async Task AddWebsiteAsync(bool allowed)
    {
        string? domain = WebsiteFilter.NormalizeDomain(WebsiteInput.Text);
        if (domain is null)
        {
            WebsiteStatus.Text = "Enter a website domain, for example example.com.";
            return;
        }

        bool subdomains = WebsiteSubdomains.IsChecked == true;
        string scope = subdomains ? $"{domain} and its subdomains" : domain;
        string action = allowed ? "Allow" : "Block";
        string dnsNotice = !allowed && !_websiteState.AdultEnabled && _websiteState.ManualFilteringPaused &&
            _websiteState.Rules.Any(rule => !rule.Allowed)
            ? "This also resumes the saved manual blocks."
            : "While filtering is active, connected adapters use the app's local DNS service.";
        if (MessageBox.Show(this, $"{action} {scope} in Windows DNS for this PC?\n\n" + dnsNotice,
                $"{action} website", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            != MessageBoxResult.Yes)
            return;

        bool saved = await ChangeWebsiteFilterAsync(
            [allowed ? "allow" : "block", domain, subdomains ? "subdomains" : "domain"],
            $"{action} rule saved for {scope}.");
        if (saved)
            WebsiteInput.Clear();
    }

    private async void WebsiteRemove_Click(object sender, RoutedEventArgs e)
    {
        if (WebsiteRulesGrid.SelectedItem is WebsiteRule rule)
            await ChangeWebsiteFilterAsync(["remove", rule.Domain], $"Removed the rule for {rule.Domain}.");
        else
            WebsiteStatus.Text = "Select a website rule to remove.";
    }

    private async void WebsiteReset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Remove the Adult Filter and all website rules created by this app?",
                "Reset website filters", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes)
            await ChangeWebsiteFilterAsync(["reset"], "Website filters removed. Windows is using its original DNS policy.");
    }

    private async Task<bool> ChangeWebsiteFilterAsync(string[] arguments, string success)
    {
        if (_applyingWebsitePolicy)
            return false;

        _applyingWebsitePolicy = true;
        AdultFilterButton.IsEnabled = false;
        WebsiteControls.IsEnabled = false;
        WebsiteStatus.Text = "Applying Windows DNS policy…";
        try
        {
            int result = await RunElevatedAsync(["--website-filter", .. arguments]);
            WebsiteStatus.Text = (WebsiteFilterResult)result switch
            {
                WebsiteFilterResult.Success => success,
                WebsiteFilterResult.InvalidDomain => "Windows rejected this domain.",
                WebsiteFilterResult.ConflictingRule => "A rule for this domain already exists. Remove it before adding another.",
                WebsiteFilterResult.NoConnectedAdapter => "Windows did not find a connected network adapter to filter.",
                WebsiteFilterResult.BlockResponderUnavailable => "The Windows capture service could not answer local DNS. Check that the service is running and port 53 is available.",
                WebsiteFilterResult.FamilyDnsUnavailable => "Cloudflare Families did not respond as expected on this network. Adult Filter was left off.",
                WebsiteFilterResult.WindowsResolverBypassed => "Windows did not use the local filter. Previous settings were restored.",
                WebsiteFilterResult.DnsRestoreIncomplete => "DNS could not be restored on every adapter. Reconnect the adapter and select Restore original DNS in Rules.",
                _ => "Windows could not apply and verify the website filter change."
            };
            return result == 0;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            WebsiteStatus.Text = "Administrator approval was cancelled.";
            return false;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            WebsiteStatus.Text = "Windows could not start the website filter command.";
            return false;
        }
        finally
        {
            _applyingWebsitePolicy = false;
            if (!_closed)
            {
                RefreshWebsiteFilter();
                await RefreshWebsiteActivityAsync();
            }
        }
    }
}
