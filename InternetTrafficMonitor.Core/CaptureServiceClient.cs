using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace InternetTrafficMonitor.Core;

public static class CaptureServiceClient
{
    private const uint ScManagerConnect = 0x0001;
    private const uint QueryStatus = 0x0004;
    private const uint Running = 4;
    private const int ServiceDoesNotExist = 1060;

    public static bool IsInstalled()
    {
        using var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager.IsInvalid)
            return false;

        using var service = OpenService(manager, MonitorProduct.CaptureServiceName, QueryStatus);
        return !service.IsInvalid || Marshal.GetLastWin32Error() != ServiceDoesNotExist;
    }

    public static async Task<CaptureServiceReport> ReadAsync()
    {
        uint processId = GetRunningServiceProcessId();
        if (processId == 0)
            return new(null, "Waiting for the Windows capture service to start.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            return await CaptureServiceProtocol.ReadSnapshotAsync(CaptureServiceProtocol.PipeName, processId, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                             or OperationCanceledException or InvalidDataException)
        {
            return new(null, "Waiting for a fresh report from the Windows capture service.");
        }
    }

    public static async Task<WebsiteActivityReport> ReadWebsiteActivityAsync()
    {
        uint processId = GetRunningServiceProcessId();
        if (processId != 0)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try
            {
                return await CaptureServiceProtocol.ReadWebsiteActivityAsync(CaptureServiceProtocol.PipeName, processId,
                    timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                                 or OperationCanceledException or InvalidDataException)
            {
                // An older or restarting service may not answer this request.
            }
        }
        return new(null, "Website activity is unavailable until the updated Windows service is running.");
    }

    public static async Task<ApplicationUsageReport> ReadApplicationUsageAsync(DateOnly first, DateOnly last)
    {
        uint processId = GetRunningServiceProcessId();
        if (processId != 0)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                return await CaptureServiceProtocol.ReadApplicationUsageAsync(CaptureServiceProtocol.PipeName,
                    processId, first, last, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                                 or OperationCanceledException or InvalidDataException)
            {
                // The service may be stopping or answering another request.
            }
        }
        return new([], "Application history is unavailable until the updated Windows service is running.", Available: false);
    }

    private static uint GetRunningServiceProcessId()
    {
        using var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager.IsInvalid)
            return 0;

        using var service = OpenService(manager, MonitorProduct.CaptureServiceName, QueryStatus);
        return !service.IsInvalid && QueryServiceStatusEx(service, 0, out var status,
            Marshal.SizeOf<ServiceStatusProcess>(), out _) && status.CurrentState == Running ? status.ProcessId : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint Type, CurrentState, Controls, Win32ExitCode, ServiceExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ServiceHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(ServiceHandle service, int infoLevel, out ServiceStatusProcess status,
        int bufferSize, out int bytesNeeded);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
