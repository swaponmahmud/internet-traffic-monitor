using System.ComponentModel;
using System.Windows;

namespace CloudCorePcCare;

public partial class ScanDetailsWindow : Window
{
    private readonly SummaryRow summaryRow;
    private readonly WindowsTool? tool;
    private readonly bool machineReview;
    private bool busy;

    internal ScanDetailsWindow(SummaryRow row, bool machineReview = false)
    {
        summaryRow = row;
        this.machineReview = machineReview;
        InitializeComponent();
        Title = DetailTitle.Text = machineReview ? "Registry entries · Administrator" : row.Title;
        DisplayReading(row.Reading);

        tool = row.Area switch
        {
            ScanArea.AntivirusProtection or ScanArea.Firewall or ScanArea.SpywareThreats => WindowsTool.WindowsSecurity,
            ScanArea.OutdatedDrivers => WindowsTool.WindowsUpdate,
            _ => null
        };
        if (tool is { } destination)
        {
            OpenSettingsButton.Content = destination == WindowsTool.WindowsSecurity
                ? "_Open Windows Security" : "_Open Windows Update";
            OpenSettingsButton.Visibility = Visibility.Visible;
        }
    }

    private void DisplayReading(ScanReading reading)
    {
        DetailStatus.Text = reading.Status;
        DetailNote.Text = reading.Note;
        DetailsGrid.Visibility = reading.Details.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        switch (reading.Area)
        {
            case ScanArea.RegistryEntries:
                DisplayRegistryReading(reading);
                break;
            case ScanArea.OutdatedSoftware:
                DisplaySoftwareReading(reading);
                break;
            default:
                DetailsGrid.ItemsSource = reading.Details;
                break;
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        DetailsGrid.IsEnabled = CloseButton.IsEnabled = OpenBackupButton.IsEnabled = OpenRegistryAdminButton.IsEnabled = !value;
        UpdateDeleteButton();
        UpdateSoftwareButtonState();
    }

    private void WindowClosing(object? sender, CancelEventArgs e) => e.Cancel = busy;

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (tool is not { } destination)
            return;
        try
        {
            WindowsTools.Open(destination);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open Windows Settings. {error.Message}", ProductInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
