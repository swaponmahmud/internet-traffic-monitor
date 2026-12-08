using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TemporaryDirectory = CloudCoreArchiveManager.Engine.ArchiveService.TemporaryDirectory;

namespace CloudCoreArchiveManager.Engine;

public sealed record RarCreationOptions(
    int CompressionLevel = 5,
    string? Password = null,
    bool EncryptFileNames = false,
    bool Solid = false,
    long? VolumeSizeBytes = null,
    int? RecoveryRecordPercent = null,
    int? RecoveryVolumeCount = null,
    bool Lock = false,
    string? Comment = null,
    bool SelfExtracting = false);

public sealed partial class RarTools
{
    private const string MissingRar = "Install a licensed copy of WinRAR 7.23 or later to use these RAR commands.";
    private readonly string? executable = FindExecutable();

    public bool IsAvailable => executable is not null && File.Exists(executable);

    public async Task<IReadOnlyList<string>> CreateAsync(
        string archivePath, IReadOnlyList<string> sources, RarCreationOptions options,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        string path = Path.GetFullPath(archivePath);
        RequireExtension(path, options.SelfExtracting ? ".exe" : ".rar");
        if (options.CompressionLevel is < 0 or > 9)
            throw new ArgumentOutOfRangeException(nameof(options.CompressionLevel));
        if (options.EncryptFileNames && string.IsNullOrEmpty(options.Password))
            throw new ArchiveException("Set a password to encrypt archive names.");
        if (options.VolumeSizeBytes is <= 0)
            throw new ArchiveException("Volume size must be positive.");
        if (options.RecoveryVolumeCount.HasValue && !options.VolumeSizeBytes.HasValue)
            throw new ArchiveException("Recovery volumes require a split RAR archive.");
        if (options.SelfExtracting && !string.IsNullOrEmpty(options.Comment))
            throw new ArchiveException("Create the self-extracting archive without a comment.");
        ValidateRecoveryPercent(options.RecoveryRecordPercent);
        ValidateVolumeCount(options.RecoveryVolumeCount);
        string outputDirectory = Path.GetDirectoryName(path)!;
        if (File.Exists(path) || Directory.Exists(path))
            throw new ArchiveException("An item with the archive's name already exists.");

        string[] inputs = await Task.Run(() => ArchiveService.PrepareSources(sources, path, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        ArchiveService.EnsureSafeDirectory(outputDirectory);
        using var output = new TemporaryDirectory(outputDirectory);
        using var work = new TemporaryDirectory(outputDirectory);
        string inputList = Path.Combine(work.Path, "sources.txt");
        await File.WriteAllLinesAsync(inputList, inputs, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);

        int level = options.CompressionLevel == 0 ? 0 : (options.CompressionLevel + 1) / 2;
        var switches = new List<string?> { "-ep1", NumberSwitch("-m", level),
            PasswordSwitch(options.Password, options.EncryptFileNames), options.Solid ? "-s" : "-s-" };
        if (options.SelfExtracting)
            switches.Add("-sfx");
        if (options.VolumeSizeBytes is long bytes)
            switches.Add(NumberSwitch("-v", bytes) + "b");
        if (options.RecoveryRecordPercent is int percent)
            switches.Add(NumberSwitch("-rr", percent));
        if (options.RecoveryVolumeCount is int volumeCount)
            switches.Add(NumberSwitch("-rv", volumeCount));
        if (options.Lock)
            switches.Add("-k");
        if (!string.IsNullOrEmpty(options.Comment))
            switches.AddRange(await WriteCommentAsync(work.Path, options.Comment, cancellationToken).ConfigureAwait(false));

        string staged = Path.Combine(output.Path, Path.GetFileName(path));
        await RunAsync("a", switches, [staged, "@" + inputList], work.Path, progress, cancellationToken).ConfigureAwait(false);
        return Publish(output.Path, outputDirectory, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> RepairAsync(
        string archivePath, string outputDirectory, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        string source = GetSingleArchive(archivePath);
        string destination = Path.GetFullPath(outputDirectory);
        ArchiveService.EnsureSafeDirectory(destination);
        using var output = new TemporaryDirectory(destination);
        await RunAsync("r", [PasswordSwitch(password)], [source, output.Path + Path.DirectorySeparatorChar],
            output.Path, progress, cancellationToken, acceptPartialRepair: true).ConfigureAwait(false);
        if (!Directory.EnumerateFiles(output.Path, "*.rar").Any())
        {
            await new ArchiveService().TestAsync(source, password, progress, cancellationToken).ConfigureAwait(false);
            await CopyArchiveAsync(source, Path.Combine(output.Path, "verified." + Path.GetFileName(source)), cancellationToken)
                .ConfigureAwait(false);
        }
        return Publish(output.Path, destination, cancellationToken);
    }

    public Task AddRecoveryRecordAsync(
        string archivePath, int percent, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ValidateRecoveryPercent(percent);
        return ModifyAsync(archivePath, NumberSwitch("rr", percent), [PasswordSwitch(password)], progress, cancellationToken);
    }

    public async Task SetCommentAsync(
        string archivePath, string comment, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var work = new TemporaryDirectory();
        string[] switches = await WriteCommentAsync(work.Path, comment, cancellationToken).ConfigureAwait(false);
        await ModifyAsync(archivePath, "c", [PasswordSwitch(password), .. switches], progress, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task LockAsync(
        string archivePath, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ModifyAsync(archivePath, "k", [PasswordSwitch(password)], progress, cancellationToken);

    public Task AddAsync(string archivePath, IReadOnlyList<string> sources, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyEntriesAsync(archivePath, password, cancellationToken, async (staged, work, contents) =>
        {
            var inputs = await Task.Run(() => ArchiveService.PrepareSources(sources, Path.GetFullPath(archivePath), cancellationToken),
                cancellationToken).ConfigureAwait(false);
            var listPath = Path.Combine(work, "sources.txt");
            await File.WriteAllLinesAsync(listPath, inputs, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var switches = new[] { "-ep1", PasswordSwitch(password), contents.IsSolid ? "-s" : "-s-" };
            await RunAsync("a", switches, [staged, "@" + listPath], work, progress, cancellationToken).ConfigureAwait(false);
        });

    public Task DeleteAsync(string archivePath, IReadOnlyList<string> entries, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyEntriesAsync(archivePath, password, cancellationToken, async (staged, work, contents) =>
        {
            if (entries.Count == 0)
                throw new ArchiveException("Choose at least one archive entry to delete.");
            var matching = ArchiveService.MatchEntries(contents, entries);
            if (matching.Length == contents.Entries.Count)
                throw new ArchiveException("Leave at least one entry in the RAR archive.");
            var paths = matching.Select(entry => ArchiveService.NormalizeMember(entry.Path));
            var listPath = Path.Combine(work, "entries.txt");
            await File.WriteAllLinesAsync(listPath, paths, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            await RunAsync("d", [PasswordSwitch(password)], [staged, "@" + listPath], work, progress, cancellationToken)
                .ConfigureAwait(false);
        });

    public Task RenameAsync(string archivePath, string entry, string newName, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyEntriesAsync(archivePath, password, cancellationToken, async (staged, work, contents) =>
        {
            string current = ArchiveService.NormalizeMember(entry);
            string target = ArchiveService.NormalizeMember(newName);
            if (!target.Contains('\\') && current.Contains('\\'))
                target = current[..(current.LastIndexOf('\\') + 1)] + target;
            if (current.Equals(target, StringComparison.Ordinal))
                return;
            if (Below(target, current))
                throw new ArchiveException("Move the folder to a location outside itself.");
            var matching = ArchiveService.MatchEntries(contents, [entry]);
            var untouched = contents.Entries.Except(matching).ToDictionary(item => ArchiveService.NormalizeMember(item.Path),
                item => item.IsDirectory, StringComparer.OrdinalIgnoreCase);
            var renamed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in matching)
            {
                string path = ArchiveService.NormalizeMember(item.Path);
                string replacement = target + path[current.Length..];
                if (!renamed.Add(replacement) || untouched.ContainsKey(replacement)
                    || untouched.Any(other => !other.Value && Below(replacement, other.Key))
                    || (!item.IsDirectory && untouched.Keys.Any(other => Below(other, replacement))))
                    throw new ArchiveException($"The new name would conflict with an archive entry: {replacement}");
            }
            await RunAsync("rn", ["-@", PasswordSwitch(password)], [staged, current, target], work, progress, cancellationToken)
                .ConfigureAwait(false);
        });

    private static bool Below(string path, string directory) => path.StartsWith(directory + '\\', StringComparison.OrdinalIgnoreCase);

    private Task ModifyEntriesAsync(string archivePath, string? password, CancellationToken cancellationToken,
        Func<string, string, ArchiveContents, Task> modify) =>
        ModifyCopyAsync(archivePath, cancellationToken, async (staged, work) =>
        {
            var reader = new ArchiveService();
            var contents = await reader.ListAsync(staged, password, cancellationToken).ConfigureAwait(false);
            if (contents.VolumeCount > 1 || contents.Format.ToLowerInvariant() is not ("rar" or "rar5"))
                throw new ArchiveException("Editing requires a single-file RAR archive.");
            if (contents.Entries.Any(entry => entry.IsEncrypted))
                await reader.TestAsync(staged, password, cancellationToken: cancellationToken).ConfigureAwait(false);
            await modify(staged, work, contents).ConfigureAwait(false);
        });

    public async Task<IReadOnlyList<string>> CreateRecoveryVolumesAsync(
        string archivePath, string outputDirectory, int count,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        ValidateVolumeCount(count);
        string source = Path.GetFullPath(archivePath);
        string destination = Path.GetFullPath(outputDirectory);
        ArchiveService.EnsureSafeDirectory(destination);
        using var work = new TemporaryDirectory(destination);
        using var output = new TemporaryDirectory(destination);
        string[] volumes = GetVolumeSet(source, includeRecovery: false);
        if (volumes.Length < 2)
            throw new ArchiveException("Choose the first volume of a multipart RAR archive.");
        foreach (string volume in volumes)
            await CopyArchiveAsync(volume, Path.Combine(work.Path, Path.GetFileName(volume)), cancellationToken)
                .ConfigureAwait(false);

        string first = Path.Combine(work.Path, Path.GetFileName(volumes[0]));
        await RunAsync(NumberSwitch("rv", count), [], [first], work.Path,
            progress, cancellationToken).ConfigureAwait(false);
        foreach (string recoveryFile in Directory.EnumerateFiles(work.Path, "*.rev"))
            File.Move(recoveryFile, Path.Combine(output.Path, Path.GetFileName(recoveryFile)));
        return Publish(output.Path, destination, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ReconstructVolumesAsync(
        string archivePath, string outputDirectory, IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        string source = Path.GetFullPath(archivePath);
        string destination = Path.GetFullPath(outputDirectory);
        ArchiveService.EnsureSafeDirectory(destination);
        using var work = new TemporaryDirectory(destination);
        using var output = new TemporaryDirectory(destination);
        string[] volumes = GetVolumeSet(source, includeRecovery: true);
        if (!volumes.Any(file => HasExtension(file, ".rev")))
            throw new ArchiveException("Put the matching .rev recovery files beside the existing RAR volumes.");
        foreach (string volume in volumes)
            await CopyArchiveAsync(volume, Path.Combine(work.Path, Path.GetFileName(volume)), cancellationToken)
                .ConfigureAwait(false);

        await RunAsync("rc", [], [Path.Combine(work.Path, Path.GetFileName(source))], work.Path,
            progress, cancellationToken).ConfigureAwait(false);
        foreach (string file in Directory.EnumerateFiles(work.Path))
        {
            if (HasExtension(file, ".rar") || LegacyVolumeNumber().IsMatch(Path.GetExtension(file)))
                File.Move(file, Path.Combine(output.Path, Path.GetFileName(file)));
        }
        return Publish(output.Path, destination, cancellationToken);
    }

    private Task ModifyAsync(
        string archivePath, string command, string?[] switches, IProgress<ArchiveProgress>? progress,
        CancellationToken cancellationToken) =>
        ModifyCopyAsync(archivePath, cancellationToken, (staged, work) =>
            RunAsync(command, switches, [staged], work, progress, cancellationToken));

    private async Task ModifyCopyAsync(string archivePath, CancellationToken cancellationToken, Func<string, string, Task> modify)
    {
        EnsureAvailable();
        string source = GetSingleArchive(archivePath);
        using var work = new TemporaryDirectory(Path.GetDirectoryName(source));
        string staged = Path.Combine(work.Path, Path.GetFileName(source));
        var version = (new FileInfo(source).Length, File.GetLastWriteTimeUtc(source));
        await CopyArchiveAsync(source, staged, cancellationToken).ConfigureAwait(false);
        await modify(staged, work.Path).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (version != (new FileInfo(source).Length, File.GetLastWriteTimeUtc(source)))
            throw new ArchiveException("The archive changed while this operation was running. Reopen it and retry.");
        if (!File.Exists(staged))
            throw new ArchiveException("RAR did not produce an edited copy of the archive.");
        File.Move(staged, source, overwrite: true);
    }

    private async Task RunAsync(
        string command, IEnumerable<string?> switches, IEnumerable<string> operands, string workingDirectory,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellationToken, bool acceptPartialRepair = false)
    {
        EnsureAvailable();
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(executable!)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        string[] operationSwitches = switches.OfType<string>().ToArray();
        info.ArgumentList.Add(command);
        foreach (string argument in new[] { "-cfg-", "-idcn", "-scfrlc", "-y" }.Concat(operationSwitches).Append("--").Concat(operands))
            info.ArgumentList.Add(argument);

        using Process process = Process.Start(info) ?? throw new ArchiveException("Could not start the installed RAR engine.");
        process.StandardInput.Close();
        using var cancellation = cancellationToken.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });

        Task<string> output = ReadMessagesAsync(process.StandardOutput, progress);
        Task<string> errors = ReadMessagesAsync(process.StandardError, null);
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        int code = process.ExitCode;
        if (code == 0)
            return;
        if (acceptPartialRepair && code is 1 or 3 && Directory.EnumerateFiles(workingDirectory, "*.rar").Any())
        {
            progress?.Report(new ArchiveProgress(100, "RAR recovered part of the archive. Test the repaired copy before use."));
            return;
        }

        string detail = string.IsNullOrWhiteSpace(errors.Result) ? output.Result : errors.Result;
        foreach (string option in operationSwitches)
        {
            if (option.StartsWith("-p", StringComparison.Ordinal) || option.StartsWith("-hp", StringComparison.Ordinal))
                detail = detail.Replace(option, "[password redacted]", StringComparison.Ordinal);
        }
        if (code == 11 || detail.Contains("wrong password", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("incorrect password", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("specify password", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("enter password", StringComparison.OrdinalIgnoreCase))
            throw new ArchiveException("RAR requires the correct password for this archive.", true, code);
        if (code == 4)
            throw new ArchiveException("RAR cannot modify this locked archive.", exitCode: code);
        throw new ArchiveException(string.IsNullOrWhiteSpace(detail)
            ? $"RAR could not complete the operation (exit code {code})."
            : $"RAR could not complete the operation (exit code {code}). {detail}", exitCode: code);
    }

    private static async Task<string> ReadMessagesAsync(StreamReader reader, IProgress<ArchiveProgress>? progress)
    {
        var recent = new Queue<string>();
        char[] buffer = new char[1024];
        var line = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            for (int i = 0; i < count; i++)
            {
                char character = buffer[i];
                if (character is '\b' or '\r' or '\n')
                {
                    string message = line.ToString().Trim();
                    line.Clear();
                    if (message.Length == 0)
                        continue;
                    if (Percentage().Match(message) is { Success: true } match
                        && int.TryParse(match.Groups[1].Value, out int percent))
                        progress?.Report(new ArchiveProgress(Math.Clamp(percent, 0, 100), "Processing RAR archive…"));
                    else
                    {
                        if (recent.Count == 6)
                            recent.Dequeue();
                        recent.Enqueue(message);
                    }
                }
                else if (!char.IsControl(character) && line.Length < 240)
                    line.Append(character);
            }
        }
        if (line.Length > 0)
            recent.Enqueue(line.ToString());
        return string.Join(" ", recent);
    }

    private static string[] GetVolumeSet(string source, bool includeRecovery)
    {
        if (!File.Exists(source))
            throw new FileNotFoundException("Cannot find the selected RAR volume.", source);
        string directory = Path.GetDirectoryName(source)!;
        ArchiveService.EnsureSafeDirectory(directory);
        string name = Path.GetFileName(source);
        Match match = NumberedVolume().Match(name);
        Match legacyRecovery = LegacyRecoveryName().Match(name);
        string extension = Path.GetExtension(name);
        if (!match.Success && !HasExtension(name, ".rar") && !HasExtension(name, ".rev") && !LegacyVolumeNumber().IsMatch(extension))
            throw new ArchiveException("Select a RAR archive volume or a .rev recovery file.");
        string prefix = match.Success ? match.Groups[1].Value
            : legacyRecovery.Success ? legacyRecovery.Groups[1].Value : Path.GetFileNameWithoutExtension(name);
        var numbered = new Regex("^" + Regex.Escape(prefix) + @"\.part(\d+)\.(rar|rev)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var legacyRecoverySet = new Regex("^" + Regex.Escape(prefix) + @"_\d+_\d+_\d+\.rev$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Directory.EnumerateFiles(directory)
            .Where(file =>
            {
                string candidate = Path.GetFileName(file);
                if (!includeRecovery && HasExtension(candidate, ".rev"))
                    return false;
                if (match.Success)
                    return numbered.IsMatch(candidate);
                return candidate.Equals(prefix + ".rar", StringComparison.OrdinalIgnoreCase)
                    || candidate.Equals(prefix + ".rev", StringComparison.OrdinalIgnoreCase)
                    || legacyRecoverySet.IsMatch(candidate)
                    || (Path.GetFileNameWithoutExtension(candidate).Equals(prefix, StringComparison.OrdinalIgnoreCase)
                        && LegacyVolumeNumber().IsMatch(Path.GetExtension(candidate)));
            })
            .OrderBy(file => VolumeOrder(Path.GetFileName(file), numbered))
            .ThenBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int VolumeOrder(string name, Regex numbered)
    {
        if (HasExtension(name, ".rev"))
            return int.MaxValue;
        Match match = numbered.Match(name);
        if (match.Success && int.TryParse(match.Groups[1].Value, out int number))
            return number;
        string extension = Path.GetExtension(name);
        if (LegacyVolumeNumber().IsMatch(extension))
            return 1 + (char.ToLowerInvariant(extension[1]) - 'r') * 100
                + int.Parse(extension.AsSpan(2), CultureInfo.InvariantCulture);
        return 0;
    }

    private static async Task CopyArchiveAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new ArchiveException("RAR recovery and editing require ordinary archive files.");
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string[]> WriteCommentAsync(string workDirectory, string comment, CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(comment) > 256 * 1024 || comment.Contains('\0'))
            throw new ArchiveException("Use a RAR comment smaller than 256 KB with ordinary text characters.");
        string file = Path.Combine(workDirectory, "comment.txt");
        await File.WriteAllTextAsync(file, comment, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        return ["-z" + file];
    }

    private static IReadOnlyList<string> Publish(string stage, string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string[] paths = Directory.EnumerateFiles(stage)
            .Select(file => Path.Combine(destination, Path.GetFileName(file)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
            throw new ArchiveException("RAR did not produce any output files.");
        ArchiveService.PublishArchiveFiles(stage, destination);
        return paths;
    }

    private static string GetSingleArchive(string path)
    {
        string fullPath = Path.GetFullPath(path);
        RequireExtension(fullPath, ".rar");
        if (NumberedVolume().IsMatch(Path.GetFileName(fullPath)) || File.Exists(Path.ChangeExtension(fullPath, ".r00")))
            throw new ArchiveException("This operation requires a single-file RAR archive. Use volume recovery for split sets.");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Cannot find the selected RAR archive.", fullPath);
        ArchiveService.EnsureSafeDirectory(Path.GetDirectoryName(fullPath)!);
        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            throw new ArchiveException("Select an ordinary RAR archive file to use this command.");
        return fullPath;
    }

    private static bool HasExtension(string path, string extension) =>
        Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static void RequireExtension(string path, string extension)
    {
        if (!HasExtension(path, extension))
            throw new ArchiveException($"Use the {extension} file extension for this operation.");
    }

    private static string? PasswordSwitch(string? password, bool encryptFileNames = false)
    {
        if (string.IsNullOrEmpty(password))
            return null;
        if (password.Length > 127 || password.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArchiveException("RAR passwords must fit in 127 characters and cannot contain line breaks.");
        return (encryptFileNames ? "-hp" : "-p") + password;
    }

    private static string NumberSwitch(string name, long value) => name + value.ToString(CultureInfo.InvariantCulture);

    private static void ValidateRecoveryPercent(int? percent)
    {
        if (percent is < 1 or > 1000)
            throw new ArchiveException("Choose a recovery record from 1% to 1000%.");
    }

    private static void ValidateVolumeCount(int? count)
    {
        if (count is < 1 or > 65534)
            throw new ArchiveException("Choose between 1 and 65,534 recovery volumes.");
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable)
            throw new ArchiveException(MissingRar);
    }

    private static string? FindExecutable()
    {
        const string appPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\WinRAR.exe";
        var candidates = new List<string>();
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hive.OpenSubKey(appPath);
                if (key?.GetValue(null) is string value && Path.IsPathFullyQualified(value.Trim('"')))
                    candidates.Add(Path.Combine(Path.GetDirectoryName(value.Trim('"'))!, "rar.exe"));
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or ArgumentException)
            {
                // Standard install directories cover hosts where the optional registry key is unavailable.
            }
        }
        foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string baseDirectory = Environment.GetFolderPath(folder);
            if (baseDirectory.Length > 0)
                candidates.Add(Path.Combine(baseDirectory, "WinRAR", "rar.exe"));
        }
        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                FileVersionInfo version = FileVersionInfo.GetVersionInfo(candidate);
                if (version.FileMajorPart > 7 || (version.FileMajorPart == 7 && version.FileMinorPart >= 23))
                    return candidate;
            }
            catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
            {
                // An installation may be replaced while the app is starting.
            }
        }
        return null;
    }

    [GeneratedRegex(@"^(.*)\.part(\d+)\.(rar|rev)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedVolume();

    [GeneratedRegex(@"^\.[r-z][0-9]{2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyVolumeNumber();

    [GeneratedRegex(@"^(.*)_\d+_\d+_\d+\.rev$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyRecoveryName();

    [GeneratedRegex(@"(?<!\d)(\d{1,3})%\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Percentage();
}
