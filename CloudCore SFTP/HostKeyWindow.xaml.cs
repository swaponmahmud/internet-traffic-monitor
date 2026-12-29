using System.Windows;

namespace CloudCoreSftp;

public partial class HostKeyWindow : GlassWindow
{
    public HostKeyWindow(string host, int port, string fingerprint)
    {
        InitializeComponent();
        Endpoint.Text = $"{host} · port {port}";
        OfferedFingerprint.Text = fingerprint;
        Loaded += (_, _) => CancelTrust.Focus();
    }

    private void AcceptKey(object sender, RoutedEventArgs e) => DialogResult = true;
}
