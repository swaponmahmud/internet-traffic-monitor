using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using CloudCorePcCare;

internal static class CleanupChecks
{
    public static void Run()
    {
        DirectoryInfo fixture = Directory.CreateTempSubdirectory("CloudCorePcCare-Smoke-");
        string root = fixture.FullName;
        string temp = Path.Combine(root, "Temp");
        string chrome = Path.Combine(root, "Google", "Chrome", "User Data", "Default");
        string edge = Path.Combine(root, "Microsoft", "Edge", "User Data", "Profile 3");
        DateTimeOffset now = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
        DateTime old = now.UtcDateTime.AddDays(-4);
        bool chromeRunning = false;
        try
        {
            string clean = Write(Path.Combine(temp, "nested", "eligible.bin"), old, 11);
            string changed = Write(Path.Combine(temp, "changed.bin"), old, 7);
            string replaced = Write(Path.Combine(temp, "replaced.bin"), old, 5);
            string locked = Write(Path.Combine(temp, "locked.bin"), old, 3);
            string fresh = Write(Path.Combine(temp, "fresh.bin"), now.UtcDateTime.AddHours(-4), 2);
            string outside = Write(Path.Combine(root, "Documents", "outside.bin"), old, 13);
            string chromeCache = Write(Path.Combine(chrome, "Cache", "Cache_Data", "entry"), old, 17);
            string history = Write(Path.Combine(chrome, "History"), old, 19);
            string cookies = Write(Path.Combine(chrome, "Network", "Cookies"), old, 23);
            string edgeCache = Write(Path.Combine(edge, "Code Cache", "js", "entry"), old, 29);
            string hardLink = Path.Combine(temp, "hard-link.bin");
            Require(CreateHardLink(hardLink, outside, IntPtr.Zero), "Could not create the isolated hardlink fixture.");

            var service = new CleanupService(root, category => category == CleanupCategory.ChromeCache && chromeRunning,
                new FixedTimeProvider(now));

            var scan = service.Scan();
            Require(!scan.LimitReached && scan.Files.Count == 6, "Scan must include only the six eligible files.");
            Require(scan.Categories.Single(group => group.Category == CleanupCategory.TemporaryFiles) is
                { FileCount: 4, Bytes: 26 }, "Temporary-file category totals are incorrect.");
            Require(scan.Files.All(file => File.Exists(file.Path)) && File.Exists(hardLink), "Scanning changed a fixture file.");
            Require(scan.SkippedCount >= 1 && !scan.Files.Any(file => file.Path == hardLink), "Hardlinks must be excluded.");

            // Move the originals or change their contents after preview, then preserve the former timestamps.
            Write(changed, old, 8);
            File.Move(replaced, Path.Combine(root, "original.bin"));
            Write(replaced, old, 5);
            string added = Write(Path.Combine(temp, "added-after-scan.bin"), old, 31);
            chromeRunning = true;
            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var cleaned = service.Clean(scan, [CleanupCategory.TemporaryFiles, CleanupCategory.ChromeCache]);
                Require(cleaned is { DeletedCount: 1, DeletedBytes: 11, SkippedCount: 4 },
                    "Cleanup must skip changed, replaced, active, and locked files.");
            }

            Require(!File.Exists(clean) && Directory.Exists(Path.GetDirectoryName(clean)),
                "Cleanup should remove the approved file and leave its directory intact.");
            Require(new[] { changed, replaced, locked, fresh, added, outside, hardLink, chromeCache, history, cookies, edgeCache }
                .All(File.Exists), "Cleanup touched an unapproved file.");

            var activeScan = service.Scan();
            Require(activeScan.Categories.Single(group => group.Category == CleanupCategory.ChromeCache) is
                { BrowserRunning: true, FileCount: 0 }, "Open browser cache must be excluded at scan time.");
            var edgeOnly = service.Clean(activeScan, [CleanupCategory.EdgeCache]);
            Require(edgeOnly is { DeletedCount: 1, DeletedBytes: 29, SkippedCount: 0 } && !File.Exists(edgeCache),
                "Cleanup did not honor the selected browser category.");

            var canceled = service.Clean(activeScan, [CleanupCategory.TemporaryFiles], new CancellationToken(true));
            Require(canceled is { WasCanceled: true, DeletedCount: 0 }, "Canceled cleanup must retain pending files.");
            Require(new[] { changed, replaced, locked, added }.All(File.Exists), "Canceled cleanup deleted a file.");

            CheckReparseDirectory(service, root, temp, old);
            CheckPrivacyTraces(root, old, now);
            Console.WriteLine("PASS read-only preview, category selection, age cutoff, active browser, cancellation, file identity, and reparse points");
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void CheckPrivacyTraces(string root, DateTime old, DateTimeOffset now)
    {
        var recent = Path.Combine(root, "Recent");
        var shortcut = Write(Path.Combine(recent, "recent.lnk"), old, 8);
        var other = Write(Path.Combine(recent, "recent.txt"), old, 9);
        var jumpList = Write(Path.Combine(recent, "AutomaticDestinations", "list.automaticDestinations-ms"), old, 10);
        var service = new CleanupService(root, _ => false, new FixedTimeProvider(now), recent);
        var scan = service.Scan();
        Require(scan.Files.Where(file => file.Category == CleanupCategory.RecentItems).Select(file => file.Path)
            .SequenceEqual([shortcut]), "Privacy cleanup must preview only top-level Recent Items shortcuts.");
        Require(File.Exists(shortcut), "Privacy scan changed a Recent Items shortcut.");
        Require(service.Clean(scan, [CleanupCategory.RecentItems]) is { DeletedCount: 1, DeletedBytes: 8 } &&
            !File.Exists(shortcut) && File.Exists(other) && File.Exists(jumpList),
            "Privacy cleanup touched an item outside the approved Recent Items shortcut list.");
    }

    private static void CheckReparseDirectory(CleanupService service, string root, string temp, DateTime old)
    {
        string held = Write(Path.Combine(temp, "rename-guard", "outside.bin"), old, 41);
        string originalDirectory = Path.GetDirectoryName(held)!;
        var scan = service.Scan();
        Require(scan.Files.Any(file => file.Path == held), "The file under the normal directory must be in scope.");

        string movedDirectory = Path.Combine(root, "moved-guard");
        Directory.Move(originalDirectory, movedDirectory);
        CreateJunction(originalDirectory, movedDirectory);

        try
        {
            Require(service.Scan().Files.All(file => file.Path != held), "Scan followed a directory junction.");
            var result = service.Clean(scan, [CleanupCategory.TemporaryFiles]);
            Require(result.SkippedCount >= 1 && File.Exists(Path.Combine(movedDirectory, "outside.bin")),
                "Cleanup followed a replaced parent outside the approved directory.");
        }
        finally
        {
            Directory.Delete(originalDirectory);
        }
    }

    private static void CreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /v:off /c mklink /J \"%PCCARE_TEST_JUNCTION%\" \"%PCCARE_TEST_TARGET%\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["PCCARE_TEST_JUNCTION"] = link;
        start.Environment["PCCARE_TEST_TARGET"] = target;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start mklink.");
        Require(process.WaitForExit(5000) && process.ExitCode == 0, "Could not create the isolated junction fixture.");
    }

    private static string Write(string path, DateTime modified, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
        File.SetLastWriteTimeUtc(path, modified);
        return path;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string original, IntPtr security);
}
