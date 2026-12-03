using System.Collections.Concurrent;
using CloudCorePcCare;

internal static class SoftwareUpdateQueueChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly SoftwareQueueItem[] Items =
    [
        new("First app", new SoftwareOffer("Example.First", "1.0", "1.1")),
        new("Second app", new SoftwareOffer("Example.Second", "1.0", "1.1"))
    ];

    internal static async Task RunAsync()
    {
        await RunsInOrderAndIgnoresStaleProgress();
        await StopsAfterTheActiveInstaller();
        await StopsDuringPreflight();
        await StopsIfRestartIsRequired();
        Console.WriteLine("PASS: software queue waits for each installer, isolates late progress, and reports stop and restart states.");
    }

    private static async Task RunsInOrderAndIgnoresStaleProgress()
    {
        var firstStarted = NewGate<IProgress<SoftwareUpdateProgress>>();
        var secondStarted = NewGate<IProgress<SoftwareUpdateProgress>>();
        var firstExit = NewGate<SoftwareUpdateResult>();
        var secondExit = NewGate<SoftwareUpdateResult>();
        var events = new EventLog();

        Task<SoftwareUpdateResult> Upgrade(SoftwareOffer offer, CancellationToken _, IProgress<SoftwareUpdateProgress>? feedback)
        {
            if (feedback is null)
                throw new InvalidOperationException("The update must receive a progress reporter.");
            if (offer.Id == Items[0].Offer.Id)
            {
                firstStarted.SetResult(feedback);
                return firstExit.Task;
            }
            secondStarted.SetResult(feedback);
            return secondExit.Task;
        }

        var run = SoftwareUpdateQueue.RunAsync(Items, Upgrade, events, CancellationToken.None);
        var first = await firstStarted.Task.WaitAsync(Deadline);
        first.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Downloading, 44));
        first.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Installing));
        Require(!secondStarted.Task.IsCompleted, "The next download began while the first installer was still active.");
        firstExit.SetResult(new SoftwareUpdateResult(false, "The first installer exited with an error."));
        var second = await secondStarted.Task.WaitAsync(Deadline);
        first.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Downloading, 99));
        second.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Downloading, 12));
        secondExit.SetResult(new SoftwareUpdateResult(true, "The second installer succeeded."));
        await run.WaitAsync(Deadline);

        var history = events.Snapshot;
        Require(history.Take(2).Select(entry => (entry.Index, entry.Stage)).SequenceEqual(
            [(0, SoftwareQueueStage.Queued), (1, SoftwareQueueStage.Queued)]), "The queue did not report both pending apps first.");
        var firstExitIndex = Array.FindIndex(history, entry => entry.Index == 0 && entry.Stage == SoftwareQueueStage.Finished);
        var secondStartIndex = Array.FindIndex(history, entry => entry.Index == 1 && entry.Stage == SoftwareQueueStage.Running);
        Require(firstExitIndex > 0 && secondStartIndex > firstExitIndex, "The next app started before the previous terminal result.");
        Require(history.Any(entry => entry.Index == 0 && entry.Progress is
            { Stage: SoftwareUpdateStage.Downloading, Percent: 44 }), "Live download percentage did not reach the queue.");
        Require(history.Any(entry => entry.Index == 0 && entry.Progress?.Stage == SoftwareUpdateStage.Installing),
            "Installer start did not reach the queue.");
        Require(!history.Any(entry => entry.Progress?.Percent == 99), "Late progress overwrote a completed update.");
        Require(history.Count(entry => entry.Stage == SoftwareQueueStage.Finished && entry.Result?.Succeeded == true) == 1 &&
            history.Count(entry => entry.Stage == SoftwareQueueStage.Finished && entry.Result?.Succeeded == false) == 1,
            "The queue lost a terminal success or failure.");
    }

    private static async Task StopsAfterTheActiveInstaller()
    {
        using var stop = new CancellationTokenSource();
        var firstStarted = NewGate<bool>();
        var firstExit = NewGate<SoftwareUpdateResult>();
        var events = new EventLog();

        Task<SoftwareUpdateResult> Upgrade(SoftwareOffer offer, CancellationToken _, IProgress<SoftwareUpdateProgress>? feedback)
        {
            Require(offer.Id == Items[0].Offer.Id, "Stop after current allowed a pending update to launch.");
            feedback?.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Installing));
            firstStarted.SetResult(true);
            return firstExit.Task;
        }

        var run = SoftwareUpdateQueue.RunAsync(Items, Upgrade, events, stop.Token);
        await firstStarted.Task.WaitAsync(Deadline);
        stop.Cancel();
        Require(!run.IsCompleted, "Stopping the queue abandoned an installer that was still active.");
        firstExit.SetResult(new SoftwareUpdateResult(true, "The active installer finished."));
        await run.WaitAsync(Deadline);

        var history = events.Snapshot;
        Require(history[^2] is { Index: 0, Stage: SoftwareQueueStage.Finished, Result.Succeeded: true } &&
            history[^1] is { Index: 1, Stage: SoftwareQueueStage.Skipped },
            "Stopping did not preserve the active outcome and mark the next app as not started.");
    }

    private static async Task StopsIfRestartIsRequired()
    {
        var events = new EventLog();
        await SoftwareUpdateQueue.RunAsync(Items, (offer, _, _) =>
        {
            Require(offer.Id == Items[0].Offer.Id, "A second installer was launched across a pending restart.");
            return Task.FromResult(new SoftwareUpdateResult(true, "Restart Windows to finish.", RestartRequired: true));
        }, events, CancellationToken.None).WaitAsync(Deadline);

        Require(events.Snapshot[^1] is
            { Index: 1, Stage: SoftwareQueueStage.Skipped, Result.Message: "Restart Windows before continuing with the remaining updates." },
            "The remaining update did not report why it requires a restart before continuing.");
    }

    private static async Task StopsDuringPreflight()
    {
        using var stop = new CancellationTokenSource();
        var checking = NewGate<bool>();
        var events = new EventLog();

        async Task<SoftwareUpdateResult> Upgrade(SoftwareOffer offer, CancellationToken token, IProgress<SoftwareUpdateProgress>? feedback)
        {
            Require(offer.Id == Items[0].Offer.Id, "A pending update reached preflight after the queue stopped.");
            feedback?.Report(new SoftwareUpdateProgress(SoftwareUpdateStage.Checking));
            checking.SetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new SoftwareUpdateResult(true, "The installer finished.");
        }

        var run = SoftwareUpdateQueue.RunAsync(Items, Upgrade, events, stop.Token);
        await checking.Task.WaitAsync(Deadline);
        stop.Cancel();
        await run.WaitAsync(Deadline);

        Require(events.Snapshot.TakeLast(2).Select(entry => (entry.Index, entry.Stage)).SequenceEqual(
            [(0, SoftwareQueueStage.Skipped), (1, SoftwareQueueStage.Skipped)]),
            "Stopping before the installer starts must mark the active preflight and the pending update as not started.");
    }

    private static TaskCompletionSource<T> NewGate<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class EventLog : IProgress<SoftwareQueueEvent>
    {
        private readonly ConcurrentQueue<SoftwareQueueEvent> events = new();
        public SoftwareQueueEvent[] Snapshot => events.ToArray();
        public void Report(SoftwareQueueEvent value) => events.Enqueue(value);
    }
}
