using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace InternetTrafficMonitor;

internal static class WindowBackdrop
{
    private const int UseImmersiveDarkMode = 20;
    private const int SystemBackdropType = 38;

    internal enum Material
    {
        Mica = 2,
        Acrylic = 3
    }

    internal static bool TryApply(HwndSource? source, Material material)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) ||
            SystemParameters.HighContrast || source?.CompositionTarget is not { } target)
            return false;

        nint window = source.Handle;
        DwmSetWindowAttribute(window, UseImmersiveDarkMode, 0, sizeof(int));
        if (DwmSetWindowAttribute(window, SystemBackdropType, (int)material, sizeof(int)) < 0)
            return false;

        var margins = new Margins { Left = -1 };
        if (DwmExtendFrameIntoClientArea(window, in margins) < 0)
        {
            DwmSetWindowAttribute(window, SystemBackdropType, 0, sizeof(int));
            return false;
        }

        target.BackgroundColor = Colors.Transparent;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, in Margins margins);
}
