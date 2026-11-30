using System.IO.Pipes;
using System.ServiceProcess;
using InternetTrafficMonitor.Core;

if (args is ["--remove-website-filters"])
    return (int)await WebsiteFilter.ChangeAsync("reset");

using var service = new TrafficCaptureService();
ServiceBase.Run(service);
return 0;

internal sealed class TrafficCaptureService : ServiceBase
{
    private CancellationTokenSource? _stop;
    private NamedPipeServerStream? _pipe;
    private Task? _workers;
    private byte[] _message = StartMessage();

    public TrafficCaptureService()
    {
        ServiceName = MonitorProduct.CaptureServiceName;
        CanStop = true;
        CanShutdown = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] args)
    {
        _message = StartMessage();
        var pipe = CaptureServiceProtocol.CreateServer();
        var stop = new CancellationTokenSource();
        var activity = new WebsiteActivityLog(WebsiteFilter.Read, AdultFilterHistoryStore.Load, AdultFilterHistoryStore.Save);
        var dns = new WebsiteDnsForwarder(activity);
        _pipe = pipe;
        _stop = stop;
        _workers = Task.WhenAll(Task.Run(() => CollectAsync(stop.Token)), Task.Run(() => ServeAsync(pipe, activity, stop.Token)),
            Task.Run(() => dns.RunAsync(stop.Token)), Task.Run(() => PersistWebsiteBlocksAsync(activity, stop.Token)));
    }

    protected override void OnStop() => StopCapture();
    protected override void OnShutdown() => StopCapture();

    private void StopCapture()
    {
        if (_stop is not { } stop)
            return;

        _stop = null;
        stop.Cancel();
        try
        {
            _workers?.Wait(TimeSpan.FromSeconds(8));
        }
        catch (AggregateException exception) when (exception.InnerExceptions.All(error => error is OperationCanceledException))
        {
            // Stopping the service cancels idle capture and pipe operations.
        }
        finally
        {
            _pipe?.Dispose();
            _pipe = null;
            _workers = null;
            stop.Dispose();
        }
    }

    private async Task CollectAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var monitor = new EtwTrafficMonitor())
            {
                while (monitor.Error is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    if (monitor.Running && monitor.Error is null)
                    {
                        var report = new CaptureServiceReport(monitor.Sample(), "Windows capture service is running.");
                        Volatile.Write(ref _message, CaptureServiceProtocol.Encode(report));
                    }
                }

                Volatile.Write(ref _message, CaptureServiceProtocol.Encode(
                    new(null, $"Windows IP capture unavailable. Retrying. {monitor.Error}")));
            }

            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, WebsiteActivityLog activity, CancellationToken shutdown)
    {
        while (!shutdown.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(shutdown).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await CaptureServiceProtocol.SendSnapshotAsync(pipe, Volatile.Read(ref _message), timeout.Token,
                    () => activity.Read(CaptureServiceProtocol.IdentifyClient(pipe)))
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                // A reader can disconnect at any time. The next reader gets its own snapshot.
            }
            finally
            {
                pipe.Disconnect();
            }
        }
    }

    private static async Task PersistWebsiteBlocksAsync(WebsiteActivityLog activity, CancellationToken shutdown)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(shutdown).ConfigureAwait(false))
                activity.PersistBlockedDomains();
        }
        finally { activity.PersistBlockedDomains(); }
    }

    private static byte[] StartMessage() =>
        CaptureServiceProtocol.Encode(new(null, "Starting Windows IP traffic capture…"));
}
