using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using CloudCoreArchiveManager.Updates;

namespace CloudCoreArchiveManager;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--default-apps"])
        {
            try { OpenWindowsDefaultApps(); }
            catch (Win32Exception error)
            {
                MessageBox.Show(error.Message, "Windows default apps", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Shutdown();
            return;
        }

        if (e.Args is ["--check-updates-background"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await ReleaseUpdates.CheckInBackgroundAsync(); }
            finally { Shutdown(); }
            return;
        }

        if (e.Args is ["--about"])
        {
            MainWindow = new AboutWindow();
            MainWindow.Show();
            return;
        }

        var browser = new MainWindow(e.Args);
        MainWindow = browser;
        browser.Show();
    }

    internal static void OpenWindowsDefaultApps()
    {
        const string defaultsPage = "ms-settings:defaultapps";
        var appName = typeof(App).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
        var uri = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? defaultsPage + "?registeredAppUser=" + Uri.EscapeDataString(appName)
            : defaultsPage;
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    }
}
