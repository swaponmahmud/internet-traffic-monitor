using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace CloudCoreSipClient.Engine;

internal sealed class BaresipProcess(
    Process process,
    BaresipControl control,
    SafeFileHandle job,
    DirectoryInfo workingDirectory) : IAsyncDisposable
{
    public BaresipControl Control { get; } = control;

    public static async Task<BaresipProcess> StartAsync(SipTransport transport)
    {
        string engineDirectory = Path.Combine(AppContext.BaseDirectory, "Engine");
        string engine = Path.Combine(engineDirectory, "baresip.exe");
        if (!File.Exists(engine))
            throw new FileNotFoundException("The Baresip engine is missing. Reinstall CloudCore SIP Client.");

        DirectoryInfo directory = CreateSessionDirectory();
        Process? process = null;
        SafeFileHandle? job = null;
        Socket? controller = null;
        try
        {
            string configPath = Path.Combine(directory.FullName, "config");
            foreach (string sound in new[] { "ring.wav", "ringback.wav" })
                File.Copy(Path.Combine(engineDirectory, "sounds", sound), Path.Combine(directory.FullName, sound));

            controller = BindLoopback();
            using Socket listenerReservation = BindLoopback();
            var controlAddress = (IPEndPoint)listenerReservation.LocalEndPoint!;
            int controllerPort = ((IPEndPoint)controller.LocalEndPoint!).Port;
            string auth = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

            string transportName = SipAccount.TransportName(transport);
            string tls = "";
            if (transport == SipTransport.Tls)
            {
                await Task.Run(() => WriteWindowsTrustRoots(Path.Combine(directory.FullName, "trusted-roots.pem")))
                    .ConfigureAwait(false);
                tls = "sip_cafile trusted-roots.pem";
            }

            await File.WriteAllTextAsync(configPath, FormattableString.Invariant($"""
                sip_transports {transportName}
                sip_trans_def {transportName}
                sip_verify_server yes
                {tls}
                call_max_calls 1
                statmode_default off
                audio_player wasapi,default
                audio_source wasapi,default
                audio_alert wasapi,default
                module_path .
                module wasapi.dll
                module g711.dll
                module auconv.dll
                module auresamp.dll
                module_app menu.dll
                module_app ctrl_tcp.dll
                ctrl_tcp_listen {controlAddress}
                ctrl_tcp_peer_port {controllerPort}
                ctrl_tcp_token {auth}

                """)).ConfigureAwait(false);

            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool listenerReady = false;
            var start = new ProcessStartInfo(engine)
            {
                WorkingDirectory = directory.FullName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string argument in new[] { "-c", "-f", ".", "-p", ".", "-a", "CloudCore SIP Client" })
                start.ArgumentList.Add(argument);

            process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.Exited += (_, _) => ready.TrySetResult(false);
            process.OutputDataReceived += (_, eventArgs) =>
            {
                if (eventArgs.Data is null)
                {
                    ready.TrySetResult(false);
                }
                else if (eventArgs.Data.Contains("CloudCore control ready.", StringComparison.Ordinal))
                {
                    listenerReady = true;
                }
                else if (listenerReady && eventArgs.Data.Contains("baresip is ready.", StringComparison.Ordinal))
                {
                    ready.TrySetResult(true);
                }
            };
            listenerReservation.Dispose();
            if (!process.Start())
                throw new IOException("The SIP engine could not be started.");

            job = ChildJob.Attach(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (!await ready.Task.WaitAsync(timeout.Token).ConfigureAwait(false))
                throw new IOException("The SIP engine did not finish starting.");
            File.Delete(configPath);
            await controller.ConnectAsync(controlAddress, timeout.Token).ConfigureAwait(false);

            var control = new BaresipControl(new NetworkStream(controller, ownsSocket: true), auth);
            return new BaresipProcess(process, control, job, directory);
        }
        catch
        {
            controller?.Dispose();
            job?.Dispose();
            if (process is not null)
                await ReleaseProcessAsync(process).ConfigureAwait(false);
            TryRemoveDirectory(directory);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Control.Dispose();
        job.Dispose();
        await ReleaseProcessAsync(process).ConfigureAwait(false);
        TryRemoveDirectory(workingDirectory);
    }

    public async Task WaitForShutdownAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A registrar that does not respond cannot keep the desktop app open.
        }
    }

    private static Socket BindLoopback()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static DirectoryInfo CreateSessionDirectory()
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CloudCoreSoft", "CloudCore SIP Client", "Engine");
        Directory.CreateDirectory(root);
        var directory = new DirectoryInfo(Path.Combine(root, Guid.NewGuid().ToString("N")));

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var access = new DirectorySecurity();
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        access.AddAccessRule(new FileSystemAccessRule(
            identity.User ?? throw new InvalidOperationException("Windows did not provide the current user's security identifier."),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        directory.Create(access);
        return directory;
    }

    private static void WriteWindowsTrustRoots(string path)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        StoreLocation[] locations = [StoreLocation.LocalMachine, StoreLocation.CurrentUser];
        foreach (StoreLocation location in locations)
        {
            using var store = new X509Store(StoreName.Disallowed, location);
            store.Open(OpenFlags.ReadOnly);
            foreach (X509Certificate2 cert in store.Certificates)
            {
                using (cert)
                    excluded.Add(cert.Thumbprint);
            }
        }

        using var output = new StreamWriter(path);
        foreach (StoreLocation location in locations)
        {
            using var store = new X509Store(StoreName.Root, location);
            store.Open(OpenFlags.ReadOnly);
            foreach (X509Certificate2 cert in store.Certificates)
            {
                using (cert)
                {
                    if (!excluded.Contains(cert.Thumbprint) && included.Add(cert.Thumbprint))
                        output.WriteLine(cert.ExportCertificatePem());
                }
            }
        }
        if (included.Count == 0)
            throw new IOException("Windows has no trusted root certificates for SIP over TLS.");
    }

    private static async Task ReleaseProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            // The job also terminates the child if it is still running.
        }
        finally
        {
            process.Dispose();
        }
    }

    private static void TryRemoveDirectory(DirectoryInfo directory)
    {
        try
        {
            // Delete only files this process created, without walking any reparse points.
            foreach (string file in new[] { "config", "ring.wav", "ringback.wav", "trusted-roots.pem" })
                File.Delete(Path.Combine(directory.FullName, file));
            directory.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // SIP credentials never enter this directory.
        }
    }

    private static class ChildJob
    {
        public static SafeFileHandle Attach(Process process)
        {
            SafeFileHandle handle = CreateJobObjectW(IntPtr.Zero, null);
            if (!handle.IsInvalid)
            {
                var limits = new ExtendedLimitInformation
                {
                    BasicLimitInformation = new BasicLimitInformation { LimitFlags = 0x2000 } // KILL_ON_JOB_CLOSE
                };
                if (SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()) &&
                    AssignProcessToJobObject(handle, process.SafeHandle))
                {
                    return handle;
                }
            }

            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimitInformation
        {
            public BasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObjectW(IntPtr jobAttributes, string? name);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            SafeFileHandle job, int informationClass, ref ExtendedLimitInformation information, uint informationLength);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    }
}
