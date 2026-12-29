using System.Windows;

namespace CloudCoreSipClient;

public partial class IncomingCallWindow : Window
{
    private readonly Action<bool> respond;

    internal IncomingCallWindow(string caller, Action<bool> respond)
    {
        InitializeComponent();
        CallerText.Text = caller;
        this.respond = respond;

        Rect workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left, workArea.Right - Width - 16);
        Top = Math.Max(workArea.Top, workArea.Bottom - Height - 16);
    }

    internal void SetActionsEnabled(bool enabled)
    {
        Answer.IsEnabled = enabled;
        Decline.IsEnabled = enabled;
    }

    private void Answer_Click(object sender, RoutedEventArgs e) => respond(true);

    private void Decline_Click(object sender, RoutedEventArgs e) => respond(false);
}
