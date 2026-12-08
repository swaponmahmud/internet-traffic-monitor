using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CloudCoreNetworkScanner;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify-about", ..])
        {
            RunAboutVerification(e.Args);
            return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private void RunAboutVerification(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (args.Length > 2)
        {
            Shutdown(1);
            return;
        }

        var about = new AboutWindow { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        about.ContentRendered += (_, _) =>
        {
            var valid = about.ProductText.Text == "CloudCore IP & Port Scanner"
                && about.ProductText.IsVisible && about.ProductText.ActualHeight > 0
                && about.PublisherText.Text == "Publisher: CloudCoreSoft"
                && about.PublisherText.IsVisible && about.PublisherText.ActualHeight > 0
                && about.WebsiteText.IsVisible && about.WebsiteText.ActualHeight > 0
                && about.WebsiteLink.IsEnabled && about.WebsiteLink.NavigateUri?.AbsoluteUri == "https://cloudcoresoft.com/"
                && about.WebsiteLabel.Text == "https://cloudcoresoft.com/";

            if (valid && args.Length == 2)
            {
                try
                {
                    RenderWindowContent(about.AboutContent, args[1]);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    valid = false;
                }
            }

            Shutdown(valid ? 0 : 1);
        };
        about.Show();
    }

    private static void RenderWindowContent(FrameworkElement content, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(content);
        var pixels = new RenderTargetBitmap(
            (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        pixels.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
