using System.Security.Principal;
using System.Windows;

namespace CloudCoreSipClient;

public partial class App : Application
{
    private EventWaitHandle? activationEvent;
    private RegisteredWaitHandle? activationWait;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool startInTray = e.Args.Contains("--startup", StringComparer.Ordinal);
        bool connectSavedAccount = !e.Args.Contains("--no-autoconnect", StringComparer.Ordinal);

        using var identity = WindowsIdentity.GetCurrent();
        string name = $@"Local\CloudCoreSoft.CloudCoreSipClient.{identity.User!.Value}";
        activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool createdNew);
        if (!createdNew)
        {
            if (!startInTray)
                activationEvent.Set();
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        activationWait = ThreadPool.RegisterWaitForSingleObject(activationEvent,
            (_, _) => Dispatcher.InvokeAsync(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);

        if (!startInTray)
            window.ShowFromTray();
        await window.LoadAccountAsync(connectSavedAccount);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationWait?.Unregister(null);
        activationEvent?.Dispose();
        base.OnExit(e);
    }
}
