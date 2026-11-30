using System.Diagnostics;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace InternetTrafficMonitor.Core;

public sealed class EtwTrafficMonitor : IDisposable
{
    private readonly TrafficCounters _counters = new();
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
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            }

            var source = session.Source;
            var kernel = source.Kernel;
            kernel.TcpIpSend += data => _counters.Record(data.daddr, data.size, upload: true);
            kernel.TcpIpRecv += data => _counters.Record(data.saddr, data.size, upload: false);
            kernel.TcpIpSendIPV6 += data => _counters.Record(data.daddr, data.size, upload: true);
            kernel.TcpIpRecvIPV6 += data => _counters.Record(data.saddr, data.size, upload: false);
            kernel.UdpIpSend += data => _counters.Record(data.daddr, data.size, upload: true);
            kernel.UdpIpRecv += data => _counters.Record(data.saddr, data.size, upload: false);
            kernel.UdpIpSendIPV6 += data => _counters.Record(data.daddr, data.size, upload: true);
            kernel.UdpIpRecvIPV6 += data => _counters.Record(data.saddr, data.size, upload: false);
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

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _session?.Stop(noThrow: true);
        }
    }
}
