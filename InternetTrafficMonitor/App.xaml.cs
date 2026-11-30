using System.Windows;
using System.Globalization;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class App : Application
{
    internal const int FirewallExitBase = 20;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--bandwidth-limit", var executable, var rate])
        {
            Shutdown(uint.TryParse(rate, NumberStyles.None, CultureInfo.InvariantCulture, out uint bits)
                ? BandwidthPolicy.SetAsync(executable, bits).GetAwaiter().GetResult() : 52);
            return;
        }
        if (e.Args is ["--website-schedule", "off"])
        {
            Shutdown((int)WebsiteSchedule.ChangeAsync().GetAwaiter().GetResult());
            return;
        }
        if (e.Args is ["--website-schedule", var days, var start, var end])
        {
            Shutdown(int.TryParse(days, out int mask) && int.TryParse(start, out int first) && int.TryParse(end, out int last) &&
                WebsiteSchedule.IsValid(mask, first, last) ?
                (int)WebsiteSchedule.ChangeAsync(mask, first, last).GetAwaiter().GetResult() : (int)WebsiteFilterResult.Failed);
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] == "--website-filter")
        {
            var result = e.Args switch
            {
                [_, "adult-on" or "adult-off" or "manual-on" or "reset"] =>
                    WebsiteFilter.ChangeAsync(e.Args[1]).GetAwaiter().GetResult(),
                [_, "remove", var domain] =>
                    WebsiteFilter.ChangeAsync("remove", domain).GetAwaiter().GetResult(),
                [_, "block" or "allow", var domain, "domain" or "subdomains"] =>
                    WebsiteFilter.ChangeAsync(e.Args[1], domain, e.Args[3] == "subdomains").GetAwaiter().GetResult(),
                _ => WebsiteFilterResult.InvalidDomain
            };
            Shutdown((int)result);
            return;
        }

        if (e.Args is [string command, string path] && command is "--block-outbound" or "--remove-outbound-block")
        {
            var result = FirewallRules.SetBlock(path, command == "--block-outbound");
            Shutdown(result == FirewallWriteResult.Success ? 0 : FirewallExitBase + (int)result);
            return;
        }

        bool openTraffic = e.Args is ["--ip-traffic"];
        if (e.Args.Length > 0 && !openTraffic)
        {
            Shutdown(1);
            return;
        }

        new MainWindow(openTraffic).Show();
    }
}
