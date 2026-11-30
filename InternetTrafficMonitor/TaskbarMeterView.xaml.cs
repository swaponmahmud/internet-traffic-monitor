using System.Windows;
using System.Windows.Controls;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

public partial class TaskbarMeterView : UserControl
{
    public event EventHandler? OpenDashboard;

    public TaskbarMeterView() => InitializeComponent();

    public void SetRates(TrafficRates? rates, string basis)
    {
        DownloadValue.Text = TrafficRateDisplay.Format(rates?.DownloadMbps);
        UploadValue.Text = TrafficRateDisplay.Format(rates?.UploadMbps);
        MeterButton.ToolTip = $"Download {DownloadValue.Text} · Upload {UploadValue.Text}\n{basis}\nClick to open {MonitorProduct.Name}";
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenDashboard?.Invoke(this, EventArgs.Empty);
}
