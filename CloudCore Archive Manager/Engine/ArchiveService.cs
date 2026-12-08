using System.Globalization;
using System.IO;

namespace CloudCoreArchiveManager.Engine;

public sealed partial class ArchiveService
{
    public async Task<ArchiveContents> ListAsync(string archivePath, string? password = null, CancellationToken cancellationToken = default)
    {
        using var layer = await OpenLayerAsync(ExistingArchive(archivePath), password, cancellationToken).ConfigureAwait(false);
        return layer.Contents;
    }

    public async Task TestAsync(string archivePath, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var layer = await OpenLayerAsync(ExistingArchive(archivePath), password, cancellationToken).ConfigureAwait(false);
        RequirePassword(layer.Contents, password);
        await ArchiveProcess.RunAsync("t", layer.Path, [], password, progress, "Checking archive", cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateAsync(string archivePath, IReadOnlyList<string> sources, ArchiveCreationOptions options,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var output = Path.GetFullPath(archivePath);
        var parent = Path.GetDirectoryName(output) ?? throw new ArchiveException("Choose a file name for the archive.");
        NormalizeMember(Path.GetFileName(output));
        var format = options.Format.ToLowerInvariant();
        var effectiveFormat = format switch
        {
            "tar.gz" => "gzip",
            "tar.bz2" => "bzip2",
            "tar.xz" => "xz",
            _ => format
        };
        var compressedTar = format != effectiveFormat;
        if (effectiveFormat is not ("7z" or "zip" or "tar" or "gzip" or "bzip2" or "xz"))
            throw new ArchiveException("Choose a supported archive format.");
        if (options.CompressionLevel is < 0 or > 9)
            throw new ArchiveException("Choose a compression level between 0 and 9.");
        if (options.VolumeSizeBytes is <= 0)
            throw new ArchiveException("The volume size must be greater than zero.");
        if (options.EncryptHeaders && (format != "7z" || string.IsNullOrEmpty(options.Password)))
            throw new ArchiveException("File-name encryption requires a 7z archive and a password.");
        if (!string.IsNullOrEmpty(options.Password) && format is not ("7z" or "zip"))
            throw new ArchiveException("Passwords are available for 7z and ZIP archives.");
        if (options.SelfExtracting && (format != "7z" || options.VolumeSizeBytes is not null ||
            !Path.GetExtension(output).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new ArchiveException("A self-extracting archive must use the 7z format, an .exe extension, and a single volume.");
        if (GetAttributesIfPresent(output) is not null)
            throw new ArchiveException($"A file or folder already exists at {output}.");

        var sourceFiles = await Task.Run(() => PrepareSources(sources, output, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (!compressedTar && effectiveFormat is ("gzip" or "bzip2" or "xz") &&
            (sourceFiles.Length != 1 || !File.Exists(sourceFiles[0])))
            throw new ArchiveException("Choose a single input file for this compression format, or use a compressed TAR archive.");

        EnsureSafeDirectory(parent);
        using var stage = new TemporaryDirectory(parent);
        using var workspace = new TemporaryDirectory();
        var stagedArchive = Path.Combine(stage.Path, Path.GetFileName(output));
        var switches = new List<string> { "-sae", $"-t{effectiveFormat}", "-sse" };
        if (effectiveFormat != "tar")
            switches.Add($"-mx={options.CompressionLevel.ToString(CultureInfo.InvariantCulture)}");
        if (format == "7z")
            switches.Add(options.Solid ? "-ms=on" : "-ms=off");
        if (options.EncryptHeaders)
            switches.Add("-mhe=on");
        if (format == "zip" && !string.IsNullOrEmpty(options.Password))
            switches.Add("-mem=AES256");
        if (options.VolumeSizeBytes is long volumeSize)
            switches.Add($"-v{volumeSize.ToString(CultureInfo.InvariantCulture)}b");
        if (options.SelfExtracting)
        {
            var module = Path.Combine(ArchiveProcess.EngineDirectory, "7z.sfx");
            if (!File.Exists(module))
                throw new ArchiveException("The self-extracting module is missing. Reinstall CloudCore Archive Manager using Setup.exe.");
            switches.Add($"-sfx{module}");
        }

        var sourceSwitch = await WriteListAsync(workspace, sourceFiles, cancellationToken).ConfigureAwait(false);
        if (compressedTar)
        {
            var intermediateName = Path.GetFileNameWithoutExtension(output);
            if (!intermediateName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                intermediateName += ".tar";
            var intermediate = Path.Combine(workspace.Path, intermediateName);
            await ArchiveProcess.RunAsync("a", intermediate, ["-sae", "-ttar", "-sse", sourceSwitch], null,
                ScaleProgress(progress, 0, 50), "Building TAR archive", cancellationToken).ConfigureAwait(false);
            sourceSwitch = await WriteListAsync(workspace, [intermediate], cancellationToken).ConfigureAwait(false);
        }

        switches.Add(sourceSwitch);
        await ArchiveProcess.RunAsync("a", stagedArchive, switches, options.Password,
            ScaleProgress(progress, compressedTar ? 50 : 0, 95), "Compressing files", cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        PublishArchiveFiles(stage.Path, parent);
        progress?.Report(new ArchiveProgress(100, "Archive created"));
    }

    public async Task ExtractAsync(string archivePath, string destination, ArchiveExtractOptions options,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var fullPath = ExistingArchive(archivePath);
        var output = Path.GetFullPath(destination);
        using var layer = await OpenLayerAsync(fullPath, options.Password, cancellationToken).ConfigureAwait(false);
        var contents = layer.Contents;
        var stageOverwrite = options.Overwrite switch
        {
            ArchiveOverwrite.Replace => "-aoa",
            ArchiveOverwrite.Rename => "-aou",
            _ => "-aos"
        };
        var switches = new List<string> { "-y", stageOverwrite, "-snz" };
        using var staging = new TemporaryDirectory();
        using var workspace = new TemporaryDirectory();
        if (options.Entries is { } entries)
        {
            if (entries.Count == 0)
                throw new ArchiveException("Choose at least one archive entry to extract.");
            var selected = MatchEntries(contents, entries);
            RequirePassword(contents with { Entries = selected }, options.Password);
            ValidateExtractableEntries(selected);
            switches.Add(await WriteListAsync(workspace, selected.Select(entry => entry.Path), cancellationToken).ConfigureAwait(false));
        }
        else
        {
            RequirePassword(contents, options.Password);
            ValidateExtractableEntries(contents.Entries);
        }

        switches.Add($"-o{staging.Path}");
        await ArchiveProcess.RunAsync(options.PreservePaths ? "x" : "e", layer.Path, switches, options.Password,
            ScaleProgress(progress, 0, 94), "Extracting files", cancellationToken).ConfigureAwait(false);
        MoveExtractedFiles(staging.Path, output, fullPath, options.Overwrite, cancellationToken);
        progress?.Report(new ArchiveProgress(100, "Extraction finished"));
    }

    public async Task ConvertAsync(string archivePath, string outputPath, string? sourcePassword, ArchiveCreationOptions options,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var workspace = new TemporaryDirectory();
        await ExtractAsync(archivePath, workspace.Path, new ArchiveExtractOptions { Password = sourcePassword },
            ScaleProgress(progress, 0, 50), cancellationToken).ConfigureAwait(false);
        await CreateAsync(outputPath, Directory.GetFileSystemEntries(workspace.Path), options,
            ScaleProgress(progress, 50, 100), cancellationToken).ConfigureAwait(false);
    }

    public Task AddAsync(string archivePath, IReadOnlyList<string> sources, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyAsync(archivePath, password, progress, "Adding files", cancellationToken, async (staged, workspace, contents) =>
        {
            var input = await Task.Run(() => PrepareSources(sources, Path.GetFullPath(archivePath), cancellationToken), cancellationToken).ConfigureAwait(false);
            var sourceList = await WriteListAsync(workspace, input, cancellationToken).ConfigureAwait(false);
            var switches = new List<string> { "-sae", "-sse", sourceList };
            if (contents.Format.Equals("zip", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(password))
                switches.Add("-mem=AES256");
            await ArchiveProcess.RunAsync("a", staged, switches, password, ScaleProgress(progress, 0, 95),
                "Adding files", cancellationToken).ConfigureAwait(false);
        });

    public Task DeleteAsync(string archivePath, IReadOnlyList<string> entries, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyAsync(archivePath, password, progress, "Deleting entries", cancellationToken, async (staged, workspace, contents) =>
        {
            if (entries.Count == 0)
                throw new ArchiveException("Choose at least one archive entry to delete.");
            var selected = MatchEntries(contents, entries);
            var filter = await WriteListAsync(workspace, selected.Select(entry => entry.Path), cancellationToken).ConfigureAwait(false);
            await ArchiveProcess.RunAsync("d", staged, ["-sae", filter], password, ScaleProgress(progress, 0, 95),
                "Deleting entries", cancellationToken).ConfigureAwait(false);
        });

    public Task RenameAsync(string archivePath, string entry, string newName, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ModifyAsync(archivePath, password, progress, "Renaming entry", cancellationToken, async (staged, _, contents) =>
        {
            var current = NormalizeMember(entry);
            var target = NormalizeMember(newName);
            if (!target.Contains('\\') && current.Contains('\\'))
                target = current[..(current.LastIndexOf('\\') + 1)] + target;
            if (current.Equals(target, StringComparison.Ordinal))
                return;
            if (IsInside(target, current))
                throw new ArchiveException("Move the folder to a location outside itself.");
            var matching = MatchEntries(contents, [entry]).ToHashSet();
            var projected = contents.Entries.Select(item => matching.Contains(item)
                ? item with { Path = target + NormalizeMember(item.Path)[current.Length..] }
                : item);
            ValidateExtractableEntries(projected);
            await ArchiveProcess.RunAsync("rn", staged, ["-sae"], password, ScaleProgress(progress, 0, 95),
                "Renaming entry", cancellationToken, current, target).ConfigureAwait(false);
        });

    private async Task ModifyAsync(string archivePath, string? password, IProgress<ArchiveProgress>? progress,
        string status, CancellationToken cancellationToken, Func<string, TemporaryDirectory, ArchiveContents, Task> modify)
    {
        var fullPath = ExistingArchive(archivePath);
        var initial = new FileInfo(fullPath);
        var initialLength = initial.Length;
        var initialWriteTime = initial.LastWriteTimeUtc;
        var contents = await ListAsync(fullPath, password, cancellationToken).ConfigureAwait(false);
        if (contents.VolumeCount > 1 || Path.GetExtension(fullPath).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
            contents.Format.ToLowerInvariant() is not ("7z" or "zip" or "tar"))
            throw new ArchiveException("Edits are available for single-volume 7z, ZIP, and TAR archives.");
        RequirePassword(contents, password);

        var parent = Path.GetDirectoryName(fullPath)!;
        EnsureSafeDirectory(parent);
        RejectReparsePoint(fullPath);
        using var stage = new TemporaryDirectory(parent);
        using var workspace = new TemporaryDirectory();
        var temporary = Path.Combine(stage.Path, Path.GetFileName(fullPath));
        progress?.Report(new ArchiveProgress(0, status));
        await using (var input = File.OpenRead(fullPath))
        await using (var copy = File.Create(temporary))
        {
            await input.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        }

        await modify(temporary, workspace, contents).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var current = new FileInfo(fullPath);
        if (!current.Exists || current.Length != initialLength || current.LastWriteTimeUtc != initialWriteTime)
            throw new ArchiveException("The original archive changed during the operation. Open it again before retrying.");
        RejectReparsePoint(fullPath);
        if (!File.Exists(temporary))
            throw new ArchiveException("The archive engine did not leave an editable output.");
        File.Move(temporary, fullPath, overwrite: true);
        progress?.Report(new ArchiveProgress(100, "Archive updated"));
    }

    internal static ArchiveEntry[] MatchEntries(ArchiveContents archive, IReadOnlyList<string> paths)
    {
        var requested = paths.Select(NormalizeMember).ToHashSet(FileNameComparer);
        var found = new HashSet<string>(FileNameComparer);
        var included = new List<ArchiveEntry>();
        foreach (var item in archive.Entries)
        {
            var candidate = item.Path.Replace('/', '\\').TrimEnd('\\');
            while (candidate.StartsWith(".\\", StringComparison.Ordinal))
                candidate = candidate[2..];
            var matched = false;
            for (var end = candidate.Length; end >= 0; end = candidate.LastIndexOf('\\', end - 1))
            {
                var prefix = candidate[..end];
                if (requested.Contains(prefix))
                {
                    found.Add(prefix);
                    matched = true;
                }
                if (end == 0)
                    break;
            }
            if (matched)
                included.Add(item);
        }
        if (found.Count != requested.Count)
            throw new ArchiveException("One or more selected entries are no longer in the archive.");
        return included.ToArray();
    }

    private static void RequirePassword(ArchiveContents contents, string? password)
    {
        if (string.IsNullOrEmpty(password) && contents.Entries.Any(entry => entry.IsEncrypted))
            throw new ArchiveException("This archive requires a password.", passwordRequired: true);
    }

    private static void ValidateExtractableEntries(IEnumerable<ArchiveEntry> entries)
    {
        var paths = new Dictionary<string, bool>(FileNameComparer);
        foreach (var entry in entries)
        {
            var path = NormalizeMember(entry.Path);
            if (entry.IsLink)
                throw new ArchiveException($"This archive contains a symbolic or hard link: {entry.Path}");
            if (!paths.TryAdd(path, entry.IsDirectory))
                throw new ArchiveException($"Multiple archive entries use the same Windows path: {entry.Path}");
        }

        foreach (var path in paths.Keys)
        {
            for (var index = path.IndexOf('\\'); index >= 0; index = path.IndexOf('\\', index + 1))
            {
                if (paths.TryGetValue(path[..index], out var isDirectory) && !isDirectory)
                    throw new ArchiveException($"An archive file has the same path as a folder: {path[..index]}");
            }
        }
    }

    private static string ExistingArchive(string archivePath)
    {
        var fullPath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullPath))
            throw new ArchiveException($"The archive could not be found: {fullPath}");
        return fullPath;
    }

    private static IProgress<ArchiveProgress>? ScaleProgress(IProgress<ArchiveProgress>? progress, int start, int end) =>
        progress is null ? null : new ScaledProgress(progress, start, end);

    private sealed class ScaledProgress(IProgress<ArchiveProgress> progress, int start, int end) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) =>
            progress.Report(value with { Percent = start + value.Percent * (end - start) / 100 });
    }
}
