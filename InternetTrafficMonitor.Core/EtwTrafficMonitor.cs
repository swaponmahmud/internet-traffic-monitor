using System.Diagnostics;
using System.Net;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace InternetTrafficMonitor.Core;

public sealed class EtwTrafficMonitor : IDisposable
{
    private readonly TrafficCounters _counters = new();
    private readonly Dictionary<int, string?> _paths = [];
    private readonly object _gate = new();
    private TraceEventSession? _session;
    private bool _disposed;
    private volatile bool _running;
    private volatile string? _error;
    private long _lastSample;

    public EtwTrafficMonitor() => _ = Task.Run(Collect);

    public bool Running => _running;
    public string? Error => _error;

    public TrafficSnapshot Sample()
    {
        long now = Stopwatch.GetTimestamp();
        var interval = Stopwatch.GetElapsedTime(_lastSample, now);
        _lastSample = now;
        return _counters.Sample(interval);
    }

    private void Collect()
    {
        try
        {
            using var session = new TraceEventSession($"InternetTrafficMonitor.Network.{Environment.ProcessId}.{Guid.NewGuid():N}",
                TraceEventSessionOptions.NoRestartOnCreate);
            lock (_gate)
            {
                if (_disposed)
                    return;

                _session = session;
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP |
                    KernelTraceEventParser.Keywords.Process);
            }

            var source = session.Source;
            var kernel = source.Kernel;
            kernel.ProcessStart += data => RememberProcess(data.ProcessID, data.ImageFileName);
            kernel.TcpIpSend += data => Record(data.daddr, data.ProcessID, data.size, upload: true);
            kernel.TcpIpRecv += data => Record(data.saddr, data.ProcessID, data.size, upload: false);
            kernel.TcpIpSendIPV6 += data => Record(data.daddr, data.ProcessID, data.size, upload: true);
            kernel.TcpIpRecvIPV6 += data => Record(data.saddr, data.ProcessID, data.size, upload: false);
            kernel.UdpIpSend += data => Record(data.daddr, data.ProcessID, data.size, upload: true);
            kernel.UdpIpRecv += data => Record(data.saddr, data.ProcessID, data.size, upload: false);
            kernel.UdpIpSendIPV6 += data => Record(data.daddr, data.ProcessID, data.size, upload: true);
            kernel.UdpIpRecvIPV6 += data => Record(data.saddr, data.ProcessID, data.size, upload: false);
            _lastSample = Stopwatch.GetTimestamp();
            _running = true;
            source.Process();
            _error = "Windows ended the IP traffic session.";
        }
        catch (Exception exception)
        {
            _error = exception.Message;
        }
        finally
        {
            _running = false;
            lock (_gate)
                _session = null;
        }
    }

    private void Record(IPAddress address, int process, int bytes, bool upload)
    {
        string? path = null;
        if (process > 4 && TrafficCounters.IsPublicAddress(address) && !_paths.TryGetValue(process, out path))
            path = RememberProcess(process);
        _counters.Record(address, bytes, upload, path);
    }

    private string? RememberProcess(int process, string? imagePath = null)
    {
        if (process <= 4)
            return null;
        if (_paths.Count >= 8192)
            _paths.Clear();
        // The start event still contains the image name if the process exits before its traffic is delivered.
        string? path = imagePath is not null && Path.IsPathFullyQualified(imagePath)
            ? imagePath : NetworkSnapshot.IdentifyProcess(process).Path;
        _paths[process] = path;
        return path;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _session?.Stop(noThrow: true);
        }
    }
}
