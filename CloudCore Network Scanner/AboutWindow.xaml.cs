using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace CloudCoreNetworkScanner;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        var assembly = typeof(AboutWindow).Assembly;
        Title = $"About {ProductInfo.Name}";
        ProductText.Text = ProductInfo.Name;
        VersionText.Text = $"Version {ProductInfo.Version.ToString(3)}";
        PublisherText.Text = $"Publisher: {assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company}";
        var website = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "Website")?.Value;
        if (Uri.TryCreate(website, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)
        {
            WebsiteLink.NavigateUri = address;
            WebsiteLabel.Text = address.AbsoluteUri;
        }
    }

    private void CloseAbout(object sender, RoutedEventArgs e) => Close();

    private void OpenWebsite(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not open the website in the default browser.",
                ProductInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
