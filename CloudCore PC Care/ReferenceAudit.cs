using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace CloudCorePcCare;

internal sealed record BrokenShortcut(string Path, string Target);

internal static class ReferenceAudit
{
    private const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion";
    private const int MaxExamined = 10_000;
    private const int MaxVisibleFindings = 500;
    private const int MaxShortcutBytes = 256 * 1024;
    private const int ShellLinkHeaderSize = 76;
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Encoding StrictUnicode = new UnicodeEncoding(false, false, true);
    private static readonly Lazy<Encoding> Ansi = new(() =>
    {
        var codePage = (int)GetACP();
        return codePage == 65001 ? new UTF8Encoding(false, true) :
            CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback) ?? Encoding.ASCII;
    });

    public static ScanReading ScanShortcuts(CancellationToken cancellationToken, Action<BrokenShortcut>? onBroken = null)
    {
        (Environment.SpecialFolder Folder, bool Recurse)[] locations =
        [
            (Environment.SpecialFolder.DesktopDirectory, false), (Environment.SpecialFolder.CommonDesktopDirectory, false),
            (Environment.SpecialFolder.StartMenu, true), (Environment.SpecialFolder.CommonStartMenu, true)
        ];
        return ScanShortcutFolders(locations.Select(location =>
            (Environment.GetFolderPath(location.Folder, Environment.SpecialFolderOption.DoNotVerify), location.Recurse)),
            cancellationToken, onBroken);
    }

    internal static ScanReading ScanShortcutFolders(IEnumerable<(string Path, bool Recurse)> folders, CancellationToken cancellationToken,
        Action<BrokenShortcut>? onBroken = null)
    {
        var report = new AuditSummary(cancellationToken);
        var pending = new Stack<(string Path, bool Recurse)>(folders.Where(folder => folder.Path.Length != 0));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!report.LimitReached && pending.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(folder.Path) || InspectPath(folder.Path) != PathState.Present)
                continue;

            try
            {
                foreach (var entry in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos())
                {
                    if (!report.Visit())
                        break;
                    var attributes = entry.Attributes;
                    if (HasUnsafeAttributes(attributes))
                        continue;
                    if (attributes.HasFlag(FileAttributes.Directory))
                    {
                        if (folder.Recurse)
                            pending.Push((entry.FullName, true));
                        continue;
                    }
                    if (!entry.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var target = ReadShortcutTarget(entry.FullName);
                    if (target is null || !IsMissingFixedLocalTarget(target))
                        continue;
                    report.Finding(new ScanDetail(entry.Name, $"{entry.FullName}\nMissing target: {target}"));
                    onBroken?.Invoke(new BrokenShortcut(entry.FullName, target));
                }
            }
            catch (Exception error) when (IsInaccessible(error))
            {
                report.Unreadable++;
            }
        }

        return report.Result(ScanArea.InvalidShortcuts, "missing targets",
            "Checks explicit local targets in .lnk files on the Desktop and in Start menu folders. Links that need Windows to resolve their targets are skipped.");
    }

    public static ScanReading ScanRegistry(CancellationToken cancellationToken, bool machineOnly = false)
    {
        var report = new AuditSummary(cancellationToken);
        // The current-user keys and machine App Paths are shared on Windows 10 and 11.
        // Machine Run values are redirected, so identical entries in its two views are distinct.
        (RegistryHive Hive, RegistryView View)[] sources =
        [
            (RegistryHive.CurrentUser, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32)
        ];
        foreach (var (hive, view) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (machineOnly && hive != RegistryHive.LocalMachine)
                continue;
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                ReadRunReferences(root, hive, report);
                if (view == RegistryView.Registry64 && !report.LimitReached)
                    ReadAppPathReferences(root, hive, report);
            }
            catch (Exception error) when (IsInaccessible(error))
            {
                report.Unreadable++;
            }
            if (report.LimitReached)
                break;
        }

        return report.Result(ScanArea.RegistryEntries, "potential stale references",
            machineOnly
                ? "Checks machine-wide Run and App Paths entries for missing executables. Select eligible entries to back up and remove."
                : "Checks Run and App Paths entries for missing executables. Machine-wide entries can require administrator permission.");
    }

    private static void ReadRunReferences(RegistryKey root, RegistryHive hive, AuditSummary report)
    {
        const string path = CurrentVersion + @"\Run";
        using var run = root.OpenSubKey(path, writable: false);
        if (run is null)
            return;

        foreach (var name in run.GetValueNames())
        {
            if (!report.Visit())
                return;
            AddRegistryFinding(run, hive, path, name, name.Length == 0 ? "(Default)" : name, command: true, report);
        }
    }

    private static void ReadAppPathReferences(RegistryKey root, RegistryHive hive, AuditSummary report)
    {
        const string path = CurrentVersion + @"\App Paths";
        using var appPaths = root.OpenSubKey(path, writable: false);
        if (appPaths is null)
            return;

        foreach (var name in appPaths.GetSubKeyNames())
        {
            if (!report.Visit())
                return;
            using var entry = appPaths.OpenSubKey(name, writable: false);
            if (entry is not null)
                AddRegistryFinding(entry, hive, $@"{path}\{name}", string.Empty, name, command: false, report);
        }
    }

    private static void AddRegistryFinding(RegistryKey key, RegistryHive hive, string path, string valueName,
        string label, bool command, AuditSummary report)
    {
        try
        {
            if (key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw ||
                RegistryTarget(raw, command) is not { } target || !IsMissingRegistryTarget(target, IsMissingFixedLocalTarget))
                return;

            var candidate = new RegistryCandidate(hive, key.View, path, valueName, raw, key.GetValueKind(valueName), target);
            var view = !command || hive == RegistryHive.CurrentUser ? "shared view"
                : key.View == RegistryView.Registry32 ? "32-bit view" : "64-bit view";
            var eligible = RegistryCleanup.IsEligible(candidate);
            var detail = $"{key.Name} ({view})\nMissing executable: {target}";
            if (!eligible)
                detail += "\nReport only: the value cannot be safely interpreted or backed up.";
            report.Finding(new ScanDetail(label, detail, eligible ? candidate : null));
        }
        catch (Exception error) when (IsInaccessible(error))
        {
            report.Unreadable++;
        }
    }

    internal static string? RegistryTarget(string? value, bool command)
    {
        // Parse only an unambiguous executable token. Never display or expand command arguments.
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32_768)
            return null;
        var token = value.Trim();
        if (token[0] == '"')
        {
            int end = token.IndexOf('"', 1);
            if (end <= 1 || (!command && end != token.Length - 1))
                return null;
            token = token[1..end];
        }
        else if (command)
        {
            int end = token.IndexOfAny([' ', '\t', '\r', '\n']);
            if (end != -1)
                token = token[..end];
        }

        var path = NormalizeDrivePath(ExpandKnownPathPrefix(token));
        return path is not null && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static string ExpandKnownPathPrefix(string value)
    {
        // Other variables can be application data or vary across registry views.
        (string Prefix, Environment.SpecialFolder Folder)[] folders =
        [
            ("%SystemRoot%", Environment.SpecialFolder.Windows), ("%WinDir%", Environment.SpecialFolder.Windows),
            ("%LocalAppData%", Environment.SpecialFolder.LocalApplicationData), ("%AppData%", Environment.SpecialFolder.ApplicationData),
            ("%UserProfile%", Environment.SpecialFolder.UserProfile)
        ];
        foreach (var (prefix, folder) in folders)
        {
            if (value.Length > prefix.Length && value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                value[prefix.Length] is '\\' or '/')
                return Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify) + value[prefix.Length..];
        }
        return value;
    }

    internal static bool IsMissingFixedLocalTarget(string target) => InspectPath(target) == PathState.Missing;

    internal static bool IsMissingRegistryTarget(string target, Func<string, bool> isMissing)
    {
        if (!isMissing(target))
            return false;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(windows))
            return false;

        // A 32-bit caller can see a different target for System32 and can use Sysnative for the native directory.
        // Treat a registry target as missing only if every relevant local view is missing.
        string native = Environment.SystemDirectory;
        if (!Path.IsPathFullyQualified(native))
            return false;
        string system32 = Path.TrimEndingDirectorySeparator(native) + Path.DirectorySeparatorChar;
        if (target.StartsWith(system32, StringComparison.OrdinalIgnoreCase))
        {
            string wow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86, Environment.SpecialFolderOption.DoNotVerify);
            return Path.IsPathFullyQualified(wow64) && isMissing(Path.Combine(wow64, target[system32.Length..]));
        }
        string sysnative = Path.Combine(windows, "Sysnative") + Path.DirectorySeparatorChar;
        return !target.StartsWith(sysnative, StringComparison.OrdinalIgnoreCase) ||
            isMissing(Path.Combine(native, target[sysnative.Length..]));
    }

    internal static string? ReadShortcutTarget(string path)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            InspectPath(path) != PathState.Present)
            return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length is < ShellLinkHeaderSize or > MaxShortcutBytes)
                return null;
            var data = new byte[(int)length];
            stream.ReadExactly(data);
            return ParseShortcutTarget(data);
        }
        catch (Exception error) when (IsInaccessible(error) || error is DecoderFallbackException)
        {
            return null;
        }
    }

    private static string? ParseShortcutTarget(ReadOnlySpan<byte> data)
    {
        // MS-SHLLINK, ShellLinkHeader and LinkInfo. Read the stored local path without asking the
        // Shell to load or resolve the link, which could contact a server or activate a component.
        if (ReadNumber(data, 0) != ShellLinkHeaderSize || new Guid(data.Slice(4, 16)) != ShellLinkClass)
            return null;
        int flags = ReadNumber(data, 20);
        const int hasLinkInfo = 0x02;
        const int hasIdList = 0x01;
        const int unverifiedTargets = 0x100 | 0x200 | 0x1000 | 0x02000000 | 0x04000000;
        if ((flags & hasLinkInfo) == 0 || (flags & unverifiedTargets) != 0)
            return null;
        int position = ShellLinkHeaderSize;
        if ((flags & hasIdList) != 0)
        {
            if (data.Length < position + 2)
                return null;
            position += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
        }

        if (data.Length - position < 28)
            return null;
        var info = data[position..];
        int size = ReadNumber(info, 0);
        int header = ReadNumber(info, 4);
        if (size < 28 || size > info.Length || header > size || (header != 28 && header < 36) ||
            (ReadNumber(info, 8) & 3) != 1)
            return null;
        info = info[..size];

        // The source volume must also have been fixed, so a missing removable disk is not a finding.
        int volumeOffset = ReadNumber(info, 12);
        if (volumeOffset < header || volumeOffset > size - 16 || ReadNumber(info, volumeOffset + 4) != (int)DriveType.Fixed)
            return null;

        int pathOffset = ReadNumber(info, 16);
        int suffixOffset = ReadNumber(info, 24);
        bool unicodePath = header >= 36 && ReadNumber(info, 28) != 0;
        bool unicodeSuffix = header >= 36 && ReadNumber(info, 32) != 0;
        var path = ReadLinkString(info, unicodePath ? ReadNumber(info, 28) : pathOffset, header, unicodePath);
        var suffix = ReadLinkString(info, unicodeSuffix ? ReadNumber(info, 32) : suffixOffset, header, unicodeSuffix);
        var target = string.IsNullOrEmpty(path) || suffix is null ? null : NormalizeDrivePath(path + suffix);
        if (target is null || new DriveInfo(target[..3]).DriveType != DriveType.Fixed)
            return null;
        uint serial = (uint)ReadNumber(info, volumeOffset + 8);
        if (serial != 0 && (!GetVolumeInformation(target[..3], IntPtr.Zero, 0, out uint current, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, 0) || serial != current))
            return null;
        return target;
    }

    private static int ReadNumber(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static string? ReadLinkString(ReadOnlySpan<byte> info, int offset, int header, bool unicode)
    {
        if (offset < header || offset >= info.Length)
            return null;
        var data = info[offset..];
        if (!unicode)
        {
            int length = data.IndexOf((byte)0);
            return length < 0 ? null : Ansi.Value.GetString(data[..length]);
        }

        for (int length = 0; length < data.Length - 1; length += 2)
        {
            if (data[length] == 0 && data[length + 1] == 0)
                return StrictUnicode.GetString(data[..length]);
        }
        return null;
    }

    private static string? NormalizeDrivePath(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.AsSpan(2).Contains(':') || path.Contains('%'))
            return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static PathState InspectPath(string path)
    {
        var absolute = NormalizeDrivePath(path);
        if (absolute is null)
            return PathState.Unknown;
        try
        {
            if (new DriveInfo(absolute[..3]).DriveType != DriveType.Fixed)
                return PathState.Unknown;

            var ancestors = new Stack<string>();
            for (string? part = absolute; part is not null; part = Path.GetDirectoryName(part))
                ancestors.Push(part);
            while (ancestors.TryPop(out var candidate))
            {
                var attributes = File.GetAttributes(candidate);
                if (HasUnsafeAttributes(attributes) ||
                    (ancestors.Count != 0 && !attributes.HasFlag(FileAttributes.Directory)))
                    return PathState.Unknown;
            }
            return PathState.Present;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return PathState.Missing;
        }
        catch (Exception error) when (IsInaccessible(error))
        {
            return PathState.Unknown;
        }
    }

    private static bool HasUnsafeAttributes(FileAttributes value) =>
        (value & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0;

    private static bool IsInaccessible(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;

    private enum PathState { Unknown, Present, Missing }

    private sealed class AuditSummary(CancellationToken cancellationToken)
    {
        private readonly List<ScanDetail> details = [];
        private int examined;
        private int findings;
        public bool LimitReached { get; private set; }
        public int Unreadable { get; set; }

        public bool Visit()
        {
            cancellationToken.ThrowIfCancellationRequested();
            LimitReached = ++examined > MaxExamined;
            return !LimitReached;
        }

        public void Finding(ScanDetail detail)
        {
            findings++;
            if (details.Count < MaxVisibleFindings)
                details.Add(detail);
        }

        public ScanReading Result(ScanArea area, string unit, string note)
        {
            var state = LimitReached || Unreadable != 0 ? ScanState.Partial :
                findings == 0 ? ScanState.Complete : ScanState.Attention;
            if (LimitReached)
                note += $" The scan stopped after {MaxExamined:N0} entries.";
            if (Unreadable != 0)
                note += $" {Unreadable:N0} locations could not be read.";
            if (findings > details.Count)
                note += $" The report shows the first {details.Count:N0} findings.";
            return new ScanReading(area, state, $"{findings:N0} {unit}", note, details.AsReadOnly());
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetACP();

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string root, IntPtr volumeName, uint volumeNameSize, out uint serial,
        IntPtr maxComponentLength, IntPtr fileSystemFlags, IntPtr fileSystemName, uint fileSystemNameSize);
}
