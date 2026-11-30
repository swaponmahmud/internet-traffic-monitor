#if !MICROSOFT_STORE
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using InternetTrafficMonitor.Core;
#endif

namespace InternetTrafficMonitor;

internal readonly record struct TaskbarSlot(nint Parent, int X, int Y, int Width, int Height);

#if !MICROSOFT_STORE
internal sealed class TaskbarDock(TaskbarMeterView view) : IDisposable
{
    private HwndSource? _source;
    private nint _parent;

    internal nint Handle => _source is { IsDisposed: false } ? _source.Handle : 0;

    public bool Apply(TaskbarSlot? position)
    {
        if (position is not { } slot)
        {
            Dispose();
            return false;
        }

        try
        {
            if (Handle == 0 || _parent != slot.Parent)
            {
                Dispose();
                const int child = 0x40000000;
                const int clipSiblings = 0x04000000;
                const int noParentNotify = 0x00000004;
                _source = new HwndSource(new HwndSourceParameters($"{MonitorProduct.Name} taskbar meter", slot.Width, slot.Height)
                {
                    ParentWindow = slot.Parent,
                    PositionX = slot.X,
                    PositionY = slot.Y,
                    WindowStyle = child | clipSiblings,
                    ExtendedWindowStyle = noParentNotify,
                    HwndSourceHook = OnWindowMessage
                });
                _parent = slot.Parent;
                if (GetParent(Handle) != _parent)
                {
                    Dispose();
                    return false;
                }

                _source.RootVisual = view;
            }

            const uint noActivate = 0x0010;
            const uint showWindow = 0x0040;
            if (SetWindowPos(Handle, 0, slot.X, slot.Y, slot.Width, slot.Height, noActivate | showWindow))
                return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // Explorer may have restarted or replaced the taskbar during attachment.
        }

        Dispose();
        return false;
    }

    public void Dispose()
    {
        if (_source is { IsDisposed: false })
        {
            _source.RootVisual = null;
            _source.Dispose();
        }

        _source = null;
        _parent = 0;
    }

    private static nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021;
        if (message != mouseActivate)
            return 0;

        handled = true;
        return 3; // MA_NOACTIVATE. The button still receives the click.
    }

    internal static TaskbarSlot? FindSlot()
    {
        nint shell = FindWindow("Shell_TrayWnd", null);
        if (shell == 0 || !IsWindowVisible(shell) || !GetClientRect(shell, out var client))
            return null;

        var origin = new PointNative();
        if (!ClientToScreen(shell, ref origin))
            return null;

        var bounds = new Rect(origin.X, origin.Y, client.Right, client.Bottom);
        nint nativeTray = FindWindowEx(shell, 0, "TrayNotifyWnd", null);
        Rect tray = nativeTray != 0 && IsWindowVisible(nativeTray) && GetWindowRect(nativeTray, out var rect)
            && rect.Right > rect.Left && rect.Bottom > rect.Top
                ? new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top)
                : Rect.Empty;

        var occupied = new List<Rect>();
        try
        {
            var root = AutomationElement.FromHandle(shell);
            if (tray.IsEmpty)
            {
                var systemTray = root.FindFirst(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayFrame"),
                    new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.SystemTrayFrame"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIconStack")));
                if (systemTray is not null)
                    tray = systemTray.Current.BoundingRectangle;
            }

            if (tray.IsEmpty)
                return null;

            var cache = new CacheRequest();
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.ProcessIdProperty);
            using (cache.Activate())
            {
                var controls = root.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                    new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))));
                foreach (AutomationElement control in controls)
                {
                    if (control.Cached.ProcessId != Environment.ProcessId)
                        occupied.Add(control.Cached.BoundingRectangle);
                }
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException
                                             or ElementNotAvailableException or UnauthorizedAccessException)
        {
            return null;
        }

        return Fit(shell, bounds, tray, occupied, Math.Max(96u, GetDpiForWindow(shell)));
    }

    internal static TaskbarSlot? Fit(nint parent, Rect bar, Rect tray, IReadOnlyList<Rect> occupied, uint dpi)
    {
        if (bar.IsEmpty || tray.IsEmpty || !bar.IntersectsWith(tray))
            return null;

        int Scale(int value) => (int)Math.Round(value * dpi / 96d);
        int width = Scale(99);
        int height = Math.Min(Scale(34), (int)bar.Height - 2 * Scale(1));
        if (height < Scale(26))
            return null;

        bool horizontal = bar.Width >= bar.Height;
        int x = horizontal ? (int)(tray.Left - bar.Left) - width - Scale(4) : ((int)bar.Width - width) / 2;
        int y = horizontal ? ((int)bar.Height - height) / 2 : (int)(tray.Top - bar.Top) - height - Scale(4);
        var candidate = new Rect(bar.Left + x, bar.Top + y, width, height);
        if (!bar.Contains(candidate) || candidate.IntersectsWith(tray) ||
            occupied.Any(rect => !rect.IsEmpty && Rect.Intersect(rect, candidate) is { Width: > 0, Height: > 0 }))
            return null;

        return new(parent, x, y, width, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint childAfter, string className, string? windowName);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out RectNative rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RectNative rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref PointNative point);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    internal static extern nint GetParent(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
}
#endif
