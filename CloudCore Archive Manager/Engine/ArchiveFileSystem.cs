using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CloudCoreArchiveManager.Engine;

public sealed partial class ArchiveService
{
    private static readonly StringComparer FileNameComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();

    internal static string[] PrepareSources(IReadOnlyList<string> sources, string archivePath, CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
            throw new ArchiveException("Choose at least one file or folder.");

        var paths = sources.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))).Distinct(FileNameComparer).ToArray();
        var rootNames = new HashSet<string>(FileNameComparer);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (name.Length == 0)
                throw new ArchiveException("Choose files or folders within a drive.");
            if (!rootNames.Add(name))
                throw new ArchiveException($"More than one selected item is named '{name}'. Archive those items in separate folders.");
            if (!File.Exists(path) && !Directory.Exists(path))
                throw new ArchiveException($"The selected path could not be found: {path}");
            if (IsInside(archivePath, path) || FileNameComparer.Equals(path, archivePath))
                throw new ArchiveException("Save the archive outside the files and folders you are compressing.");

            RejectReparsePoint(path);
            foreach (var entry in EnumerateTree(path, cancellationToken))
                NormalizeMember(Path.GetFileName(entry.Path));
        }
        return paths;
    }

    internal static void PublishArchiveFiles(string stagedDirectory, string outputDirectory)
    {
        var files = Directory.GetFiles(stagedDirectory).OrderBy(Path.GetFileName, FileNameComparer).ToArray();
        if (files.Length == 0)
            throw new ArchiveException("The engine finished without creating an archive.");

        EnsureSafeDirectory(outputDirectory);
        var destinations = files.Select(path => Path.Combine(outputDirectory, Path.GetFileName(path))).ToArray();
        foreach (var path in destinations)
        {
            if (GetAttributesIfPresent(path) is not null)
                throw new ArchiveException($"A file or folder already exists at {path}.");
        }

        var moved = new List<string>();
        try
        {
            for (var index = 0; index < files.Length; index++)
            {
                File.Move(files[index], destinations[index]);
                moved.Add(destinations[index]);
            }
        }
        catch
        {
            foreach (var path in moved)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static async Task<string> WriteListAsync(TemporaryDirectory workspace, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var path = Path.Combine(workspace.Path, "selection.txt");
        await File.WriteAllLinesAsync(path, paths.Select(value => $"\"{value}\""), new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
        return $"-i@{path}";
    }

    internal static string NormalizeMember(string path)
    {
        var windowsPath = path.Replace('/', '\\').TrimEnd('\\');
        while (windowsPath.StartsWith(".\\", StringComparison.Ordinal))
            windowsPath = windowsPath[2..];
        var components = windowsPath.Split('\\');
        foreach (var component in components)
        {
            if (component.Length == 0 || component.EndsWith('.') || component.EndsWith(' ') ||
                component.IndexOfAny(InvalidNameCharacters) >= 0 || DeviceName().IsMatch(component))
                throw new ArchiveException($"This archive contains a path Windows cannot safely use: {path}");
        }
        return windowsPath;
    }

    private static bool IsInside(string filePath, string directory) =>
        filePath.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static FileAttributes? GetAttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static void RejectReparsePoint(string path)
    {
        if (GetAttributesIfPresent(path) is { } attributes && attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArchiveException($"Symbolic links and junctions are not supported for this operation: {path}");
    }

    internal static void EnsureSafeDirectory(string path)
    {
        var directories = new Stack<string>();
        for (string? current = Path.TrimEndingDirectorySeparator(path); current is not null; current = Path.GetDirectoryName(current))
            directories.Push(current);

        while (directories.TryPop(out var directory))
        {
            RejectReparsePoint(directory);
            Directory.CreateDirectory(directory);
        }
    }

    private static IEnumerable<(string Path, bool IsDirectory)> EnumerateTree(string root, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArchiveException($"Symbolic links and junctions are not supported for this operation: {path}");

            var directory = attributes.HasFlag(FileAttributes.Directory);
            yield return (path, directory);
            if (directory)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                    pending.Push(child);
            }
        }
    }

    private static void MoveExtractedFiles(string stagedDirectory, string destination, string sourceArchive,
        ArchiveOverwrite overwrite, CancellationToken cancellationToken)
    {
        var entries = EnumerateTree(stagedDirectory, cancellationToken).Skip(1).Select(item =>
        {
            var fullPath = Path.Combine(destination, NormalizeMember(Path.GetRelativePath(stagedDirectory, item.Path)));
            if (!IsInside(fullPath, destination) || FileNameComparer.Equals(fullPath, sourceArchive))
                throw new ArchiveException($"The archive cannot extract over this path: {fullPath}");
            return (Source: item.Path, Destination: fullPath, item.IsDirectory);
        }).ToArray();

        EnsureSafeDirectory(destination);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
                EnsureSafeDirectory(entry.Destination);
            else
                RejectReparsePoint(entry.Destination);
        }

        foreach (var entry in entries.Where(item => !item.IsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureSafeDirectory(Path.GetDirectoryName(entry.Destination)!);
            RejectReparsePoint(entry.Destination);
            var exists = GetAttributesIfPresent(entry.Destination) is not null;
            if (exists && overwrite == ArchiveOverwrite.Skip)
                continue;
            var target = exists && overwrite == ArchiveOverwrite.Rename
                ? AvailableFileName(entry.Destination)
                : entry.Destination;
            File.Move(entry.Source, target, overwrite == ArchiveOverwrite.Replace);
        }
    }

    private static string AvailableFileName(string original)
    {
        var parent = Path.GetDirectoryName(original)!;
        var name = Path.GetFileNameWithoutExtension(original);
        var extension = Path.GetExtension(original);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(parent, $"{name} ({index}){extension}");
            if (GetAttributesIfPresent(candidate) is null)
                return candidate;
        }
    }

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)\s*(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    internal sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory(string? parent = null)
        {
            Path = parent is null
                ? Directory.CreateTempSubdirectory("cloudcore-archive-").FullName
                : Directory.CreateDirectory(System.IO.Path.Combine(parent, $".cloudcore-archive-{Guid.NewGuid():N}")).FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                ClearReadOnlyFiles(Path);
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void ClearReadOnlyFiles(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;
                if (attributes.HasFlag(FileAttributes.Directory))
                    ClearReadOnlyFiles(path);
                else if (attributes.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
    }
}
