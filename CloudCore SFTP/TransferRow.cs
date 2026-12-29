using System.ComponentModel;

namespace CloudCoreSftp;

internal sealed class TransferRow(string direction, string name) : INotifyPropertyChanged
{
    public string Direction { get; } = direction;
    public string Name { get; } = name;
    public string State { get; private set; } = "Queued";
    public string Detail { get; private set; } = "";
    public double Percent { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(string state, string detail = "", double percent = 0)
    {
        State = state;
        Detail = detail;
        Percent = percent;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
