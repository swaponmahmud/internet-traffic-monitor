using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace CloudCorePcCare;

internal static class SecurityAudit
{
    private const uint FirewallProvider = 0x1;
    private const uint AntivirusProvider = 0x4;
    private const int MaxThreatDetails = 20;
    private const int EventLimit = 50;
    private const string DefenderScript = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        try {
            Import-Module (Join-Path $PSHOME 'Modules\Defender\Defender.psd1')
            $active = @(Defender\Get-MpThreat | Where-Object { $_.IsActive -eq $true })
            $monitoring = $false
            try {
                $status = Defender\Get-MpComputerStatus
                $monitoring = $status.AntivirusEnabled -eq $true -and $status.AMRunningMode -eq 'Normal'
            } catch {}
            $names = @($active | Select-Object -First 20 | ForEach-Object { [string]$_.ThreatName })
            @{ Source = 'History'; Monitoring = $monitoring; Count = $active.Count; Names = $names } | ConvertTo-Json -Compress
        } catch {
            try {
                Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Diagnostics\Microsoft.PowerShell.Diagnostics.psd1')
                $filter = @{
                    LogName = 'Microsoft-Windows-Windows Defender/Operational'
                    Id = 1116
                    StartTime = (Get-Date).AddDays(-7)
                }
                $log = Microsoft.PowerShell.Diagnostics\Get-WinEvent -ListLog $filter.LogName
                if (-not $log.IsEnabled) { exit 2 }
                $events = @()
                try {
                    $events = @(Microsoft.PowerShell.Diagnostics\Get-WinEvent -FilterHashtable $filter -MaxEvents 50)
                } catch {
                    if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound,*') { throw }
                }
                $names = @($events | Select-Object -First 20 | ForEach-Object {
                    $data = ([xml]$_.ToXml()).Event.EventData.Data
                    $threat = $data | Where-Object { $_.Name -eq 'Threat Name' } | Select-Object -First 1
                    if ($null -ne $threat) { [string]$threat.'#text' } else { 'Defender detection event' }
                })
                @{ Source = 'Events'; Monitoring = $false; Count = $events.Count; Names = $names } | ConvertTo-Json -Compress
            } catch { exit 2 }
        }
        """;

    public static async Task<IReadOnlyList<ScanReading>> ScanAsync(CancellationToken cancellationToken)
    {
        var protection = Task.Run(() => new[]
        {
            ReadProvider(ScanArea.AntivirusProtection, AntivirusProvider),
            ReadFirewall()
        }, cancellationToken);
        var threats = ReadThreatsAsync(cancellationToken);
        await Task.WhenAll(protection, threats).ConfigureAwait(false);
        return [.. await protection.ConfigureAwait(false), await threats.ConfigureAwait(false)];
    }

    private static ScanReading ReadProvider(ScanArea area, uint provider)
    {
        try
        {
            // S_FALSE means Security Center is unavailable, even if the health out parameter is Poor.
            return WscGetSecurityProviderHealth(provider, out var health) == 0 ? health switch
            {
                ProviderHealth.Good => new(area, ScanState.Complete, "Healthy",
                    "Windows Security Center reports a healthy provider status.", []),
                ProviderHealth.Poor => new(area, ScanState.Attention, "Needs attention",
                    "Windows Security Center reports a problem. Review the registered provider in Windows Security.", []),
                ProviderHealth.Snoozed => new(area, ScanState.Attention, "Protection paused",
                    "Windows Security Center reports that protection is snoozed.", []),
                _ => Unavailable(area, "Windows Security Center is not monitoring this protection category.")
            } : Unavailable(area, "Windows Security Center did not return provider status.");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return Unavailable(area, "Windows Security Center is unavailable.");
        }
    }

    private static ScanReading ReadFirewall()
    {
        var aggregate = ReadProvider(ScanArea.Firewall, FirewallProvider);
        var profiles = new List<ScanDetail>();
        bool someDisabled = false;
        object? policy = null;
        try
        {
            // Read the local settings for active profiles. Group Policy may override these settings.
            var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
            policy = Activator.CreateInstance(policyType);
            if (policy is not null)
            {
                var type = policy.GetType();
                const BindingFlags get = BindingFlags.GetProperty;
                int active = (int)type.InvokeMember("CurrentProfileTypes", get, null, policy, null)!;
                foreach (var (flag, name) in new[] { (1, "Domain"), (2, "Private"), (4, "Public") })
                {
                    if ((active & flag) == 0)
                        continue;
                    bool enabled = (bool)type.InvokeMember("FirewallEnabled", get, null, policy, [flag])!;
                    profiles.Add(new ScanDetail(name, enabled ? "On in local Windows Firewall policy" : "Off in local Windows Firewall policy"));
                    someDisabled |= !enabled;
                }
            }
        }
        catch (Exception error) when (error is COMException or TargetInvocationException or MissingMemberException or
            InvalidCastException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Keep the independently obtained Security Center status when profile policy is unavailable.
        }
        finally
        {
            if (policy is not null && Marshal.IsComObject(policy))
                Marshal.FinalReleaseComObject(policy);
        }
        if (profiles.Count == 0)
            return aggregate;

        const string profileNote = " Profile details show local Windows Firewall settings. Group Policy can override them.";
        if (aggregate.State == ScanState.Unavailable)
            return new ScanReading(ScanArea.Firewall, ScanState.Partial, "Local profile status",
                aggregate.Note + profileNote, profiles);
        if (aggregate.State == ScanState.Complete && someDisabled)
            return new ScanReading(ScanArea.Firewall, ScanState.Partial, "Review local profile settings",
                aggregate.Note + profileNote, profiles);
        return new ScanReading(aggregate.Area, aggregate.State, aggregate.Status, aggregate.Note + profileNote, profiles);
    }

    private static async Task<ScanReading> ReadThreatsAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(16));
        var powerShellHome = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
        var start = new ProcessStartInfo(Path.Combine(powerShellHome, "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["PSModulePath"] = Path.Combine(powerShellHome, "Modules");
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", DefenderScript })
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            started = process.Start();
            if (!started)
                return ThreatsUnavailable();
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? ParseThreatReport(await output.ConfigureAwait(false)) : ThreatsUnavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unavailable(ScanArea.SpywareThreats, "Microsoft Defender did not return information in time.");
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            return ThreatsUnavailable();
        }
        finally
        {
            if (started && deadline.IsCancellationRequested)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }
        }
    }

    internal static ScanReading ParseThreatReport(string output)
    {
        try
        {
            var report = JsonSerializer.Deserialize<DefenderReport>(output);
            if (report is null || report.Count < 0 || report.Names is null)
                return ThreatsUnavailable();

            var details = report.Names.Take(MaxThreatDetails)
                .Select(name => new ScanDetail(string.IsNullOrWhiteSpace(name) ? "Microsoft Defender detection" : name,
                    report.Source == "History" ? "Marked active in Defender history" : "Recorded by Defender within the last seven days"))
                .ToArray();
            if (report.Source == "Events")
            {
                string status = report.Count == 0 ? "No recent Defender events" :
                    report.Count >= EventLimit ? $"{EventLimit}+ recent Defender events" : $"{report.Count:N0} recent Defender events";
                return new ScanReading(ScanArea.SpywareThreats, ScanState.Partial, status,
                    "Defender detection events from the last seven days were available. These events do not confirm whether threats are still active.", details);
            }
            if (report.Source != "History")
                return ThreatsUnavailable();
            if (report.Count > 0)
                return new ScanReading(ScanArea.SpywareThreats, ScanState.Attention,
                    $"{report.Count:N0} active Defender detections",
                    "Microsoft Defender reports active malware or unwanted-software detections. Review them in Windows Security.", details);
            if (!report.Monitoring)
                return new ScanReading(ScanArea.SpywareThreats, ScanState.Partial, "Defender coverage limited",
                    "No active detection was recorded in Defender history. Active Defender monitoring could not be confirmed.", []);
            return new ScanReading(ScanArea.SpywareThreats, ScanState.Complete, "No active Defender detections",
                "Checked existing Microsoft Defender detections. Run a scan in Windows Security to check current files.", []);
        }
        catch (JsonException)
        {
            return ThreatsUnavailable();
        }
    }

    private static ScanReading ThreatsUnavailable() => Unavailable(ScanArea.SpywareThreats,
        "Microsoft Defender detection information is unavailable. If another provider is active, check that provider's history.");

    private static ScanReading Unavailable(ScanArea area, string note) =>
        new(area, ScanState.Unavailable, "Unavailable", note, []);

    private sealed record DefenderReport(string Source, bool Monitoring, int Count, string[] Names);
    private enum ProviderHealth { Good, NotMonitored, Poor, Snoozed }

    [DllImport("wscapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WscGetSecurityProviderHealth(uint providers, out ProviderHealth health);
}
