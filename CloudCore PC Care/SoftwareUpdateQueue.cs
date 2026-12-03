namespace CloudCorePcCare;

internal sealed record SoftwareQueueItem(string Name, SoftwareOffer Offer);

internal enum SoftwareQueueStage { Queued, Running, Finished, Skipped }

internal sealed record SoftwareQueueEvent(int Index, SoftwareQueueStage Stage,
    SoftwareUpdateProgress? Progress = null, SoftwareUpdateResult? Result = null);

internal static class SoftwareUpdateQueue
{
    internal static async Task RunAsync(IReadOnlyList<SoftwareQueueItem> items,
        Func<SoftwareOffer, CancellationToken, IProgress<SoftwareUpdateProgress>?, Task<SoftwareUpdateResult>> update,
        IProgress<SoftwareQueueEvent> progress, CancellationToken token)
    {
        var queue = items.ToArray();
        for (var index = 0; index < queue.Length; index++)
            progress.Report(new SoftwareQueueEvent(index, SoftwareQueueStage.Queued));

        string? stopReason = null;
        for (var index = 0; index < queue.Length; index++)
        {
            if (token.IsCancellationRequested)
                stopReason ??= "The queue was stopped before this update started.";
            if (stopReason is not null)
            {
                progress.Report(new SoftwareQueueEvent(index, SoftwareQueueStage.Skipped,
                    Result: new SoftwareUpdateResult(false, stopReason)));
                continue;
            }

            var active = new ActiveUpdateProgress(index, progress);
            progress.Report(new SoftwareQueueEvent(index, SoftwareQueueStage.Running));
            SoftwareUpdateResult result;
            try
            {
                // The update task encompasses both the download and the active installer.
                // The next item waits for that task, including when the queue is stopped.
                result = await update(queue[index].Offer, token, active).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                stopReason = "The queue was stopped before this update started.";
                active.Complete(SoftwareQueueStage.Skipped, new SoftwareUpdateResult(false, stopReason));
                continue;
            }
            catch (Exception error)
            {
                result = new SoftwareUpdateResult(false, $"The update could not be completed. {error.Message}");
            }

            active.Complete(SoftwareQueueStage.Finished, result);
            if (result.RestartRequired)
                stopReason = "Restart Windows before continuing with the remaining updates.";
        }
    }

    private sealed class ActiveUpdateProgress(int index, IProgress<SoftwareQueueEvent> queue) : IProgress<SoftwareUpdateProgress>
    {
        private readonly object gate = new();
        private bool finished;

        public void Report(SoftwareUpdateProgress value)
        {
            lock (gate)
            {
                if (!finished)
                    queue.Report(new SoftwareQueueEvent(index, SoftwareQueueStage.Running, value));
            }
        }

        public void Complete(SoftwareQueueStage stage, SoftwareUpdateResult result)
        {
            lock (gate)
            {
                finished = true;
                queue.Report(new SoftwareQueueEvent(index, stage, Result: result));
            }
        }
    }
}
