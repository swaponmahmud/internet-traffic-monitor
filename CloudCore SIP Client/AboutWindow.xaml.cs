using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace CloudCoreSipClient;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var assembly = typeof(App).Assembly;
        var website = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(metadata => metadata.Key == "PublisherWebsite").Value!;
        VersionText.Text = $"Version {assembly.GetName().Version?.ToString(3)}";
        PublisherText.Text = $"Publisher: {assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company}";
        PublisherLinkText.Text = website;
        PublisherLink.NavigateUri = new Uri(website);
    }

    private void PublisherLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "The publisher website could not be opened.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
