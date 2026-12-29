using System.Windows;
using System.Globalization;
using System.Security.Principal;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class App : Application
{
    internal const int FirewallExitBase = 20;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _activationWait;

    protected override async void OnStartup(StartupEventArgs e)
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
        bool startInTray = e.Args is ["--startup"];
        if (e.Args.Length > 0 && !openTraffic && !startInTray)
        {
            Shutdown(1);
            return;
        }

        // The elevated capture fallback can replace an unelevated dashboard.
        if (!openTraffic)
        {
            using var identity = WindowsIdentity.GetCurrent();
            string name = $@"Local\CloudCoreSoft.InternetTrafficMonitor.{identity.User!.Value}";
            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool createdNew);
            if (!createdNew)
            {
                if (!startInTray)
                    _activationEvent.Set();
                Shutdown();
                return;
            }
        }

        var window = new MainWindow(openTraffic);
        MainWindow = window;
        if (_activationEvent is not null)
        {
            _activationWait = ThreadPool.RegisterWaitForSingleObject(_activationEvent,
                (_, _) => Dispatcher.InvokeAsync(window.ShowDashboard), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        if (!openTraffic)
            _ = window.CheckForUpdatesAtStartupAsync();
        if (startInTray)
            await window.StartInTrayAsync();
        else
            window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activationWait?.Unregister(null);
        _activationEvent?.Dispose();
        base.OnExit(e);
    }
}
