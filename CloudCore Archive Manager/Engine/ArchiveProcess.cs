using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudCoreArchiveManager.Engine;

internal static partial class ArchiveProcess
{
    internal static string EngineDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "Tools", "7-Zip");

    internal static async Task<string> RunAsync(
        string command,
        string archivePath,
        IEnumerable<string> options,
        string? password,
        IProgress<ArchiveProgress>? progress,
        string status,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var executable = Path.Combine(EngineDirectory, "7z.exe");
        if (!File.Exists(executable) || !File.Exists(Path.Combine(EngineDirectory, "7z.dll")))
            throw new ArchiveException("The 7-Zip engine is missing. Reinstall CloudCore Archive Manager using Setup.exe.");

        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = EngineDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { command, "-sccUTF-8", "-scsUTF-8", "-bso1", "-bse2", progress is null ? "-bsp0" : "-bsp2", "-spd" })
            start.ArgumentList.Add(argument);
        foreach (var option in options)
            start.ArgumentList.Add(option);
        var passwordSwitch = string.IsNullOrEmpty(password) ? null : $"-p{password}";
        if (passwordSwitch is not null)
            start.ArgumentList.Add(passwordSwitch);
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(archivePath);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new ArchiveException("The 7-Zip engine could not start.", innerException: exception);
        }

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        process.StandardInput.Close();

        progress?.Report(new ArchiveProgress(0, status));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = ReadDiagnosticsAsync(process.StandardError, progress, status);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
        {
            var diagnostic = (await stderr.ConfigureAwait(false)).Trim();
            if (diagnostic.Length == 0)
                diagnostic = (await stdout.ConfigureAwait(false)).Trim();
            if (passwordSwitch is not null)
                diagnostic = diagnostic.Replace(passwordSwitch, "-p[redacted]", StringComparison.Ordinal);
            var needsPassword = diagnostic.Contains("wrong password", StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Contains("enter password", StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Contains("password is incorrect", StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Contains("password required", StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Contains("cannot open encrypted archive", StringComparison.OrdinalIgnoreCase);
            if (!needsPassword && string.IsNullOrEmpty(password))
            {
                var output = await stdout.ConfigureAwait(false);
                needsPassword = output.Contains("enter password", StringComparison.OrdinalIgnoreCase);
            }

            const int diagnosticLimit = 1800;
            if (diagnostic.Length > diagnosticLimit)
                diagnostic = $"…{diagnostic[^diagnosticLimit..]}";
            var message = needsPassword
                ? (string.IsNullOrEmpty(password) ? "This archive requires a password." : "The archive password was rejected.")
                : $"7-Zip did not finish the operation (exit code {process.ExitCode}).";
            throw new ArchiveException(diagnostic.Length > 0 && !needsPassword ? $"{message}{Environment.NewLine}{diagnostic}" : message,
                needsPassword, process.ExitCode);
        }

        progress?.Report(new ArchiveProgress(100, status));
        return await stdout.ConfigureAwait(false);
    }

    private static async Task<string> ReadDiagnosticsAsync(StreamReader reader, IProgress<ArchiveProgress>? progress, string status)
    {
        var diagnostics = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[4096];
        var isProgressLine = false;
        var lastPercent = 0;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                if (character is '\r' or '\n' or '\b')
                {
                    SaveDiagnostic();
                    continue;
                }

                line.Append(character);
                if (character != '%' || isProgressLine)
                    continue;

                var match = PercentPattern().Match(line.ToString());
                if (!match.Success)
                    continue;
                isProgressLine = true;
                var percent = Math.Min(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), 99);
                if (percent <= lastPercent)
                    continue;
                lastPercent = percent;
                progress?.Report(new ArchiveProgress(percent, status));
            }
        }
        SaveDiagnostic();
        return diagnostics.ToString();

        void SaveDiagnostic()
        {
            if (!isProgressLine && line.Length > 0)
            {
                diagnostics.Append(line).AppendLine();
                if (diagnostics.Length > 64_000)
                    diagnostics.Remove(0, diagnostics.Length - 64_000);
            }
            line.Clear();
            isProgressLine = false;
        }
    }

    [GeneratedRegex(@"^[\s\b]*(\d{1,3})%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentPattern();
}
