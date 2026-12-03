using System.IO;
using System.Windows;

namespace CloudCorePcCare;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify-about", var resultPath])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var about = new AboutWindow { ShowInTaskbar = true };
            about.ContentRendered += (_, _) => VerifyAbout(about, resultPath);
            about.Show();
            return;
        }
        if (e.Args is [RegistryAdminReview.ModeArgument])
        {
            if (!RegistryAdminReview.IsElevated)
            {
                MessageBox.Show("Administrator approval is required to review machine-wide Registry cleanup.", ProductInfo.Name);
                Shutdown(1);
                return;
            }

            var registry = new SummaryRow(ScanArea.RegistryEntries)
            {
                Reading = new(ScanArea.RegistryEntries, ScanState.Pending, "Scanning machine-wide Registry values…",
                    "Choose values after reviewing the results.", [])
            };
            var review = new ScanDetailsWindow(registry, machineReview: true)
            {
                ShowInTaskbar = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            MainWindow = review;
            review.Loaded += async (_, _) => await review.RefreshRegistryAsync();
            review.Show();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private void VerifyAbout(AboutWindow about, string resultPath)
    {
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
            PublisherChecks.Validate(about, executable);
            using var result = new StreamWriter(new FileStream(resultPath, FileMode.CreateNew));
            result.WriteLine($"PASS | {about.PublisherText.Text} | {about.WebsiteLink.NavigateUri}");
        }
        catch
        {
            Shutdown(1);
            return;
        }
        Shutdown(0);
    }
}
