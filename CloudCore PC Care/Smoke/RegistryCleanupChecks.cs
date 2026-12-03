using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CloudCorePcCare;
using Microsoft.Win32;

internal static class RegistryCleanupChecks
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
    private const string MissingExe = @"C:\PcCareFixture\Gone.exe";
    private const string MissingApp = @"C:\PcCareFixture\MissingApp.exe";

    public static void Run()
    {
        var fixture = Directory.CreateTempSubdirectory("CloudCorePcCare-RegistrySmoke-");
        try
        {
            BackupPrecedesSelectedDeletion(Path.Combine(fixture.FullName, "backups"));
            SkipChangedRecoveredAndUnsafeValues(Path.Combine(fixture.FullName, "skipped"));
            PreserveSharedDuplicatesAndRedirectedTargets(Path.Combine(fixture.FullName, "views"));
            RecheckAfterBackup(Path.Combine(fixture.FullName, "recheck"));
            BackupFailurePreventsDeletion(Path.Combine(fixture.FullName, "blocked"));
            PreserveBackupWhenDeletionDenied(Path.Combine(fixture.FullName, "denied"));
            Console.WriteLine("PASS registry selection, scope and revalidation, durable backup, denied access, and restore encoding.");
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    private static void BackupPrecedesSelectedDeletion(string root)
    {
        var run = Run("হিসাব \"দর\" \\ Startup") with
        {
            Hive = RegistryHive.LocalMachine,
            View = RegistryView.Registry32,
            RawValue = "\"C:\\PcCareFixture\\Gone.exe\" --name=\"বাংলা\" --folder=\"%TEMP%\\Folder\"",
            Kind = RegistryValueKind.ExpandString
        };
        var app = new RegistryCandidate(RegistryHive.CurrentUser, RegistryView.Registry64,
            AppPaths + @"\MissingApp.exe", "", MissingApp, RegistryValueKind.String, MissingApp);
        var unrelated = Run("Unselected");
        var registry = new FakeRegistry(run, app, unrelated);
        registry.BeforeDelete = () => VerifyBackups(Directory.GetDirectories(root).Single(), run, app);

        var result = RegistryCleanup.Delete([run, app], root, registry.Open, _ => true);

        Require(result is { DeletedCount: 2, SkippedCount: 0, BackupDirectory: not null },
            "Two selected, unchanged eligible entries should be deleted.");
        Require(registry[run].Current is null && registry[app].Current is null &&
            registry[unrelated].Current is not null && !registry.Opened.Contains(unrelated),
            "Registry cleanup touched an unselected entry.");
        VerifyBackups(result.BackupDirectory!, run, app);
    }

    private static void VerifyBackups(string directory, RegistryCandidate run, RegistryCandidate app)
    {
        var files = Directory.GetFiles(directory, "*.reg");
        Require(files.Length == 2, "32-bit and 64-bit snapshots must be separate.");
        VerifyRegFile(Path.Combine(directory, "restore-32-bit.reg"), "HKEY_LOCAL_MACHINE", run);
        VerifyRegFile(Path.Combine(directory, "restore-64-bit.reg"), "HKEY_CURRENT_USER", app);
        string instructions = File.ReadAllText(Path.Combine(directory, "Restore.txt"));
        Require(instructions.Contains("/reg:64", StringComparison.Ordinal) &&
            instructions.Contains("/reg:32", StringComparison.Ordinal),
            "Restore instructions must retain the original registry views.");
    }

    private static void VerifyRegFile(string file, string hive, RegistryCandidate expected)
    {
        byte[] bytes = File.ReadAllBytes(file);
        Require(bytes.Length > 2 && bytes[0] == 0xff && bytes[1] == 0xfe, "Registry backup must be UTF-16LE with BOM.");

        string contents = Regex.Replace(Encoding.Unicode.GetString(bytes.AsSpan(2)), @"\\\r?\n[ \t]*", "");
        string[] lines = contents.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Require(lines.Length == 3 && lines[0] == "Windows Registry Editor Version 5.00" &&
            lines[1] == $"[{hive}\\{expected.KeyPath}]", "Each backup must contain only the selected value's key.");

        string escaped = expected.ValueName.Replace("\\", "\\\\").Replace("\"", "\\\"");
        string name = expected.ValueName.Length == 0 ? "@" : $"\"{escaped}\"";
        string prefix = $"{name}=hex({(int)expected.Kind:x}):";
        Require(lines[2].StartsWith(prefix, StringComparison.OrdinalIgnoreCase),
            "The exported name, default-value syntax, or value kind was incorrect.");

        byte[] value = lines[2][prefix.Length..].Split(',').Select(hex => Convert.ToByte(hex, 16)).ToArray();
        Require(value.SequenceEqual(Encoding.Unicode.GetBytes(expected.RawValue + "\0")),
            "Registry backup did not preserve the selected value's Unicode content and terminator.");
    }

    private static void SkipChangedRecoveredAndUnsafeValues(string root)
    {
        var changed = Run("Changed");
        var changedKind = Run("Changed kind");
        var restored = Run("Recovered") with { RawValue = MissingApp, Target = MissingApp };
        var denied = Run("Write denied");
        var removed = Run("Already removed");
        var wrongTarget = Run("Mismatched target") with { Target = @"C:\PcCareFixture\Different.exe" };
        RegistryCandidate[] unsafeCandidates =
        [
            Run("Outside scope") with { KeyPath = RunKey + "Once" },
            Run("Different hive") with { Hive = RegistryHive.Users },
            Run("Other account path") with
            {
                Hive = RegistryHive.LocalMachine,
                Kind = RegistryValueKind.ExpandString,
                RawValue = "\"%LOCALAPPDATA%\\CloudCoreFixture.exe\""
            },
            Run("Ambiguous view") with { View = RegistryView.Default },
            Run("Nested key") with { KeyPath = AppPaths + @"\Nested\Gone.exe", ValueName = "" },
            Run("Named App Paths value") with { KeyPath = AppPaths + @"\Gone.exe", ValueName = "Path" },
            Run("Injected\r\nvalue")
        ];
        RegistryCandidate[] selected = [changed, changedKind, restored, denied, removed, wrongTarget, .. unsafeCandidates];
        var registry = new FakeRegistry(selected);
        registry[changed].Current = (changed.RawValue + " --changed", changed.Kind);
        registry[changedKind].Current = (changedKind.RawValue, RegistryValueKind.ExpandString);
        registry[denied].DenyOpen = true;
        registry[removed].Current = null;

        var result = RegistryCleanup.Delete(selected, root, registry.Open, target => target != MissingApp);

        Require(result.DeletedCount == 0 && result.SkippedCount == selected.Length && result.BackupDirectory is null,
            "Ineligible entries must not be backed up or deleted.");
        Require(!unsafeCandidates.Any(registry.Opened.Contains) &&
            selected.Where(candidate => candidate != removed).All(candidate => registry[candidate].Current is not null),
            "An out-of-scope value was opened or a skipped value was removed.");
        var reasons = result.Skips!.ToDictionary(skip => skip.Candidate, skip => skip.Reason);
        Require(reasons[changed] == RegistrySkipReason.ValueChanged &&
            reasons[changedKind] == RegistrySkipReason.ValueChanged &&
            reasons[restored] == RegistrySkipReason.TargetNotMissing &&
            reasons[denied] == RegistrySkipReason.AccessDenied &&
            reasons[removed] == RegistrySkipReason.EntryMissing &&
            reasons[wrongTarget] == RegistrySkipReason.OutOfScope &&
            unsafeCandidates.All(candidate => reasons[candidate] == RegistrySkipReason.OutOfScope),
            "Each skipped entry must report its actual refusal reason.");
    }

    private static void PreserveSharedDuplicatesAndRedirectedTargets(string root)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string wow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        string native = Environment.SystemDirectory;
        const string executable = "CloudCoreSoft.Redirected.Fixture.exe";
        var original = Run("Shared run");
        var alias = original with { View = RegistryView.Registry32 };
        string system32Target = Path.Combine(native, executable);
        var system32 = Run("Redirected System32") with { RawValue = $"\"{system32Target}\"", Target = system32Target };
        string sysnativeTarget = Path.Combine(windows, "Sysnative", executable);
        var registry = new FakeRegistry(original, alias, system32);
        bool Exists(string path) => path.Equals(Path.Combine(wow64, executable), StringComparison.OrdinalIgnoreCase);

        Require(!ReferenceAudit.IsMissingRegistryTarget(system32Target, path => !Exists(path)) &&
            !ReferenceAudit.IsMissingRegistryTarget(sysnativeTarget,
                path => !path.Equals(system32Target, StringComparison.OrdinalIgnoreCase)),
            "Executable present in an alternate Windows filesystem view must be protected.");
        var result = RegistryCleanup.Delete([original, alias, system32], root, registry.Open, path => !Exists(path));
        Require(result is { DeletedCount: 1, SkippedCount: 2 } &&
            result.Skips!.Any(skip => skip.Candidate == alias && skip.Reason == RegistrySkipReason.Duplicate) &&
            result.Skips!.Any(skip => skip.Candidate == system32 && skip.Reason == RegistrySkipReason.TargetNotMissing) &&
            registry[system32].Current is not null && !registry.Opened.Contains(alias),
            "Shared keys must only be processed once, and alternate-view targets must be preserved.");
    }

    private static void RecheckAfterBackup(string root)
    {
        var changed = Run("Changed after backup");
        var recovered = Run("Target restored after backup") with { RawValue = MissingApp, Target = MissingApp };
        var registry = new FakeRegistry(changed, recovered);
        bool BackupExists() => Directory.Exists(root) && Directory.EnumerateFiles(root, "*.reg", SearchOption.AllDirectories).Any();
        registry[changed].BeforeRead = () =>
        {
            if (BackupExists())
                registry[changed].Current = (changed.RawValue + " --new", changed.Kind);
        };

        var result = RegistryCleanup.Delete([changed, recovered], root, registry.Open,
            target => target != MissingApp || !BackupExists());

        Require(result is { DeletedCount: 0, SkippedCount: 2, BackupDirectory: not null } &&
            registry[changed].Current is not null && registry[recovered].Current is not null,
            "Values or targets that change after backup must be preserved.");
    }

    private static void BackupFailurePreventsDeletion(string root)
    {
        File.WriteAllText(root, "A file blocks creation of the backup directory.");
        var entry = Run("Backup unavailable");
        var registry = new FakeRegistry(entry);
        try
        {
            var result = RegistryCleanup.Delete([entry], root, registry.Open, _ => true);
            Require(result.DeletedCount == 0, "A failed backup must prevent deletion.");
        }
        catch (IOException)
        {
            // Surfacing the backup error is allowed; the value still must survive.
        }
        catch (UnauthorizedAccessException)
        {
        }
        Require(registry[entry].Current is not null, "A value was removed despite a failed backup.");
    }

    private static void PreserveBackupWhenDeletionDenied(string root)
    {
        var entry = Run("Deletion denied");
        var registry = new FakeRegistry(entry);
        registry.BeforeDelete = () => throw new UnauthorizedAccessException();
        var result = RegistryCleanup.Delete([entry], root, registry.Open, _ => true);

        Require(result is { DeletedCount: 0, SkippedCount: 1, BackupDirectory: not null } &&
            result.Skips?.Single().Reason == RegistrySkipReason.AccessDenied &&
            File.Exists(Path.Combine(result.BackupDirectory, "restore-64-bit.reg")) &&
            registry[entry].Current is not null, "Denial must preserve both the value and the recoverable backup.");
    }

    private static RegistryCandidate Run(string name) =>
        new(RegistryHive.CurrentUser, RegistryView.Registry64, RunKey, name, MissingExe, RegistryValueKind.String, MissingExe);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class FakeRegistry(params RegistryCandidate[] values)
    {
        private readonly Dictionary<RegistryCandidate, FakeValue> entries = values.ToDictionary(
            candidate => candidate, candidate => new FakeValue((candidate.RawValue, candidate.Kind)));
        public List<RegistryCandidate> Opened { get; } = [];
        public Action? BeforeDelete { get; set; }
        public FakeValue this[RegistryCandidate candidate] => entries[candidate];

        public IRegistryCleanupValue? Open(RegistryCandidate candidate)
        {
            Opened.Add(candidate);
            var handle = entries[candidate];
            if (handle.DenyOpen)
                throw new UnauthorizedAccessException();
            handle.BeforeDelete = BeforeDelete;
            return handle;
        }
    }

    private sealed class FakeValue((string Value, RegistryValueKind Kind) value) : IRegistryCleanupValue
    {
        public (string Value, RegistryValueKind Kind)? Current { get; set; } = value;
        public bool DenyOpen { get; set; }
        public Action? BeforeRead { get; set; }
        public Action? BeforeDelete { get; set; }

        public (string Value, RegistryValueKind Kind)? Read()
        {
            BeforeRead?.Invoke();
            return Current;
        }

        public void Delete()
        {
            BeforeDelete?.Invoke();
            Current = null;
        }

        public void Dispose() { }
    }
}
