using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CloudCorePcCare;

internal sealed record SoftwareOffer(string Id, string InstalledVersion, string AvailableVersion);
internal sealed record SoftwareUpdateResult(bool Succeeded, string Message, bool RestartRequired = false);

internal static partial class UpdateAudit
{
    private const int DetailLimit = 100;
    private const int WinGetNoPackages = unchecked((int)0x8A150014);
    private const string WindowsCache = "Windows Update cache; results can be older than the online catalog.";
    private const string WinGetCoverage = "WinGet covers installed apps matched to the Microsoft community catalog.";

    private const string CachedUpdatesScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $session = New-Object -ComObject Microsoft.Update.Session
        $session.ClientApplicationID = 'CloudCore PC Care'
        $searcher = $session.CreateUpdateSearcher()
        $searcher.Online = $false
        $searcher.CanAutomaticallyUpgradeService = $false
        $result = $searcher.Search('IsInstalled=0 and IsHidden=0')
        $updates = $result.Updates
        $limit = [Math]::Min([int]$updates.Count, 1000)
        $items = @(
            for ($i = 0; $i -lt $limit; $i++) {
                $update = $updates.Item($i)
                [pscustomobject]@{
                    Type = [int]$update.Type
                    Title = [string]$update.Title
                }
            }
        )
        [pscustomobject]@{
            ResultCode = [int]$result.ResultCode
            Truncated = ($limit -lt $updates.Count)
            Items = $items
        } | ConvertTo-Json -Depth 4 -Compress
        """;

    private const string WinGetLocationScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        Import-Module (Join-Path $PSHOME 'Modules\Appx\Appx.psd1')
        $app = Get-AppxPackage -Name Microsoft.DesktopAppInstaller |
            Where-Object { $_.PackageFamilyName -eq 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe' -and
                $_.SignatureKind -in @('Store', 'System') } |
            Select-Object -First 1
        if ($app -and $app.InstallLocation) {
            Join-Path $app.InstallLocation 'winget.exe'
        }
        """;

    public static async Task<IReadOnlyList<ScanReading>> ScanAsync(CancellationToken cancellationToken)
    {
        var (windows, desktop) = await ReadOffersAsync(cancellationToken).ConfigureAwait(false);
        var drivers = windows.Drivers;
        var driverState = !windows.Available ? ScanState.Unavailable
            : windows.Partial ? ScanState.Partial
            : drivers.Count > 0 ? ScanState.Attention : ScanState.Complete;
        var driverStatus = !windows.Available ? "Cache unavailable"
            : drivers.Count == 0 ? "None found in cache"
            : $"{drivers.Count:N0}{(windows.Truncated ? "+" : "")} cached driver offers";
        var driverNote = windows.Available ? WindowsCache + (windows.Partial ? " Windows returned partial results." : "")
            : windows.Note;

        return
        [
            new(ScanArea.OutdatedDrivers, driverState, driverStatus, driverNote, LimitDetails(drivers)),
            SoftwareReading(windows, desktop)
        ];
    }

    public static async Task<ScanReading> ScanSoftwareAsync(CancellationToken cancellationToken)
    {
        var (windows, desktop) = await ReadOffersAsync(cancellationToken).ConfigureAwait(false);
        return SoftwareReading(windows, desktop);
    }

    private static async Task<(WindowsOffers Windows, DesktopOffers Desktop)> ReadOffersAsync(CancellationToken cancellationToken)
    {
        var windows = ReadWindowsCacheAsync(cancellationToken);
        var desktop = ReadDesktopOffersAsync(cancellationToken);
        await Task.WhenAll(windows, desktop).ConfigureAwait(false);
        return (await windows.ConfigureAwait(false), await desktop.ConfigureAwait(false));
    }

    private static ScanReading SoftwareReading(WindowsOffers windows, DesktopOffers desktop)
    {
        // Keep all WinGet results available to the queue, regardless of how many Windows reports
        // are present. Cached Windows offers have no update action and can keep a bounded preview.
        var softwareItems = desktop.Items.Concat(LimitDetails(windows.Software)).ToArray();
        var softwareCount = desktop.Items.Count + windows.Software.Count;
        var softwareState = !desktop.Available && !windows.Available ? ScanState.Unavailable
            : !desktop.Available || desktop.Partial || !windows.Available || windows.Partial ? ScanState.Partial
            : softwareCount > 0 ? ScanState.Attention : ScanState.Complete;
        var softwareStatus = softwareCount > 0 ? $"{softwareCount:N0}{(windows.Truncated ? "+" : "")} offers found"
            : softwareState switch
            {
                ScanState.Unavailable => "Check unavailable",
                ScanState.Partial => "Partial check",
                _ => "None found in checked catalogs"
            };
        var softwareNote = $"{desktop.Note} Select a verified WinGet offer to update it. Windows Update cache entries are report-only.";
        if (!windows.Available)
            softwareNote += $" {windows.Note}";
        return new(ScanArea.OutdatedSoftware, softwareState, softwareStatus, softwareNote, softwareItems);
    }

    private static async Task<WindowsOffers> ReadWindowsCacheAsync(CancellationToken cancellationToken)
    {
        var command = await RunPowerShellAsync(CachedUpdatesScript, TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
        if (command.ExitCode != 0)
            return new(false, false, false, $"Windows Update cache: {command.Failure}.", [], []);

        try
        {
            var report = JsonSerializer.Deserialize<WindowsCachePayload>(command.Output);
            if (report is null || report.ResultCode is not (2 or 3) || report.Items is null)
                return new(false, false, false, "Windows Update did not return a usable cached catalog.", [], []);

            return new(true, report.ResultCode == 3 || report.Truncated, report.Truncated, WindowsCache,
                ReadWindowsEntries(report.Items, 2), ReadWindowsEntries(report.Items, 1));
        }
        catch (JsonException)
        {
            return new(false, false, false, "Windows Update returned an unreadable cached catalog.", [], []);
        }
    }

    private static ScanDetail[] ReadWindowsEntries(IEnumerable<WindowsCacheItem> entries, int type) =>
        entries.Where(item => item.Type == type && !string.IsNullOrWhiteSpace(item.Title))
            .Select(item => new ScanDetail(DisplayText(item.Title!), "Windows Update cache · Report only"))
            .ToArray();

    private static async Task<DesktopOffers> ReadDesktopOffersAsync(CancellationToken cancellationToken)
    {
        var winget = await FindWinGetAsync(cancellationToken).ConfigureAwait(false);
        if (winget is null)
            return new(false, false, "WinGet from Microsoft App Installer is unavailable.", []);

        if (!await VerifySourceAsync(winget, cancellationToken).ConfigureAwait(false))
            return new(false, false, "The default Microsoft WinGet catalog could not be verified.", []);

        var list = await RunCommandAsync(winget, ["list", "--upgrade-available", "--source", "winget", "--disable-interactivity"],
            TimeSpan.FromSeconds(28), cancellationToken).ConfigureAwait(false);
        if (list.ExitCode == WinGetNoPackages)
            return new(true, true, $"{WinGetCoverage} WinGet reported no comparable packages.", []);
        if (list.ExitCode != 0)
            return new(false, false, $"WinGet check: {list.Failure}.", []);

        var parsed = ReadWingetTable(list.Output);
        if (parsed.Items.Count == 0 && !parsed.ConfirmedEmpty)
            return new(true, true, $"{WinGetCoverage} Its result could not be fully interpreted.", []);
        var partial = parsed.Partial || !string.IsNullOrWhiteSpace(list.Error);
        return new(true, partial,
            WinGetCoverage + (partial ? " Some output could not be interpreted." : ""), parsed.Items);
    }

    public static async Task<SoftwareUpdateResult> UpgradeAsync(SoftwareOffer offer, CancellationToken cancellationToken,
        IProgress<SoftwareUpdateProgress>? progress = null)
    {
        var args = UpgradeArguments(offer);
        if (args is null)
            return new(false, "This offer does not identify a specific package and version.");

        progress?.Report(new(SoftwareUpdateStage.Checking));
        var winget = await FindWinGetAsync(cancellationToken).ConfigureAwait(false);
        if (winget is null)
            return new(false, "WinGet from Microsoft App Installer is unavailable.");
        if (!await VerifySourceAsync(winget, cancellationToken).ConfigureAwait(false))
            return new(false, "Could not verify the Microsoft WinGet catalog. Scan again after checking App Installer.");

        var list = await RunCommandAsync(winget, ["list", "--id", offer.Id, "--exact", "--upgrade-available",
            "--source", "winget", "--disable-interactivity"], TimeSpan.FromSeconds(28), cancellationToken).ConfigureAwait(false);
        if (list.ExitCode is WinGetNoPackages or unchecked((int)0x8A15002B))
            return new(false, "WinGet no longer reports this update. The app may already be up to date.");
        if (list.ExitCode != 0)
            return new(false, $"Could not verify this update: {DescribeUpgradeExit(list.ExitCode, list.Failure).Message}");

        var parsed = ReadWingetTable(list.Output);
        if (parsed.ConfirmedEmpty)
            return new(false, "WinGet no longer reports this update. The app may already be up to date.");
        if (parsed.Partial || !IsSameOffer(parsed.Items, offer))
            return new(false, "The installed app or offered version changed, or WinGet could not identify it uniquely. Scan again to review the current update.");

        if (!await VerifySourceAsync(winget, cancellationToken).ConfigureAwait(false))
            return new(false, "The Microsoft WinGet catalog could no longer be verified.");

        return await RunUpgradeAsync(winget, args, cancellationToken, progress).ConfigureAwait(false);
    }

    private static async Task<string?> FindWinGetAsync(CancellationToken cancellationToken)
    {
        var location = await RunPowerShellAsync(WinGetLocationScript, TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        var winget = location.Output.Trim();
        return location.ExitCode == 0 && Path.IsPathFullyQualified(winget) && Path.GetPathRoot(winget)?.Length == 3 &&
            Path.GetFileName(winget).Equals("winget.exe", StringComparison.OrdinalIgnoreCase)
            ? winget : null;
    }

    private static async Task<bool> VerifySourceAsync(string winget, CancellationToken cancellationToken)
    {
        var source = await RunCommandAsync(winget, ["source", "export", "--name", "winget", "--disable-interactivity"],
            TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
        return source.ExitCode == 0 && IsMicrosoftSource(source.Output);
    }

    internal static bool IsSameOffer(IReadOnlyList<ScanDetail> items, SoftwareOffer offer) =>
        items.Count == 1 && items[0].Software == offer;

    internal static string[]? UpgradeArguments(SoftwareOffer offer)
    {
        if (!IsValidOffer(offer))
            return null;

        return ["upgrade", "--id", offer.Id, "--exact", "--source", "winget",
            "--version", offer.AvailableVersion, "--interactive", "--disable-interactivity"];
    }

    private static bool IsValidOffer(SoftwareOffer offer) => offer.Id.Length is > 0 and <= 128 &&
        PackageId().IsMatch(offer.Id) && IsExactVersion(offer.InstalledVersion) && IsExactVersion(offer.AvailableVersion) &&
        !offer.InstalledVersion.Equals(offer.AvailableVersion, StringComparison.OrdinalIgnoreCase);

    private static bool IsExactVersion(string version) =>
        version.Length is > 0 and <= 128 && PackageVersion().IsMatch(version) &&
        version.Any(char.IsAsciiDigit) && !version.Contains("..", StringComparison.Ordinal);

    internal static bool IsMicrosoftSource(string output)
    {
        try
        {
            var source = JsonSerializer.Deserialize<WinGetSource>(output);
            return source is
            {
                Name: "winget",
                Type: "Microsoft.PreIndexed.Package",
                Identifier: "Microsoft.Winget.Source_8wekyb3d8bbwe"
            } &&
                Uri.TryCreate(source.Arg, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                uri.IdnHost.Equals("cdn.winget.microsoft.com", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.TrimEnd('/') == "/cache" &&
                uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static (IReadOnlyList<ScanDetail> Items, bool Partial, bool ConfirmedEmpty) ReadWingetTable(string output)
    {
        // WinGet's list command is a display table, so interpret only the shape we can recognize.
        // A failed or changing output format must never be presented as a clean scan.
        var items = new List<ScanDetail>();
        var identities = new List<string>();
        var recentHeader = false;
        var sawUninterpretedOutput = false;
        var confirmedEmpty = false;
        var contentBeforeHeader = 0;
        foreach (var raw in ConsoleEscape().Replace(output, "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line is "-" or "\\" or "|" or "/" || WingetProgress().IsMatch(line))
                continue;
            if (line.Length >= 12 && line.All(ch => ch == '-'))
            {
                if (!recentHeader && contentBeforeHeader != 1)
                    sawUninterpretedOutput = true;
                recentHeader = true;
                continue;
            }
            if (line is "No available upgrade found." or "No packages need an update.")
            {
                confirmedEmpty = true;
                continue;
            }
            if (!recentHeader)
            {
                contentBeforeHeader++;
                continue;
            }
            var match = WingetRow().Match(line);
            if (!match.Success)
            {
                if (!WingetTotal().IsMatch(line))
                    sawUninterpretedOutput = true;
                continue;
            }
            var name = DisplayText(match.Groups["name"].Value);
            var id = match.Groups["id"].Value;
            var installed = match.Groups["installed"].Value;
            var available = match.Groups["available"].Value;
            if (name.Length == 0 || !installed.Any(char.IsDigit) || !available.Any(char.IsDigit))
            {
                sawUninterpretedOutput = true;
                continue;
            }
            var offer = new SoftwareOffer(id, installed, available);
            items.Add(new ScanDetail(name, $"WinGet · {id} · {installed} → {available}", Software: IsValidOffer(offer) ? offer : null));
            identities.Add(id);
        }
        var duplicateIds = identities.GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Software is null || duplicateIds.Contains(identities[i]))
                items[i] = items[i] with { Software = null, Detail = items[i].Detail + " · Report only" };
        }
        return (items, sawUninterpretedOutput, confirmedEmpty && !recentHeader && contentBeforeHeader == 0);
    }

    private static string DisplayText(string value) =>
        new string(value.Where(ch => !char.IsControl(ch)).Take(350).ToArray()).Trim();

    private static IReadOnlyList<ScanDetail> LimitDetails(IReadOnlyList<ScanDetail> details)
    {
        if (details.Count <= DetailLimit)
            return details;
        return details.Take(DetailLimit).Append(new ScanDetail("Additional results",
            $"{details.Count - DetailLimit:N0} more offers omitted from the preview.")).ToArray();
    }

    private static Task<CommandResult> RunPowerShellAsync(string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var command = "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false);\n" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        return RunCommandAsync(powerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
            timeout, cancellationToken);
    }

    private static ProcessStartInfo CreateProcess(string application, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(application)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task<CommandResult> RunCommandAsync(string application, IReadOnlyList<string> arguments,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateProcess(application, arguments) };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            if (!process.Start())
                return new(null, "", "", "provider could not start");
            process.StandardInput.Close();
            var output = ReadBoundedAsync(process.StandardOutput, deadline.Token);
            var error = ReadBoundedAsync(process.StandardError, deadline.Token);
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, error).ConfigureAwait(false);
            var exit = process.ExitCode;
            return new(exit, await output.ConfigureAwait(false), await error.ConfigureAwait(false),
                $"provider returned 0x{exit:X8}");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                // The process can exit between checking and stopping it.
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(null, "", "", "provider timed out");
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new(null, "", "", "provider could not be read");
        }
    }

    private static async Task<SoftwareUpdateResult> RunUpgradeAsync(string winget, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken, IProgress<SoftwareUpdateProgress>? progress)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateProcess(winget, arguments) };
        using var pipes = new CancellationTokenSource();
        using var diagnostics = new CancellationTokenSource();
        Task followLog = Task.CompletedTask;
        var startTime = DateTime.UtcNow;
        try
        {
            if (!process.Start())
                return new(false, "WinGet could not start.");

            process.StandardInput.Close();
            var reader = progress is null ? null : new WinGetProgressReader(progress);
            reader?.Starting();
            Action<string>? onLine = reader is null ? null : reader.ConsoleLine;
            var output = ReadBoundedAsync(process.StandardOutput, pipes.Token, onLine);
            var error = ReadBoundedAsync(process.StandardError, pipes.Token, onLine);
            if (reader is not null)
                followLog = reader.FollowDiagnosticLogAsync(process.Id, startTime, diagnostics.Token);

            // Once the vendor installer has started, leave it running until it reports its own result.
            // Only the read-only checks above have a deadline or kill processes on cancellation.
            await process.WaitForExitAsync().ConfigureAwait(false);
            diagnostics.Cancel();
            pipes.CancelAfter(TimeSpan.FromSeconds(3));
            var requiresRestart = false;
            try
            {
                await Task.WhenAll(output, error).ConfigureAwait(false);
                requiresRestart = MentionsRestart(await output.ConfigureAwait(false)) ||
                    MentionsRestart(await error.ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is OperationCanceledException or IOException)
            {
                // A detached helper can keep an inherited pipe open even after WinGet finishes.
            }
            return DescribeUpgradeExit(process.ExitCode, restartNotice: requiresRestart);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return new(false, "The installer or administrator prompt was canceled.");
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return new(false, "Could not start or read the WinGet update process.");
        }
        finally
        {
            diagnostics.Cancel();
            await followLog.ConfigureAwait(false);
        }
    }

    private static bool MentionsRestart(string text) =>
        ConsoleEscape().Replace(text, "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.Trim().Equals("Restart your PC to finish installation.", StringComparison.OrdinalIgnoreCase));

    internal static SoftwareUpdateResult DescribeUpgradeExit(int? exitCode, string? failure = null, bool restartNotice = false)
    {
        if (exitCode is null)
            return new(false, failure ?? "WinGet did not return an exit code.");

        return unchecked((uint)exitCode.Value) switch
        {
            0 when !restartNotice => new(true, "WinGet completed the update. Follow any restart instructions from the installer."),
            0 or 3010 or 0x8A150109 => new(true, "WinGet installed the update. Restart Windows to finish.", RestartRequired: true),
            1641 or 0x8A15010B => new(true, "The vendor installer reported that it started a Windows restart.", RestartRequired: true),
            0x8A15010A => new(false, "Restart Windows before trying this update again.", RestartRequired: true),
            0x8A150014 or 0x8A15002B or 0x8A15004F or 0x8A150061 or 0x8A15010D or 0x8A15010E =>
                new(false, "The offered version is no longer applicable. The app may already be up to date."),
            0x8A150005 or 0x8A15010C or 1223 or 1602 => new(false, "The update was canceled."),
            0x8A150101 or 0x8A150103 or 0x8A150111 => new(false, "Close the app and retry. Windows says the package or one of its files is in use."),
            0x8A150102 or 1618 => new(false, "Another Windows installation is in progress. Try again when it finishes."),
            0x8A150041 or 0x8A150046 => new(false, "WinGet requires source or package agreement acceptance. Review the terms in WinGet before retrying."),
            0x8A150019 => new(false, "The vendor requires administrator permission for this update."),
            0x8A15003A or 0x8A15010F => new(false, "Windows or organization policy blocked this update."),
            0x8A150011 or 0x8A15002D or 0x8A15002E => new(false, "WinGet blocked the installer because verification failed."),
            0x8A150008 or 0x8A150107 => new(false, "The installer could not be downloaded. Check the internet connection and try again."),
            0x8A150010 or 0x8A150114 => new(false, "WinGet found no installer that can upgrade this app on this PC."),
            0x8A150068 => new(false, "This app is pinned in WinGet and cannot be upgraded with the current pin."),
            _ => new(false, $"WinGet could not complete the update (0x{unchecked((uint)exitCode.Value):X8}). Check the vendor installer or WinGet logs for details.")
        };
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken,
        Action<string>? onLine = null)
    {
        const int maxLength = 300_000;
        var text = new StringBuilder();
        var buffer = new char[4096];
        var frames = onLine is null ? null : new WinGetOutputFrames(onLine);
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            var remaining = maxLength - text.Length;
            if (remaining > 0)
                text.Append(buffer, 0, Math.Min(remaining, count));
            frames?.Append(buffer.AsSpan(0, count));
        }
        frames?.CompleteLine();
        return text.ToString();
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.NonBacktracking)]
    private static partial Regex ConsoleEscape();

    [GeneratedRegex(@"^(?<name>\S.*?)\s+(?<id>[a-z0-9_-]+(?:\.[a-z0-9_-]+)+)\s+(?<installed><?\s*[a-z0-9.+_-]+)\s+(?<available>[a-z0-9.+_-]+)(?:\s+winget)?$",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WingetRow();

    [GeneratedRegex(@"^\d+ upgrade(?:s)? available\.$", RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WingetTotal();

    [GeneratedRegex(@"\A(?:[\u2580-\u259F]+|(?:[\u2580-\u259F]+\s*)?(?:\d+(?:[.,]\d+)?\s*%|\d+(?:[.,]\d+)?\s*[KMGT]?i?B\s*/\s*\d+(?:[.,]\d+)?\s*[KMGT]?i?B))\z",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WingetProgress();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*(?:\.[A-Za-z0-9][A-Za-z0-9_-]*)+\z", RegexOptions.NonBacktracking)]
    private static partial Regex PackageId();

    [GeneratedRegex(@"\A[A-Za-z0-9](?:[A-Za-z0-9.+_-]*[A-Za-z0-9])?\z", RegexOptions.NonBacktracking)]
    private static partial Regex PackageVersion();

    private sealed record CommandResult(int? ExitCode, string Output, string Error, string Failure);
    private sealed record WindowsCachePayload(int ResultCode, bool Truncated, WindowsCacheItem[]? Items);
    private sealed record WindowsCacheItem(int Type, string? Title);
    private sealed record WinGetSource(string? Name, string? Arg, string? Type, string? Identifier);
    private sealed record WindowsOffers(bool Available, bool Partial, bool Truncated, string Note,
        IReadOnlyList<ScanDetail> Drivers, IReadOnlyList<ScanDetail> Software);
    private sealed record DesktopOffers(bool Available, bool Partial, string Note, IReadOnlyList<ScanDetail> Items);
}
