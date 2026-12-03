using System.Buffers.Binary;
using System.IO;
using System.Text;
using CloudCorePcCare;

internal static class ReferenceAuditChecks
{
    public static void Run()
    {
        var fixture = Directory.CreateTempSubdirectory("CloudCorePcCare-ReferenceAudit-");
        try
        {
            var shortcuts = fixture.CreateSubdirectory("Shortcuts");
            string existing = Path.Combine(fixture.FullName, "running.exe");
            string missing = Path.Combine(fixture.FullName, "missing folder", "পুরোনো.exe");
            File.WriteAllBytes(existing, [1, 2, 3]);
            var valid = MakeLink(existing, "");
            var broken = MakeLink(Path.GetDirectoryName(missing)! + "\\", Path.GetFileName(missing), unicode: true);
            string brokenLink = Path.Combine(shortcuts.FullName, "missing.lnk");
            File.WriteAllBytes(brokenLink, broken);
            File.WriteAllBytes(Path.Combine(shortcuts.FullName, "present.LNK"), valid);
            File.WriteAllBytes(Path.Combine(shortcuts.FullName, "network.lnk"), MakeLink(@"\\unreachable.example\share\app.exe", ""));
            File.WriteAllBytes(Path.Combine(shortcuts.FullName, "external.lnk"), MakeLink(missing, "", driveType: 2, unicode: true));
            File.WriteAllBytes(Path.Combine(shortcuts.FullName, "installer.lnk"), MakeLink(missing, "", extraFlags: 0x1000, unicode: true));
            File.WriteAllBytes(Path.Combine(shortcuts.FullName, "truncated.lnk"), broken[..^8]);
            var desktopSubfolder = shortcuts.CreateSubdirectory("Projects");
            File.WriteAllBytes(Path.Combine(desktopSubfolder.FullName, "nested.lnk"), broken);

            var candidates = new List<BrokenShortcut>();
            var result = ReferenceAudit.ScanShortcutFolders([(shortcuts.FullName, false), (shortcuts.FullName, false)],
                default, candidates.Add);
            Require(result.Area == ScanArea.InvalidShortcuts && result.State == ScanState.Attention &&
                result.Details.Count == 1 && candidates.SequenceEqual([new BrokenShortcut(brokenLink, missing)]),
                "Only the one missing fixed-volume shortcut should be reported.");
            Require(ReferenceAudit.ReadShortcutTarget(brokenLink) == missing &&
                ReferenceAudit.IsMissingFixedLocalTarget(missing) &&
                !ReferenceAudit.IsMissingFixedLocalTarget(existing) &&
                !ReferenceAudit.IsMissingFixedLocalTarget(@"\\unreachable.example\share\app.exe"),
                "The shortcut recheck should use only a missing fixed-local target.");
            Require(File.ReadAllBytes(brokenLink).SequenceEqual(broken),
                "Auditing a shortcut must preserve the original file.");
            Require(ReferenceAudit.ScanShortcutFolders([(shortcuts.FullName, true)], default).Details.Count == 2,
                "Start menu mode must include nested links, while Desktop mode stays at the top level.");

            Require(ReferenceAudit.RegistryTarget($"\"{missing}\" --secret example", command: true) == missing &&
                ReferenceAudit.RegistryTarget(missing, command: false) == missing &&
                ReferenceAudit.RegistryTarget(missing + " --test", command: true) is null &&
                ReferenceAudit.RegistryTarget(@"%PrivateToken%\foo.exe", command: false) is null &&
                ReferenceAudit.RegistryTarget(@"\\unreachable.example\share\app.exe", command: false) is null,
                "Registry references must ignore command arguments, ambiguous executable tokens, unknown variables, and network locations.");

            try
            {
                ReferenceAudit.ScanShortcutFolders([(shortcuts.FullName, false)], new CancellationToken(true));
                throw new InvalidOperationException("The shortcut audit ignored cancellation.");
            }
            catch (OperationCanceledException)
            {
            }
            Console.WriteLine("PASS shortcut audit, read-only registry target parsing, network/removable exclusion, and cancellation.");
            CheckShortcutCleanup(fixture, shortcuts, candidates.Single(), existing, broken);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void CheckShortcutCleanup(DirectoryInfo fixture, DirectoryInfo shortcuts, BrokenShortcut restored,
        string existing, byte[] originalLink)
    {
        var cleanup = new CleanupService(fixture.FullName, _ => false, TimeProvider.System);
        var restoredSnapshot = cleanup.SnapshotShortcut(restored) ??
            throw new InvalidOperationException("Could not snapshot the shortcut whose target will reappear.");
        string absentFile = Path.Combine(fixture.FullName, "still-missing.exe");
        string absentLink = Path.Combine(shortcuts.FullName, "approved.lnk");
        File.WriteAllBytes(absentLink, MakeLink(absentFile, "", unicode: true));
        var absentSnapshot = cleanup.SnapshotShortcut(new BrokenShortcut(absentLink, absentFile)) ??
            throw new InvalidOperationException("Could not snapshot the shortcut whose target will remain missing.");
        var scan = cleanup.IncludeInvalidShortcuts(cleanup.Scan(), [restoredSnapshot, absentSnapshot]);
        Require(scan.Categories.Any(group => group.Category == CleanupCategory.InvalidShortcuts && group.FileCount == 2),
            "The cleanup preview did not include both approved shortcut candidates.");

        Directory.CreateDirectory(Path.GetDirectoryName(restored.Target)!);
        File.WriteAllBytes(restored.Target, [4, 5, 6]);
        var cleaned = cleanup.Clean(scan, [CleanupCategory.InvalidShortcuts]);
        Require(cleaned is { DeletedCount: 1, SkippedCount: 1 } &&
            cleaned.DeletedBytes == absentSnapshot.Bytes && !File.Exists(absentLink),
            "Cleanup should remove only the approved shortcut whose target is still missing.");
        Require(File.ReadAllBytes(restored.Path).SequenceEqual(originalLink) &&
            File.ReadAllBytes(restored.Target).SequenceEqual(new byte[] { 4, 5, 6 }) &&
            File.ReadAllBytes(existing).SequenceEqual(new byte[] { 1, 2, 3 }) &&
            File.Exists(Path.Combine(shortcuts.FullName, "present.LNK")) &&
            File.Exists(Path.Combine(shortcuts.FullName, "Projects", "nested.lnk")) &&
            !File.Exists(absentFile), "Shortcut cleanup must preserve restored targets and unselected files.");
        Console.WriteLine("PASS shortcut cleanup rechecks restored targets and preserves unselected data.");
    }

    private static byte[] MakeLink(string path, string suffix, int driveType = 3, int extraFlags = 0, bool unicode = false)
    {
        const int shellHeader = 76;
        const int volumeSize = 17;
        int infoHeader = unicode ? 36 : 28;
        var ansiPath = Encoding.ASCII.GetBytes(path + '\0');
        var ansiSuffix = Encoding.ASCII.GetBytes(suffix + '\0');
        var unicodePath = Encoding.Unicode.GetBytes(path + '\0');
        var unicodeSuffix = Encoding.Unicode.GetBytes(suffix + '\0');
        int pathOffset = infoHeader + volumeSize;
        int suffixOffset = pathOffset + ansiPath.Length;
        int ansiEnd = suffixOffset + ansiSuffix.Length;
        int unicodeSuffixOffset = ansiEnd + unicodePath.Length;
        int infoSize = unicode ? unicodeSuffixOffset + unicodeSuffix.Length : ansiEnd;
        var data = new byte[shellHeader + infoSize + 4];
        Write(data, 0, shellHeader);
        new Guid("00021401-0000-0000-C000-000000000046").TryWriteBytes(data.AsSpan(4, 16));
        Write(data, 20, 2 | extraFlags);
        var info = data.AsSpan(shellHeader, infoSize);
        Write(info, 0, infoSize);
        Write(info, 4, infoHeader);
        Write(info, 8, 1);
        Write(info, 12, infoHeader);
        Write(info, 16, pathOffset);
        Write(info, 24, suffixOffset);
        Write(info, infoHeader, volumeSize);
        Write(info, infoHeader + 4, driveType);
        Write(info, infoHeader + 12, 16);
        ansiPath.CopyTo(info[pathOffset..]);
        ansiSuffix.CopyTo(info[suffixOffset..]);
        if (unicode)
        {
            Write(info, 28, ansiEnd);
            Write(info, 32, unicodeSuffixOffset);
            unicodePath.CopyTo(info[ansiEnd..]);
            unicodeSuffix.CopyTo(info[unicodeSuffixOffset..]);
        }
        return data;
    }

    private static void Write(Span<byte> buffer, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(buffer[offset..], value);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
