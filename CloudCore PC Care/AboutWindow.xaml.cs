using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace CloudCorePcCare;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        Title = $"About {ProductInfo.Name}";
        ProductText.Text = ProductInfo.Name;
        VersionText.Text = $"Version {ProductInfo.Version}";
        PublisherText.Text = ProductInfo.PublisherLabel;
        WebsiteLink.NavigateUri = ProductInfo.Website;
        WebsiteText.Text = ProductInfo.Website.AbsoluteUri;
    }

    private void OpenWebsite(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(ProductInfo.Website.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open {ProductInfo.Website.Host}. {error.Message}", Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
