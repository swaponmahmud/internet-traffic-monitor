using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace CloudCoreSftp;

public partial class AboutWindow : GlassWindow
{
    public AboutWindow()
    {
        InitializeComponent();
        var assembly = typeof(AboutWindow).Assembly;
        var publisher = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
        PublisherText.Text = $"Publisher: {publisher}";
        VersionText.Text = $"Version {assembly.GetName().Version!.ToString(3)}";
    }

    private void OpenWebsite(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        e.Handled = true;
    }
}
