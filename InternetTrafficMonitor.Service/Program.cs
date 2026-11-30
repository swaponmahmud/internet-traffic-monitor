using System.IO.Pipes;
using System.ServiceProcess;
using InternetTrafficMonitor.Core;
using Microsoft.Data.Sqlite;

if (args is ["--remove-website-filters"])
{
    int result = (int)await WebsiteFilter.ChangeAsync("reset");
    return result == 0 ? await BandwidthPolicy.ClearOwnedAsync() : result;
}

using var service = new TrafficCaptureService();
ServiceBase.Run(service);
return 0;

internal sealed class TrafficCaptureService : ServiceBase
{
    private CancellationTokenSource? _stop;
    private NamedPipeServerStream? _pipe;
    private Task? _workers;
    private byte[] _message = StartMessage();
    private readonly ApplicationUsageStore _usage = ApplicationUsageStore.OpenDefault();
    private readonly Dictionary<(DateOnly Day, string Path), TrafficBytes> _pendingUsage = [];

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
            Task.Run(() => dns.RunAsync(stop.Token)), Task.Run(() => PersistWebsiteBlocksAsync(activity, stop.Token)),
            Task.Run(() => ApplyWebsiteScheduleAsync(stop.Token)));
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
                try
                {
                    while (monitor.Error is null)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                        if (monitor.Running && monitor.Error is null)
                        {
                            var sample = monitor.Sample();
                            PersistAppUsage(sample.Applications);
                            var report = new CaptureServiceReport(sample, "Windows capture service is running.");
                            Volatile.Write(ref _message, CaptureServiceProtocol.Encode(report));
                        }
                    }
                }
                finally { PersistAppUsage(monitor.Running ? monitor.Sample().Applications : null); }

                Volatile.Write(ref _message, CaptureServiceProtocol.Encode(
                    new(null, $"Windows IP capture unavailable. Retrying. {monitor.Error}")));
            }

            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        }
    }

    private void PersistAppUsage(IReadOnlyList<ApplicationTraffic>? apps)
    {
        var day = DateOnly.FromDateTime(DateTime.Now);
        foreach (var app in apps ?? [])
        {
            var key = (day, app.Path);
            if (_pendingUsage.TryGetValue(key, out var previous) || _pendingUsage.Count < 8192)
                _pendingUsage[key] = new(previous.Download + app.Bytes.Download, previous.Upload + app.Bytes.Upload);
        }
        if (_pendingUsage.Count == 0)
            return;
        try
        {
            _usage.Append(_pendingUsage);
            _pendingUsage.Clear();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Retry pending intervals on the next sample.
        }
    }

    private ApplicationUsageReport ReadApplicationUsage(DateOnly first, DateOnly last)
    {
        try
        {
            return new(_usage.Read(first, last, DateOnly.FromDateTime(DateTime.Now)),
                "Public IPv4/IPv6 traffic attributed to executables on this PC.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            return new([], "The Windows service could not read application history. Retry shortly.", Available: false);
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
                    () => activity.Read(CaptureServiceProtocol.IdentifyClient(pipe)), ReadApplicationUsage)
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

    private static async Task ApplyWebsiteScheduleAsync(CancellationToken shutdown)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        do
        {
            try
            {
                if (WebsiteSchedule.Read() is { } schedule)
                {
                    bool enabled = schedule.IsActive(DateTime.Now);
                    var result = enabled == WebsiteFilter.Read().AdultEnabled ? WebsiteFilterResult.Success :
                        await WebsiteFilter.ChangeAsync(enabled ? "scheduled-on" : "scheduled-off", scheduleId: schedule.Id);
                    schedule.SetStatus(result == WebsiteFilterResult.Success
                        ? enabled ? "Adult Filter is on during the scheduled hours." : "Adult Filter is off outside the scheduled hours."
                        : $"Windows could not apply the scheduled filter ({result}). The service will retry.");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // Another policy operation can be writing at startup. Try the next tick.
            }
        } while (await timer.WaitForNextTickAsync(shutdown).ConfigureAwait(false));
    }

    private static byte[] StartMessage() =>
        CaptureServiceProtocol.Encode(new(null, "Starting Windows IP traffic capture…"));
}
