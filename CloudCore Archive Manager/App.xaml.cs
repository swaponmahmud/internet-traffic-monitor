using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using CloudCoreArchiveManager.Updates;
using Microsoft.Win32;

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

    internal static RegistryKey? GetRegistrationScope()
    {
        const string applications = @"Software\RegisteredApplications";
        var appName = typeof(App).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
        using var userApps = Registry.CurrentUser.OpenSubKey(applications);
        if (userApps?.GetValue(appName) is string)
            return Registry.CurrentUser;
        using var machineApps = Registry.LocalMachine.OpenSubKey(applications);
        return machineApps?.GetValue(appName) is string ? Registry.LocalMachine : null;
    }

    internal static void OpenWindowsDefaultApps()
    {
        const string defaultsPage = "ms-settings:defaultapps";
        var uri = defaultsPage;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var appName = typeof(App).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
            var registration = GetRegistrationScope();
            if (registration is not null)
            {
                var parameter = registration.Name == "HKEY_CURRENT_USER" ? "registeredAppUser" : "registeredAppMachine";
                uri = $"{defaultsPage}?{parameter}={Uri.EscapeDataString(appName)}";
            }
        }
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    }
}
