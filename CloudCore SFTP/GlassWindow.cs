using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CloudCoreSftp;

public class GlassWindow : Window
{
    private const int DwmSystemBackdropType = 38;
    private const int DesktopAcrylic = 3;
    private const int AccentPolicyAttribute = 19;
    private const int AcrylicBlurBehind = 4;
    private const uint LightAcrylicTint = 0xA8FAF0E9; // ABGR
    private HwndSource? source;
    private Color originalTargetColor;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = PresentationSource.FromVisual(this) as HwndSource;
        if (source?.CompositionTarget is not { } target)
            return;

        originalTargetColor = target.BackgroundColor;
        SystemParameters.StaticPropertyChanged += SystemAppearanceChanged;
        ApplyBackdrop();
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= SystemAppearanceChanged;
        source = null;
        base.OnClosed(e);
    }

    private void SystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.HighContrast))
            return;
        if (Dispatcher.CheckAccess())
            ApplyBackdrop();
        else
            Dispatcher.InvokeAsync(ApplyBackdrop);
    }

    private void ApplyBackdrop()
    {
        if (source?.CompositionTarget is not { } target || source.Handle == IntPtr.Zero)
            return;

        bool useGlass = !SystemParameters.HighContrast && TransparencyAllowed();
        bool acrylic = ApplyNativeBackdrop(source.Handle, useGlass);
        target.BackgroundColor = acrylic ? Colors.Transparent : originalTargetColor;
        SetResourceReference(BackgroundProperty, acrylic ? "GlassTint" : "GlassFallback");
    }

    private static bool TransparencyAllowed()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) is not 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool ApplyNativeBackdrop(IntPtr window, bool enable)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            int material = enable ? DesktopAcrylic : 1;
            int edge = enable ? -1 : 0;
            var margins = new FrameMargins { Left = edge, Right = edge, Top = edge, Bottom = edge };
            if (DwmExtendFrameIntoClientArea(window, ref margins) >= 0 &&
                DwmSetWindowAttribute(window, DwmSystemBackdropType, ref material, sizeof(int)) >= 0)
                return enable;

            margins = default;
            DwmExtendFrameIntoClientArea(window, ref margins);
            material = 1;
            DwmSetWindowAttribute(window, DwmSystemBackdropType, ref material, sizeof(int));
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return false;

        var policy = new AccentPolicy { State = enable ? AcrylicBlurBehind : 0, Tint = LightAcrylicTint };
        IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf<AccentPolicy>());
        try
        {
            Marshal.StructureToPtr(policy, buffer, false);
            var attribute = new CompositionAttribute
                { Attribute = AccentPolicyAttribute, Data = buffer, Size = (nuint)Marshal.SizeOf<AccentPolicy>() };
            return SetWindowCompositionAttribute(window, ref attribute) && enable;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int State, Flags; public uint Tint; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttribute { public int Attribute; public IntPtr Data; public nuint Size; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref FrameMargins margins);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionAttribute data);
}
