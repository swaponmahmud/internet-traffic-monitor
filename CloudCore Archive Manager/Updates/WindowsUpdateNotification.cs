using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace CloudCoreArchiveManager.Updates;

internal static class WindowsUpdateNotification
{
    private const int CallbackMessage = 0x8029;
    private const uint AddIcon = 0;
    private const uint ModifyIcon = 1;
    private const uint DeleteIcon = 2;
    private const uint SetVersion = 4;
    private const uint IconWithMessageAndTip = 0x01 | 0x02 | 0x04;
    private const uint NotificationInfo = 0x10;
    private const uint InfoWithoutSoundRespectingQuietTime = 0x01 | 0x10 | 0x80;
    private const int BalloonShow = 0x402;
    private const int BalloonHide = 0x403;
    private const int BalloonTimeout = 0x404;
    private const int BalloonClick = 0x405;

    internal static async Task<bool> ShowAsync(string productName, AvailableRelease release)
    {
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = false;
        using var window = new HwndSource(new HwndSourceParameters(productName) { Width = 1, Height = 1, WindowStyle = 0 });
        window.AddHook(HandleNotification);

        var icon = IntPtr.Zero;
        if (Environment.ProcessPath is { } appPath)
            ExtractIconEx(appPath, 0, IntPtr.Zero, out icon, 1);
        var ownsIcon = icon != IntPtr.Zero;
        if (!ownsIcon)
            icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
        var data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = window.Handle, Id = 1,
            Flags = IconWithMessageAndTip, CallbackMessage = CallbackMessage,
            Icon = icon, Tip = productName, Info = "", Title = ""
        };
        var added = false;
        try
        {
            added = ShellNotifyIcon(AddIcon, ref data);
            if (!added)
                return false;
            data.Version = 4;
            ShellNotifyIcon(SetVersion, ref data);
            data.Flags = NotificationInfo;
            data.Title = $"{productName} update";
            data.Info = $"Version {release.Version} is available. Click to open the GitHub release.";
            data.InfoFlags = InfoWithoutSoundRespectingQuietTime;
            if (!ShellNotifyIcon(ModifyIcon, ref data))
                return false;

            var finished = await Task.WhenAny(completed.Task, Task.Delay(TimeSpan.FromSeconds(35)));
            return finished == completed.Task ? await completed.Task : shown;
        }
        finally
        {
            if (added)
                ShellNotifyIcon(DeleteIcon, ref data);
            if (ownsIcon)
                DestroyIcon(icon);
        }

        IntPtr HandleNotification(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != CallbackMessage)
                return IntPtr.Zero;

            switch ((int)(lParam.ToInt64() & 0xffff))
            {
                case BalloonShow:
                    shown = true;
                    break;
                case BalloonClick:
                    try
                    {
                        ReleaseUpdates.OpenReleasePage(release.Page);
                    }
                    catch (Win32Exception error)
                    {
                        Debug.WriteLine(error.Message);
                    }
                    completed.TrySetResult(true);
                    break;
                case BalloonHide:
                case BalloonTimeout:
                    completed.TrySetResult(shown);
                    break;
            }
            handled = true;
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid ItemId;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW", ExactSpelling = true)]
    private static extern uint ExtractIconEx(string path, int index, IntPtr largeIcons, out IntPtr smallIcon, uint count);

    [DllImport("user32.dll", EntryPoint = "LoadIconW", ExactSpelling = true)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
