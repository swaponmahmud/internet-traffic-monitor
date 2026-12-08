using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace CloudCoreArchiveManager;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var assembly = typeof(AboutWindow).Assembly;
        PublisherLabel.Text = $"Publisher: {assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company}";
        VersionLabel.Text = $"Version {assembly.GetName().Version!.ToString(3)}";
        var website = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(metadata => metadata.Key == "PublisherWebsite").Value!;
        WebsiteLink.NavigateUri = new Uri(website);
    }

    private void OpenWebsite(object sender, RequestNavigateEventArgs e)
    {
        OpenLink(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void OpenLicense(object sender, RoutedEventArgs e) => OpenLink("https://www.7-zip.org/license.txt");

    private void OpenLink(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseAbout(object sender, RoutedEventArgs e) => Close();
}
