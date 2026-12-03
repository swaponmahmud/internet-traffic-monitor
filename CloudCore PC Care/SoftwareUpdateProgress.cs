using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudCorePcCare;

internal enum SoftwareUpdateStage { Checking, Starting, Downloading, Verifying, Installing }

internal sealed record SoftwareUpdateProgress(SoftwareUpdateStage Stage, double? Percent = null, string? Detail = null);

internal sealed partial class WinGetProgressReader(IProgress<SoftwareUpdateProgress> progress)
{
    private readonly object gate = new();
    private SoftwareUpdateProgress last = new(SoftwareUpdateStage.Checking);

    internal void Starting() => Publish(new(SoftwareUpdateStage.Starting));

    internal void ConsoleLine(string line)
    {
        lock (gate)
        {
            if (ReadConsoleProgress(line, last.Stage) is { } signal)
                PublishUnderLock(signal);
        }
    }

    internal static SoftwareUpdateProgress? ReadConsoleProgress(string raw, SoftwareUpdateStage current)
    {
        var line = ConsoleEscape().Replace(raw, "").Trim();
        if (line.StartsWith("Downloading ", StringComparison.OrdinalIgnoreCase))
            return new(SoftwareUpdateStage.Downloading);
        if (line.Equals("Successfully verified installer hash", StringComparison.OrdinalIgnoreCase))
            return new(SoftwareUpdateStage.Verifying);
        if (line.StartsWith("Starting package install", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Starting package upgrade", StringComparison.OrdinalIgnoreCase))
            return new(SoftwareUpdateStage.Installing);

        // A percent from preflight or the installer is not the installer-download percentage.
        if (current != SoftwareUpdateStage.Downloading)
            return null;

        var amount = DownloadBytes().Match(line);
        if (amount.Success &&
            TryParseNumber(amount.Groups["done"].Value, out var downloaded) &&
            TryParseNumber(amount.Groups["total"].Value, out var total))
        {
            var doneBytes = downloaded * UnitScale(amount.Groups["doneUnit"].Value);
            var totalBytes = total * UnitScale(amount.Groups["totalUnit"].Value);
            if (totalBytes > 0 && doneBytes <= totalBytes)
                return new(SoftwareUpdateStage.Downloading, 100 * (doneBytes / totalBytes),
                    $"{amount.Groups["done"].Value} {amount.Groups["doneUnit"].Value} / {amount.Groups["total"].Value} {amount.Groups["totalUnit"].Value}");
        }

        var percentage = DownloadPercentage().Match(line);
        if (percentage.Success && TryParseNumber(percentage.Groups["percent"].Value, out var percent) && percent <= 100)
            return new(SoftwareUpdateStage.Downloading, percent);

        return null;
    }

    // WinGet suppresses its progress bar on redirected output in some versions. Its own local
    // client log can still supply phase changes without guessing a percentage or matching vendor text.
    internal async Task FollowDiagnosticLogAsync(int processId, DateTime startedUtc, CancellationToken cancellationToken)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0)
            return;
        var folder = Path.Combine(local, "Packages", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe",
            "LocalState", "DiagOutputDir");
        try
        {
            StreamReader? log = null;
            try
            {
                var frames = new WinGetOutputFrames(line =>
                {
                    if (ReadDiagnosticStage(line) is { } stage)
                        Publish(new(stage));
                });
                var chunk = new char[4096];
                while (!cancellationToken.IsCancellationRequested)
                {
                    log ??= OpenDiagnosticLog(folder, processId, startedUtc);
                    if (log is null && DateTime.UtcNow - startedUtc >= TimeSpan.FromSeconds(20))
                        return;
                    if (log is not null)
                    {
                        int read;
                        while ((read = await log.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                            frames.Append(chunk.AsSpan(0, read));
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                log?.Dispose();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The diagnostic observer must always stop while the installer remains independent.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Diagnostics are optional. Continue with whatever the WinGet console reports.
        }
    }

    internal static SoftwareUpdateStage? ReadDiagnosticStage(string line)
    {
        var core = line.IndexOf(" [CORE] ", StringComparison.Ordinal);
        if (core >= 0 && line.AsSpan(core + 8).StartsWith("Downloading to path:", StringComparison.Ordinal))
            return SoftwareUpdateStage.Downloading;
        var cli = line.IndexOf(" [CLI ] ", StringComparison.Ordinal);
        if (cli < 0)
            return null;
        var message = line.AsSpan(cli + 8);
        if (message.StartsWith("Installer hash verified", StringComparison.Ordinal))
            return SoftwareUpdateStage.Verifying;
        if (message.StartsWith("Starting: '", StringComparison.Ordinal))
            return SoftwareUpdateStage.Installing;
        return null;
    }

    internal static bool MatchesDiagnosticProcess(string header, int processId) =>
        header.Contains($" [CORE] Process: winget.exe[{processId}],", StringComparison.OrdinalIgnoreCase);

    private static StreamReader? OpenDiagnosticLog(string folder, int processId, DateTime startedUtc)
    {
        if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            return null;

        var recent = new DirectoryInfo(folder).EnumerateFiles("WinGet-*.log")
            .Where(file => file.CreationTimeUtc >= startedUtc &&
                !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Take(12);
        foreach (var file in recent)
        {
            try
            {
                using var header = OpenLog(file.FullName);
                var buffer = new char[4096];
                var count = header.ReadBlock(buffer);
                if (MatchesDiagnosticProcess(new string(buffer, 0, count), processId))
                    return OpenLog(file.FullName);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A log may be rotated while WinGet is starting; try the next candidate.
            }
        }
        return null;
    }

    private static StreamReader OpenLog(string path) => new(
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
        Encoding.UTF8);

    private void Publish(SoftwareUpdateProgress state)
    {
        lock (gate)
            PublishUnderLock(state);
    }

    private void PublishUnderLock(SoftwareUpdateProgress state)
    {
        if ((int)state.Stage < (int)last.Stage || state == last)
            return;
        if (state.Stage == last.Stage && last.Percent is { } previous &&
            (state.Percent is null || state.Percent.Value < previous))
            return;
        last = state;
        progress.Report(state);
    }

    private static bool TryParseNumber(string text, out double number) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number) &&
        double.IsFinite(number);

    private static double UnitScale(string unit) => char.ToUpperInvariant(unit[0]) switch
    {
        'K' => 1024d,
        'M' => 1024d * 1024,
        'G' => 1024d * 1024 * 1024,
        'T' => 1024d * 1024 * 1024 * 1024,
        _ => 1
    };

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.NonBacktracking)]
    private static partial Regex ConsoleEscape();

    [GeneratedRegex(@"\A[\u2580-\u259F\s]*(?<done>\d+(?:[.,]\d+)?)\s*(?<doneUnit>[KMGT]?i?B)\s*/\s*(?<total>\d+(?:[.,]\d+)?)\s*(?<totalUnit>[KMGT]?i?B)\z",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DownloadBytes();

    [GeneratedRegex(@"\A[\u2580-\u259F\s]*(?<percent>\d{1,3}(?:[.,]\d+)?)\s*%\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex DownloadPercentage();
}

internal sealed class WinGetOutputFrames(Action<string> onLine)
{
    private const int MaximumLineLength = 2048;
    private readonly StringBuilder pending = new();
    private bool overflowed;

    internal void Append(ReadOnlySpan<char> chunk)
    {
        foreach (char character in chunk)
        {
            if (character is '\r' or '\n')
            {
                CompleteLine();
            }
            else if (!overflowed)
            {
                if (pending.Length == MaximumLineLength)
                    overflowed = true;
                else
                    pending.Append(character);
            }
        }
    }

    internal void CompleteLine()
    {
        if (!overflowed && pending.Length > 0)
            onLine(pending.ToString());
        pending.Clear();
        overflowed = false;
    }
}
