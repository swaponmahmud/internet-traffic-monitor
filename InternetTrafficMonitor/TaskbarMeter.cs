using System.IO;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using InternetTrafficMonitor.Core;

namespace InternetTrafficMonitor;

internal sealed class TaskbarMeter : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly Drawing.Icon _graphic;
    private readonly WinForms.ContextMenuStrip _menu;
    private bool _disposed;
#if !MICROSOFT_STORE
    private readonly WinForms.ToolStripMenuItem _showMeter;
    private readonly TaskbarMeterView _view;
    private readonly TaskbarDock _dock;
    private readonly Func<TaskbarSlot?> _findSlot;
    private bool _placing;
    private bool _attached;
    public event Action<string>? PlacementChanged;
#endif

    public TaskbarMeter(Action openDashboard, Action exit, Func<TaskbarSlot?>? findSlot = null)
    {
        _graphic = CreateIcon();
        try
        {
            _menu = new WinForms.ContextMenuStrip();
            _menu.Items.Add($"Open {MonitorProduct.Name}", null, (_, _) => openDashboard());
#if !MICROSOFT_STORE
            _findSlot = findSlot ?? TaskbarDock.FindSlot;
            _view = new TaskbarMeterView();
            _view.OpenDashboard += (_, _) => openDashboard();
            _dock = new TaskbarDock(_view);
            _showMeter = new WinForms.ToolStripMenuItem("Show taskbar meter") { Checked = true, CheckOnClick = true };
            _showMeter.CheckedChanged += (_, _) =>
            {
                if (_showMeter.Checked)
                    _ = RefreshPlacementAsync();
                else
                {
                    _dock.Dispose();
                    _attached = false;
                    PlacementChanged?.Invoke("Taskbar meter hidden");
                }
            };
            _menu.Items.Add(_showMeter);
#endif
            _menu.Items.Add(new WinForms.ToolStripSeparator());
            _menu.Items.Add($"Exit {MonitorProduct.Name}", null, (_, _) => exit());
            _icon = new WinForms.NotifyIcon { Icon = _graphic, ContextMenuStrip = _menu, Text = MonitorProduct.Name };
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                    openDashboard();
            };
            _icon.Visible = true;
            _icon.BalloonTipClicked += (_, _) => openDashboard();
#if !MICROSOFT_STORE
            _ = RefreshPlacementAsync();
#endif
        }
        catch
        {
            _disposed = true;
            _icon?.Dispose();
            _menu?.Dispose();
#if !MICROSOFT_STORE
            _dock?.Dispose();
#endif
            _graphic.Dispose();
            throw;
        }
    }

    public void Notify(string title, string message)
    {
        if (!_disposed)
            _icon.ShowBalloonTip(6000, title, message, WinForms.ToolTipIcon.Info);
    }

    public void Update(TrafficRates? rates, string basis)
    {
        string download = TrafficRateDisplay.Format(rates?.DownloadMbps);
        string upload = TrafficRateDisplay.Format(rates?.UploadMbps);
        _icon.Text = $"{MonitorProduct.Name}: ↓ {download}   ↑ {upload}";
#if !MICROSOFT_STORE
        _view.SetRates(rates, basis);
        if (_attached && _dock.HideIfObstructed())
        {
            _attached = false;
            PlacementChanged?.Invoke(PlacementStatus);
        }
        _ = RefreshPlacementAsync();
#endif
    }

#if MICROSOFT_STORE
    public string PlacementStatus => "Live speed in the notification area";
#else
    public string PlacementStatus => !_showMeter.Checked ? "Taskbar meter hidden"
        : _attached ? "Taskbar meter docked" : "Taskbar meter waiting for space";

    private async Task RefreshPlacementAsync()
    {
        if (_disposed || _placing || !_showMeter.Checked)
            return;

        _placing = true;
        try
        {
            var slot = await Task.Run(_findSlot);
            if (!_disposed && _showMeter.Checked)
            {
                _attached = _dock.Apply(slot);
                _showMeter.ToolTipText = _attached ? "The meter is inside the taskbar."
                    : "The meter appears when Windows has space in the taskbar.";
                PlacementChanged?.Invoke(PlacementStatus);
            }
        }
        finally
        {
            _placing = false;
        }
    }
#endif

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _graphic.Dispose();
#if !MICROSOFT_STORE
        _dock.Dispose();
#endif
    }

    private static Drawing.Icon CreateIcon()
    {
        var resource = new Uri("pack://application:,,,/InternetTrafficMonitor;component/Assets/InternetTrafficMonitor.ico");
        using var stream = System.Windows.Application.GetResourceStream(resource)?.Stream
            ?? throw new FileNotFoundException("The application icon resource is missing.");
        return new Drawing.Icon(stream, 32, 32);
    }
}
