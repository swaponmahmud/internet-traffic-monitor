using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CloudCorePcCare;

internal enum CleanupCategory { TemporaryFiles, ChromeCache, EdgeCache, RecentItems, InvalidShortcuts }

internal sealed record CleanupGroup(CleanupCategory Category, int FileCount, long Bytes, bool BrowserRunning,
    int SkippedCount = 0, bool LimitReached = false);

internal sealed record CleanupFile(CleanupCategory Category, string Path, FileSnapshot Snapshot, string? MissingTarget = null)
{
    public long Bytes => Snapshot.Bytes;
    public DateTime LastWriteUtc => DateTime.FromFileTimeUtc(Snapshot.LastWriteTime);
}

internal readonly record struct FileSnapshot(long Bytes, long LastWriteTime, long CreationTime, long ChangeTime,
    uint VolumeSerial, long FileIndex);

internal sealed class CleanupScan(CleanupService owner, IReadOnlyList<CleanupGroup> categories,
    IReadOnlyList<CleanupFile> files, int skippedCount, bool limitReached)
{
    internal CleanupService Owner { get; } = owner;
    public IReadOnlyList<CleanupGroup> Categories { get; } = categories;
    public IReadOnlyList<CleanupFile> Files { get; } = files;
    public int SkippedCount { get; } = skippedCount;
    public bool LimitReached { get; } = limitReached;
}

internal sealed record CleanupResult(int DeletedCount, long DeletedBytes, int SkippedCount, bool WasCanceled = false);

internal sealed class CleanupService
{
    private const int MaxEntriesPerCategory = 50_000;
    private const int MaxFilesPerCategory = 10_000;
    private const string ExtendedPathPrefix = @"\\?\";
    private const FileAttributes UnsafeFiles = FileAttributes.ReparsePoint | FileAttributes.Directory |
        FileAttributes.Device | FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Offline;

    private static readonly EnumerationOptions Enumeration = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false
    };
    private static readonly uint FileBasicInfoSize = (uint)Marshal.SizeOf<FileBasicInfo>();

    private readonly string localAppData;
    private readonly string recentItems;
    private readonly Func<CleanupCategory, bool> isBrowserRunning;
    private readonly TimeProvider clock;

    public CleanupService() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        IsBrowserRunning, TimeProvider.System, GetRecentItemsPath()) { }

    internal CleanupService(string localAppData, Func<CleanupCategory, bool> isBrowserRunning, TimeProvider clock,
        string? recentItems = null)
    {
        // Restrict work to fully qualified local drive paths. An unavailable profile has no cleanup roots.
        this.localAppData = LocalDrivePath(localAppData);
        this.recentItems = LocalDrivePath(recentItems ?? string.Empty);
        this.isBrowserRunning = isBrowserRunning;
        this.clock = clock;
    }

    private static string GetRecentItemsPath()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return roaming.Length == 0 ? string.Empty : Path.Combine(roaming, "Microsoft", "Windows", "Recent");
    }

    private static string LocalDrivePath(string path) =>
        Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)?.Length == 3
            ? Path.GetFullPath(path)
            : string.Empty;

    public CleanupScan Scan(CancellationToken cancellationToken = default)
    {
        var groups = new List<CleanupGroup>();
        var files = new List<CleanupFile>();
        int skipped = 0;
        bool limitReached = false;
        DateTime now = clock.GetUtcNow().UtcDateTime;

        CleanupCategory[] fileCategories =
            [CleanupCategory.TemporaryFiles, CleanupCategory.ChromeCache, CleanupCategory.EdgeCache, CleanupCategory.RecentItems];
        foreach (var category in fileCategories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool browserRunning = IsBrowserCache(category) && isBrowserRunning(category);
            var progress = new ScanProgress(cancellationToken);
            if (category == CleanupCategory.RecentItems)
            {
                ScanRecentItems(progress);
            }
            else if (!browserRunning && localAppData.Length > 0)
            {
                DateTime cutoff = now - TimeSpan.FromHours(category == CleanupCategory.TemporaryFiles ? 48 : 24);
                ScanCategory(category, cutoff, progress);
            }

            groups.Add(new CleanupGroup(category, progress.Files.Count, progress.Files.Sum(file => file.Bytes), browserRunning,
                progress.Skipped, progress.LimitReached));
            files.AddRange(progress.Files);
            skipped += progress.Skipped;
            limitReached |= progress.LimitReached;
        }

        return new CleanupScan(this, groups.AsReadOnly(), files.AsReadOnly(), skipped, limitReached);
    }

    public CleanupScan IncludeInvalidShortcuts(CleanupScan scan, IReadOnlyList<CleanupFile> shortcuts)
    {
        if (!ReferenceEquals(scan.Owner, this))
            throw new ArgumentException("Scan these files with this cleanup service first.", nameof(scan));
        if (shortcuts.Count == 0)
            return scan;

        var group = new CleanupGroup(CleanupCategory.InvalidShortcuts, shortcuts.Count, shortcuts.Sum(file => file.Bytes), false);
        return new CleanupScan(this, scan.Categories.Append(group).ToArray(), scan.Files.Concat(shortcuts).ToArray(),
            scan.SkippedCount, scan.LimitReached);
    }

    public CleanupFile? SnapshotShortcut(BrokenShortcut shortcut)
    {
        if (!IsRegularDirectoryPath(Path.GetDirectoryName(shortcut.Path)!, out _))
            return null;

        // Share reads only while parsing the link again against the identity stored in the preview.
        using var handle = OpenFile(shortcut.Path, forDelete: false, stableRead: true);
        return TryReadSnapshot(handle, shortcut.Path, out var snapshot) &&
            string.Equals(ReferenceAudit.ReadShortcutTarget(shortcut.Path), shortcut.Target, StringComparison.OrdinalIgnoreCase)
            ? new CleanupFile(CleanupCategory.InvalidShortcuts, shortcut.Path, snapshot, shortcut.Target)
            : null;
    }

    public CleanupResult Clean(CleanupScan scan, IEnumerable<CleanupCategory> categories,
        CancellationToken cancellationToken = default)
    {
        if (!ReferenceEquals(scan.Owner, this))
            throw new ArgumentException("Scan these files with this cleanup service before cleaning them.", nameof(scan));

        var selected = categories.ToHashSet();
        int deleted = 0;
        long bytes = 0;
        int skipped = 0;
        foreach (var group in scan.Files.Where(file => selected.Contains(file.Category)).GroupBy(file => file.Category))
        {
            bool browserGroup = IsBrowserCache(group.Key);
            long lastBrowserCheck = Stopwatch.GetTimestamp();
            bool browserRunning = browserGroup && isBrowserRunning(group.Key);

            foreach (var file in group)
            {
                if (cancellationToken.IsCancellationRequested)
                    return new CleanupResult(deleted, bytes, skipped, WasCanceled: true);

                if (browserGroup && !browserRunning && Stopwatch.GetElapsedTime(lastBrowserCheck) >= TimeSpan.FromMilliseconds(250))
                {
                    browserRunning = isBrowserRunning(group.Key);
                    lastBrowserCheck = Stopwatch.GetTimestamp();
                }

                if (browserRunning || !TryDelete(file))
                {
                    skipped++;
                    continue;
                }

                deleted++;
                bytes += file.Bytes;
            }
        }

        return new CleanupResult(deleted, bytes, skipped, cancellationToken.IsCancellationRequested);
    }

    private static bool IsBrowserCache(CleanupCategory category) =>
        category is CleanupCategory.ChromeCache or CleanupCategory.EdgeCache;

    private void ScanRecentItems(ScanProgress progress)
    {
        if (recentItems.Length == 0)
        {
            progress.Skipped++;
            return;
        }

        foreach (var entry in EnumerateDirectory(new DirectoryInfo(recentItems), progress))
        {
            if (!progress.Visit())
                break;
            if (entry is not FileInfo || !entry.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                continue;
            using var handle = OpenFile(entry.FullName, forDelete: false);
            if (TryReadSnapshot(handle, entry.FullName, out var snapshot))
                progress.Files.Add(new CleanupFile(CleanupCategory.RecentItems, entry.FullName, snapshot));
            else
                progress.Skipped++;
        }
    }

    private void ScanCategory(CleanupCategory category, DateTime cutoff, ScanProgress progress)
    {
        var directories = new Stack<DirectoryInfo>();
        if (category == CleanupCategory.TemporaryFiles)
        {
            directories.Push(new DirectoryInfo(Path.Combine(localAppData, "Temp")));
        }
        else
        {
            string profiles = category == CleanupCategory.ChromeCache
                ? Path.Combine(localAppData, "Google", "Chrome", "User Data")
                : Path.Combine(localAppData, "Microsoft", "Edge", "User Data");
            foreach (var profile in EnumerateDirectory(new DirectoryInfo(profiles), progress))
            {
                if (!progress.Visit())
                    return;

                if (profile is not DirectoryInfo || !IsProfileName(profile.Name))
                    continue;

                directories.Push(new DirectoryInfo(Path.Combine(profile.FullName, "Cache", "Cache_Data")));
                directories.Push(new DirectoryInfo(Path.Combine(profile.FullName, "Code Cache")));
            }
        }

        while (directories.TryPop(out var directory))
        {
            foreach (var entry in EnumerateDirectory(directory, progress))
            {
                if (!progress.Visit())
                    return;

                if (entry is DirectoryInfo child)
                {
                    if ((child.Attributes & FileAttributes.ReparsePoint) == 0)
                        directories.Push(child);
                    else
                        progress.Skipped++;
                    continue;
                }

                if ((entry.Attributes & UnsafeFiles) != 0)
                {
                    progress.Skipped++;
                    continue;
                }

                if (entry.LastWriteTimeUtc >= cutoff)
                    continue;

                string path = entry.FullName;
                using var handle = OpenFile(path, forDelete: false);
                if (!TryReadSnapshot(handle, path, out var snapshot))
                {
                    progress.Skipped++;
                    continue;
                }

                if (snapshot.LastWriteTime < cutoff.ToFileTimeUtc())
                    progress.Files.Add(new CleanupFile(category, path, snapshot));
            }
        }
    }

    private static IEnumerable<FileSystemInfo> EnumerateDirectory(DirectoryInfo directory, ScanProgress progress)
    {
        progress.CheckCancellation();
        if (!IsRegularDirectoryPath(directory.FullName, out bool missing))
        {
            if (!missing)
                progress.Skipped++;
            yield break;
        }

        IEnumerator<FileSystemInfo> entries;
        try
        {
            entries = directory.EnumerateFileSystemInfos("*", Enumeration).GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            progress.Skipped++;
            yield break;
        }

        using (entries)
        {
            while (true)
            {
                try
                {
                    if (!entries.MoveNext())
                        break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    progress.Skipped++;
                    break;
                }

                yield return entries.Current;
            }
        }
    }

    private static bool IsRegularDirectoryPath(string path, out bool missing)
    {
        missing = false;
        try
        {
            var ancestors = new Stack<string>();
            for (string? directory = path; directory is not null; directory = Path.GetDirectoryName(directory))
                ancestors.Push(directory);

            foreach (string directory in ancestors)
            {
                var attributes = File.GetAttributes(directory);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            missing = ex is FileNotFoundException or DirectoryNotFoundException;
            return false;
        }
    }

    private static bool IsProfileName(string name)
    {
        const string prefix = "Profile ";
        return name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length &&
                name.AsSpan(prefix.Length).IndexOfAnyExceptInRange('0', '9') < 0);
    }

    private static bool IsBrowserRunning(CleanupCategory category)
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(category == CleanupCategory.ChromeCache ? "chrome" : "msedge");
            foreach (Process process in processes)
                process.Dispose();
            return processes.Length != 0;
        }
        catch (Win32Exception)
        {
            return true;
        }
    }

    private static bool TryDelete(CleanupFile file)
    {
        if (!IsRegularDirectoryPath(Path.GetDirectoryName(file.Path)!, out _))
            return false;

        // Recheck identity and metadata on the same handle used to delete. No path-based deletion follows the check.
        using var handle = OpenFile(file.Path, forDelete: true);
        byte deleteFile = 1;
        return TryReadSnapshot(handle, file.Path, out var current) && current == file.Snapshot &&
            (file.MissingTarget is null || ReferenceAudit.IsMissingFixedLocalTarget(file.MissingTarget)) &&
            SetFileInformationByHandle(handle, FileInfoClass.Disposition, ref deleteFile, 1);
    }

    private static SafeFileHandle OpenFile(string path, bool forDelete, bool stableRead = false)
    {
        const uint readAttributes = 0x80;
        const uint deleteAccess = 0x10000;
        const uint genericRead = 0x80000000;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        return CreateFile(ExtendedPathPrefix + path, forDelete ? readAttributes | deleteAccess : stableRead ? genericRead : readAttributes,
            forDelete ? FileShare.None : stableRead ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
    }

    private static bool TryReadSnapshot(SafeFileHandle handle, string path, out FileSnapshot snapshot)
    {
        snapshot = default;
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information) ||
            (information.Attributes & UnsafeFiles) != 0 || information.NumberOfLinks != 1 ||
            (information.FileIndexHigh == 0 && information.FileIndexLow == 0))
            return false;

        // A junction introduced in a parent between validation and open resolves to a different name.
        string expected = ExtendedPathPrefix + path;
        var resolvedPath = new StringBuilder(expected.Length + 1);
        uint length = GetFinalPathNameByHandle(handle, resolvedPath, (uint)resolvedPath.Capacity, 0);
        if (length != expected.Length || !expected.Equals(resolvedPath.ToString(), StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandleEx(handle, FileInfoClass.Basic, out var basic, FileBasicInfoSize))
            return false;

        snapshot = new FileSnapshot(Combine(information.SizeHigh, information.SizeLow), basic.LastWriteTime,
            basic.CreationTime, basic.ChangeTime, information.VolumeSerial,
            Combine(information.FileIndexHigh, information.FileIndexLow));
        return true;
    }

    private static long Combine(uint high, uint low) => ((long)high << 32) | low;

    private sealed class ScanProgress(CancellationToken cancellationToken)
    {
        private int visited;
        public List<CleanupFile> Files { get; } = [];
        public int Skipped { get; set; }
        public bool LimitReached { get; private set; }

        public void CheckCancellation() => cancellationToken.ThrowIfCancellationRequested();

        public bool Visit()
        {
            CheckCancellation();
            LimitReached = ++visited > MaxEntriesPerCategory || Files.Count >= MaxFilesPerCategory;
            return !LimitReached;
        }
    }

    private enum FileInfoClass { Basic = 0, Disposition = 4 }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public FileAttributes Attributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerial;
        public uint SizeHigh;
        public uint SizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public FileAttributes Attributes;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, FileInfoClass informationClass,
        out FileBasicInfo information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, FileInfoClass informationClass,
        ref byte information, uint size);
}
