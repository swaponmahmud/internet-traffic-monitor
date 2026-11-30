#if !MICROSOFT_STORE
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using InternetTrafficMonitor.Core;
#endif

namespace InternetTrafficMonitor;

internal readonly record struct TaskbarSlot(nint Parent, int X, int Y, int Width, int Height, bool Overlay = false);

#if !MICROSOFT_STORE
internal sealed class TaskbarDock(TaskbarMeterView view) : IDisposable
{
    private const int PerMonitorV2 = -4;
    private HwndSource? _source;
    private TaskbarSlot? _position;

    internal nint Handle => _source is { IsDisposed: false } ? _source.Handle : 0;

    public bool Apply(TaskbarSlot? position)
    {
        if (position is not { } slot)
        {
            Dispose();
            return false;
        }

        nint context = slot.Overlay ? SetThreadDpiAwarenessContext(PerMonitorV2) : 0;
        try
        {
            if (slot.Overlay && !CanShowOverlay(slot))
            {
                Dispose();
                return false;
            }

            if (Handle == 0 || _position?.Parent != slot.Parent || _position?.Overlay != slot.Overlay)
            {
                Dispose();
                const int child = 0x40000000;
                const int clipSiblings = 0x04000000;
                const int popup = unchecked((int)0x80000000);
                const int toolWindow = 0x00000080;
                const int noActivateWindow = 0x08000000;
                const int noParentNotify = 0x00000004;
                nint parent = slot.Overlay ? 0 : slot.Parent;
                // Windows 11's composition surface can paint over child HWNDs.
                _source = new HwndSource(new HwndSourceParameters($"{MonitorProduct.Name} taskbar meter", slot.Width, slot.Height)
                {
                    ParentWindow = parent,
                    PositionX = slot.X,
                    PositionY = slot.Y,
                    WindowStyle = slot.Overlay ? popup : child | clipSiblings,
                    ExtendedWindowStyle = slot.Overlay ? toolWindow | noActivateWindow : noParentNotify,
                    HwndSourceHook = OnWindowMessage
                });
                if (GetParent(Handle) != parent)
                {
                    Dispose();
                    return false;
                }

                _source.RootVisual = view;
            }

            const uint noActivate = 0x0010;
            const uint showWindow = 0x0040;
            if (SetWindowPos(Handle, slot.Overlay ? -1 : 0, slot.X, slot.Y, slot.Width, slot.Height, noActivate | showWindow))
            {
                _position = slot;
                return true;
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // Explorer may have restarted or replaced the taskbar during attachment.
        }
        finally
        {
            if (context != 0)
                SetThreadDpiAwarenessContext(context);
        }

        Dispose();
        return false;
    }

    internal bool HideIfObstructed()
    {
        if (_position is not { Overlay: true } slot)
            return false;

        nint context = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            if (CanShowOverlay(slot))
                return false;
            Dispose();
            return true;
        }
        finally
        {
            if (context != 0)
                SetThreadDpiAwarenessContext(context);
        }
    }

    public void Dispose()
    {
        if (_source is { IsDisposed: false })
        {
            _source.RootVisual = null;
            _source.Dispose();
        }

        _source = null;
        _position = null;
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
        bool modern = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        nint context = modern ? SetThreadDpiAwarenessContext(PerMonitorV2) : 0;
        try { return FindSlot(modern); }
        finally
        {
            if (context != 0)
                SetThreadDpiAwarenessContext(context);
        }
    }

    private static TaskbarSlot? FindSlot(bool modern)
    {
        nint shell = FindWindow("Shell_TrayWnd", null);
        if (shell == 0 || !IsWindowVisible(shell))
            return null;

        Rect bounds;
        if (modern)
        {
            if (!GetWindowRect(shell, out var windowRect) || !TryGetMonitorBounds(shell, out var monitor))
                return null;
            bounds = windowRect.ToRect();
            bounds.Intersect(monitor);
        }
        else
        {
            var origin = new PointNative();
            if (!GetClientRect(shell, out var client) || !ClientToScreen(shell, ref origin))
                return null;
            bounds = new(origin.X, origin.Y, client.Right, client.Bottom);
        }
        if (bounds.IsEmpty || bounds.Width <= 1 || bounds.Height <= 1)
            return null;

        nint nativeTray = FindWindowEx(shell, 0, "TrayNotifyWnd", null);
        Rect native = nativeTray != 0 && IsWindowVisible(nativeTray) && GetWindowRect(nativeTray, out var rect)
            ? rect.ToRect() : Rect.Empty;
        Rect tray = modern ? Rect.Empty : native;
        var occupied = new List<Rect>();
        bool inspected = TryReadTaskbarControls(shell, bounds, modern, occupied, ref tray);
        if (modern)
        {
            foreach (string name in new[] { "Windows.UI.Composition.DesktopWindowContentBridge", "XamlExplorerHostIslandWindow" })
            {
                for (nint child = FindWindowEx(shell, 0, name, null); child != 0;
                     child = FindWindowEx(shell, child, name, null))
                {
                    if (IsWindowVisible(child))
                        inspected |= TryReadTaskbarControls(child, bounds, true, occupied, ref tray);
                }
            }
        }
        if (!inspected)
            return null;

        if (modern)
        {
            if (occupied.Count == 0)
                return null;
            if (IsTrayBounds(bounds, native))
                tray.Union(Rect.Intersect(bounds, native));
        }

        uint dpi = GetDpiForWindow(shell);
        return Fit(shell, bounds, tray, occupied, dpi == 0 ? 96u : dpi, modern);
    }

    private static bool TryReadTaskbarControls(nint window, Rect bounds, bool modern, List<Rect> occupied, ref Rect tray)
    {
        try
        {
            ReadTaskbarControls(window, bounds, modern, occupied, ref tray);
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException
                                             or ElementNotAvailableException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ReadTaskbarControls(nint window, Rect bounds, bool modern, List<Rect> occupied, ref Rect tray)
    {
        var root = AutomationElement.FromHandle(window);
        var cache = new CacheRequest
        {
            TreeFilter = Automation.RawViewCondition,
            AutomationElementMode = AutomationElementMode.None
        };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        var visible = new PropertyCondition(AutomationElement.IsOffscreenProperty, false);
        System.Windows.Automation.Condition filter = modern ? visible : new AndCondition(visible, new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayFrame")));
        using (cache.Activate())
        {
            var controls = root.FindAll(TreeScope.Descendants, filter);
            foreach (AutomationElement control in controls)
            {
                var element = control.Cached;
                if (element.ProcessId == Environment.ProcessId)
                    continue;

                Rect rect = Rect.Intersect(element.BoundingRectangle, bounds);
                if (rect.IsEmpty || rect.Width <= 1 || rect.Height <= 1)
                    continue;

                string id = element.AutomationId ?? "";
                string className = element.ClassName ?? "";
                bool trayControl = className.StartsWith("SystemTray.", StringComparison.OrdinalIgnoreCase) ||
                    id.StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase) ||
                    id is "NotificationCenterButton" or "ControlCenterButton" or "NotifyIconStack";
                if (trayControl && IsTrayBounds(bounds, rect) && (modern || tray.IsEmpty))
                    tray.Union(rect);

                var type = element.ControlType;
                if (type == ControlType.Button || type == ControlType.ListItem || type == ControlType.MenuItem ||
                    type == ControlType.Edit || type == ControlType.TabItem || type == ControlType.CheckBox ||
                    (modern && className.StartsWith("Taskbar.", StringComparison.OrdinalIgnoreCase) &&
                        (className.Contains("Button", StringComparison.OrdinalIgnoreCase) || id is "StartButton" or "SearchButton")))
                    occupied.Add(rect);
            }
        }
    }

    private static bool IsTrayBounds(Rect bar, Rect tray)
    {
        if (tray.IsEmpty || !bar.IntersectsWith(tray))
            return false;
        return bar.Width >= bar.Height
            ? tray.Left >= bar.Left + bar.Width * 0.5 && tray.Right >= bar.Left + bar.Width * 0.75
            : tray.Top >= bar.Top + bar.Height * 0.5 && tray.Bottom >= bar.Top + bar.Height * 0.75;
    }

    internal static TaskbarSlot? Fit(nint parent, Rect bar, Rect tray, IReadOnlyList<Rect> occupied, uint dpi, bool modern = false)
    {
        if (bar.IsEmpty || (!modern && (tray.IsEmpty || !bar.IntersectsWith(tray))))
            return null;

        int Scale(int value) => (int)Math.Round(value * dpi / 96d);
        int width = Scale(99);
        int height = Math.Min(Scale(34), (int)bar.Height - 2 * Scale(1));
        if (height < Scale(26))
            return null;

        bool horizontal = bar.Width >= bar.Height;
        if (modern && tray.IsEmpty)
        {
            // Reserve the clock edge when Explorer exposes buttons without a tray container.
            double edge = Math.Min(Scale(160), (horizontal ? bar.Width : bar.Height) / 2);
            tray = horizontal ? new Rect(bar.Right - edge, bar.Top, edge, bar.Height)
                : new Rect(bar.Left, bar.Bottom - edge, bar.Width, edge);
        }

        int x = horizontal ? (int)(tray.Left - bar.Left) - width - Scale(4) : ((int)bar.Width - width) / 2;
        int y = horizontal ? ((int)bar.Height - height) / 2 : (int)(tray.Top - bar.Top) - height - Scale(4);
        if (modern)
        {
            // Walk towards the start of the bar until the whole meter fits between controls.
            var blocks = occupied.Select(rect => Rect.Intersect(rect, bar)).Where(rect => !rect.IsEmpty)
                .OrderByDescending(rect => horizontal ? rect.Right : rect.Bottom);
            foreach (Rect block in blocks)
            {
                var proposed = new Rect(bar.Left + x, bar.Top + y, width, height);
                if (!Overlaps(proposed, block))
                    continue;
                if (horizontal)
                    x = (int)Math.Floor(block.Left - bar.Left) - width - Scale(4);
                else
                    y = (int)Math.Floor(block.Top - bar.Top) - height - Scale(4);
            }
        }

        var candidate = new Rect(bar.Left + x, bar.Top + y, width, height);
        if (!bar.Contains(candidate) || candidate.IntersectsWith(tray) ||
            occupied.Any(rect => Overlaps(candidate, rect)))
            return null;

        return new(parent, modern ? (int)candidate.X : x, modern ? (int)candidate.Y : y, width, height, modern);
    }

    private static bool Overlaps(Rect first, Rect second) =>
        !second.IsEmpty && Rect.Intersect(first, second) is { Width: > 0, Height: > 0 };

    private bool CanShowOverlay(TaskbarSlot slot)
    {
        if (!IsWindowVisible(slot.Parent) || !GetWindowRect(slot.Parent, out var rawBar) ||
            !TryGetMonitorBounds(slot.Parent, out var monitor))
            return false;

        var meter = new Rect(slot.X, slot.Y, slot.Width, slot.Height);
        var bar = Rect.Intersect(rawBar.ToRect(), monitor);
        if (!bar.Contains(meter))
            return false;

        int centerX = slot.X + slot.Width / 2;
        int centerY = slot.Y + slot.Height / 2;
        nint hit = WindowFromPoint(new PointNative { X = centerX, Y = centerY });
        if (BelongsToTaskbar(hit, slot.Parent))
            return true;
        if (hit == 0 || hit != Handle)
            return false;

        // The visible meter covers its center point. Check the strip around it to detect fullscreen windows.
        bool horizontal = bar.Width >= bar.Height;
        return horizontal
            ? IsTaskbarAt(slot.Parent, bar, centerX, (int)bar.Top) ||
                IsTaskbarAt(slot.Parent, bar, centerX, (int)bar.Bottom - 1) ||
                IsTaskbarAt(slot.Parent, bar, slot.X - 1, centerY)
            : IsTaskbarAt(slot.Parent, bar, (int)bar.Left, centerY) ||
                IsTaskbarAt(slot.Parent, bar, (int)bar.Right - 1, centerY) ||
                IsTaskbarAt(slot.Parent, bar, centerX, slot.Y - 1);
    }

    private static bool IsTaskbarAt(nint taskbar, Rect bounds, int x, int y) =>
        bounds.Contains(x, y) && BelongsToTaskbar(WindowFromPoint(new PointNative { X = x, Y = y }), taskbar);

    private static bool BelongsToTaskbar(nint window, nint taskbar) =>
        window == taskbar || (window != 0 && GetAncestor(window, 2 /* GA_ROOT */) == taskbar);

    private static bool TryGetMonitorBounds(nint window, out Rect bounds)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        const uint nearest = 2;
        if (GetMonitorInfo(MonitorFromWindow(window, nearest), ref info))
        {
            bounds = info.Monitor.ToRect();
            return true;
        }
        bounds = Rect.Empty;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect ToRect() => Right > Left && Bottom > Top
            ? new Rect(Left, Top, Right - Left, Bottom - Top) : Rect.Empty;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public RectNative Monitor, Work; public uint Flags; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint childAfter, string className, string? windowName);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out RectNative rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RectNative rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref PointNative point);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PointNative point);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")]
    internal static extern nint GetParent(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
}
#endif
