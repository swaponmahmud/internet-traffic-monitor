using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CloudCorePcCare;

internal sealed record RegistryCandidate(RegistryHive Hive, RegistryView View, string KeyPath, string ValueName,
    string RawValue, RegistryValueKind Kind, string Target);

internal enum RegistrySkipReason { OutOfScope, Duplicate, EntryMissing, ValueChanged, TargetNotMissing, AccessDenied, Unavailable }

internal sealed record RegistrySkip(RegistryCandidate Candidate, RegistrySkipReason Reason);

internal sealed record RegistryCleanupResult(int DeletedCount, int SkippedCount, string? BackupDirectory,
    IReadOnlyList<RegistrySkip>? Skips = null);

internal interface IRegistryCleanupValue : IDisposable
{
    (string Value, RegistryValueKind Kind)? Read();
    void Delete();
}

internal static class RegistryCleanup
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
    private static readonly UnicodeEncoding RegistryEncoding = new(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
    private static readonly object CleanupLock = new();

    public static RegistryCleanupResult Delete(IReadOnlyList<RegistryCandidate> selected)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        string backupRoot = profile.Length == 0 ? string.Empty :
            Path.Combine(profile, ProductInfo.Publisher, ProductInfo.Name, "Registry backups");
        return Delete(selected, backupRoot, OpenWritableValue, ReferenceAudit.IsMissingFixedLocalTarget);
    }

    internal static bool IsEligible(RegistryCandidate candidate)
    {
        if (candidate.Hive is not (RegistryHive.CurrentUser or RegistryHive.LocalMachine) ||
            candidate.View is not (RegistryView.Registry32 or RegistryView.Registry64) ||
            candidate.Kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString) ||
            candidate.RawValue.Length is 0 or > 32_768 || candidate.RawValue.Contains('\0') ||
            candidate.ValueName.Length > 16_383 || candidate.ValueName.Any(char.IsControl) ||
            !HasValidUnicode(candidate.RawValue) || !HasValidUnicode(candidate.ValueName))
            return false;

        // A machine-wide value may point to an existing file for a different Windows account.
        if (candidate.Hive == RegistryHive.LocalMachine &&
            (candidate.RawValue.Contains("%UserProfile%", StringComparison.OrdinalIgnoreCase) ||
             candidate.RawValue.Contains("%AppData%", StringComparison.OrdinalIgnoreCase) ||
             candidate.RawValue.Contains("%LocalAppData%", StringComparison.OrdinalIgnoreCase)))
            return false;

        if (IsRun(candidate))
        {
            if (candidate.ValueName.Length == 0)
                return false;

            // Windows can try multiple executable paths for an unquoted command containing spaces.
            // Only accept a bare unquoted path, or an explicitly quoted executable with optional arguments.
            var command = candidate.RawValue.Trim();
            if (command.Length == 0)
                return false;
            if (command[0] != '"')
                return !command.Any(char.IsWhiteSpace);
            int closingQuote = command.IndexOf('"', 1);
            return closingQuote > 1 && (closingQuote == command.Length - 1 || char.IsWhiteSpace(command[closingQuote + 1]));
        }

        if (candidate.ValueName.Length != 0 ||
            !candidate.KeyPath.StartsWith(AppPathsKey + "\\", StringComparison.OrdinalIgnoreCase))
            return false;
        string child = candidate.KeyPath[(AppPathsKey.Length + 1)..];
        return child.Length is > 4 and <= 255 && child.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            child.IndexOfAny(['\\', '/', '[', ']', ':', '*', '?', '"', '<', '>', '|']) < 0 &&
            !child.Any(char.IsControl) && HasValidUnicode(child);
    }

    internal static RegistryCleanupResult Delete(IReadOnlyList<RegistryCandidate> selected, string backupRoot,
        Func<RegistryCandidate, IRegistryCleanupValue?> openValue, Func<string, bool> isMissing)
    {
        lock (CleanupLock)
        {
            var pending = new List<(RegistryCandidate Candidate, IRegistryCleanupValue Value)>();
            var skipped = new List<RegistrySkip>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var candidate in selected)
                {
                    if (!IsEligible(candidate))
                    {
                        skipped.Add(new RegistrySkip(candidate, RegistrySkipReason.OutOfScope));
                        continue;
                    }

                    // HKCU Run and both App Paths locations are shared in the two views.
                    var view = candidate.Hive == RegistryHive.CurrentUser || !IsRun(candidate)
                        ? RegistryView.Default : candidate.View;
                    if (!seen.Add($"{candidate.Hive}\0{view}\0{candidate.KeyPath}\0{candidate.ValueName}"))
                    {
                        skipped.Add(new RegistrySkip(candidate, RegistrySkipReason.Duplicate));
                        continue;
                    }

                    IRegistryCleanupValue? value = null;
                    try
                    {
                        value = openValue(candidate);
                        if (value is null)
                        {
                            skipped.Add(new RegistrySkip(candidate, RegistrySkipReason.EntryMissing));
                            continue;
                        }
                        if (CheckValue(candidate, value, isMissing) is { } reason)
                        {
                            skipped.Add(new RegistrySkip(candidate, reason));
                            continue;
                        }
                        pending.Add((candidate, value));
                        value = null; // The pending collection now owns the writable handle.
                    }
                    catch (Exception error) when (IsUnavailable(error))
                    {
                        skipped.Add(new RegistrySkip(candidate, ReasonFor(error)));
                    }
                    finally
                    {
                        value?.Dispose();
                    }
                }

                if (pending.Count == 0)
                    return new RegistryCleanupResult(0, skipped.Count, null, skipped.AsReadOnly());

                string backupDirectory = WriteBackup(backupRoot, pending.Select(entry => entry.Candidate));
                int deleted = 0;
                foreach (var (candidate, value) in pending)
                {
                    try
                    {
                        if (CheckValue(candidate, value, isMissing) is { } reason)
                        {
                            skipped.Add(new RegistrySkip(candidate, reason));
                            continue;
                        }
                        value.Delete();
                        deleted++;
                    }
                    catch (Exception error) when (IsUnavailable(error) || error is ArgumentException)
                    {
                        skipped.Add(new RegistrySkip(candidate, ReasonFor(error)));
                    }
                }
                return new RegistryCleanupResult(deleted, skipped.Count, backupDirectory, skipped.AsReadOnly());
            }
            finally
            {
                foreach (var entry in pending)
                    entry.Value.Dispose();
            }
        }
    }

    private static RegistrySkipReason? CheckValue(RegistryCandidate candidate, IRegistryCleanupValue value, Func<string, bool> isMissing)
    {
        var target = ReferenceAudit.RegistryTarget(candidate.RawValue, command: IsRun(candidate));
        if (target is null || !target.Equals(candidate.Target, StringComparison.OrdinalIgnoreCase))
            return RegistrySkipReason.OutOfScope;
        if (!ReferenceAudit.IsMissingRegistryTarget(target, isMissing))
            return RegistrySkipReason.TargetNotMissing;

        // Read immediately before deletion. The registry API does not offer a compare-and-delete operation.
        if (value.Read() is not { } current)
            return RegistrySkipReason.EntryMissing;
        return current.Kind == candidate.Kind && current.Value.Equals(candidate.RawValue, StringComparison.Ordinal)
            ? null : RegistrySkipReason.ValueChanged;
    }

    private static bool IsRun(RegistryCandidate candidate) =>
        candidate.KeyPath.Equals(RunKey, StringComparison.OrdinalIgnoreCase);

    private static IRegistryCleanupValue? OpenWritableValue(RegistryCandidate candidate)
    {
        using var root = RegistryKey.OpenBaseKey(candidate.Hive, candidate.View);
        var key = root.OpenSubKey(candidate.KeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.QueryValues | RegistryRights.SetValue);
        return key is null ? null : new WritableValue(key, candidate.ValueName);
    }

    private static string WriteBackup(string backupRoot, IEnumerable<RegistryCandidate> entries)
    {
        if (!Path.IsPathFullyQualified(backupRoot))
            throw new IOException("The current user's local backup folder is unavailable.");
        string root = Path.GetFullPath(backupRoot);
        string? volume = Path.GetPathRoot(root);
        if (volume is null || volume.Length != 3 || new DriveInfo(volume).DriveType != DriveType.Fixed)
            throw new IOException("The registry backup folder must be on a fixed local drive.");

        EnsureNormalDirectories(root, allowMissing: true);
        string directory = Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss'Z'}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        EnsureNormalDirectories(directory, allowMissing: false);

        var restoreCommands = new List<string>();
        foreach (var view in entries.GroupBy(entry => entry.View))
        {
            int bitness = view.Key == RegistryView.Registry32 ? 32 : 64;
            string name = $"restore-{bitness}-bit.reg";
            WriteBackupFile(Path.Combine(directory, name), writer =>
            {
                writer.WriteLine("Windows Registry Editor Version 5.00");
                writer.WriteLine();
                foreach (var key in view.GroupBy(entry => FullKey(entry), StringComparer.OrdinalIgnoreCase))
                {
                    writer.WriteLine($"[{key.Key}]");
                    foreach (var entry in key)
                        WriteValue(writer, entry);
                    writer.WriteLine();
                }
            });
            restoreCommands.Add($"reg import \"{name}\" /reg:{bitness}");
        }
        WriteBackupFile(Path.Combine(directory, "Restore.txt"), writer =>
        {
            writer.WriteLine("CloudCore PC Care registry backup");
            writer.WriteLine("This backup holds the selected values that qualified before deletion. Check which entries were removed before restoring.");
            writer.WriteLine("Import can overwrite a newer value with the same name. Review the matching file first and restore only what you need.");
            writer.WriteLine("Open Command Prompt in this folder under the same Windows account and run the applicable command.");
            writer.WriteLine("HKEY_LOCAL_MACHINE values may require an elevated Command Prompt.");
            writer.WriteLine();
            foreach (string command in restoreCommands)
                writer.WriteLine(command);
        });
        return directory;
    }

    private static void EnsureNormalDirectories(string path, bool allowMissing)
    {
        var ancestors = new Stack<string>();
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            ancestors.Push(part);

        while (ancestors.TryPop(out string? folder))
        {
            try
            {
                var attributes = File.GetAttributes(folder);
                if (!attributes.HasFlag(FileAttributes.Directory) ||
                    (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0)
                    throw new IOException("The registry backup path is not a normal local folder.");
            }
            catch (Exception error) when (allowMissing && error is (FileNotFoundException or DirectoryNotFoundException))
            {
                return;
            }
        }
    }

    private static void WriteBackupFile(string path, Action<TextWriter> write)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using (var writer = new StreamWriter(file, RegistryEncoding, leaveOpen: true))
        {
            writer.NewLine = "\r\n";
            write(writer);
        }
        file.Flush(flushToDisk: true);
    }

    private static string FullKey(RegistryCandidate candidate) =>
        (candidate.Hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER\\" : "HKEY_LOCAL_MACHINE\\") + candidate.KeyPath;

    private static void WriteValue(TextWriter writer, RegistryCandidate candidate)
    {
        string name = candidate.ValueName.Length == 0 ? "@" :
            "\"" + candidate.ValueName.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        writer.Write(name);
        writer.Write(candidate.Kind == RegistryValueKind.ExpandString ? "=hex(2):" : "=hex(1):");
        byte[] bytes = RegistryEncoding.GetBytes(candidate.RawValue + '\0');
        for (int index = 0; index < bytes.Length; index++)
        {
            if (index > 0)
            {
                writer.Write(',');
                if (index % 24 == 0)
                {
                    writer.WriteLine('\\');
                    writer.Write("  ");
                }
            }
            writer.Write(bytes[index].ToString("x2"));
        }
        writer.WriteLine();
    }

    private static bool HasValidUnicode(string text)
    {
        try
        {
            _ = RegistryEncoding.GetByteCount(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsUnavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;

    private static RegistrySkipReason ReasonFor(Exception error) => error switch
    {
        UnauthorizedAccessException or SecurityException => RegistrySkipReason.AccessDenied,
        IOException { InnerException: Win32Exception { NativeErrorCode: 5 or 1314 } } => RegistrySkipReason.AccessDenied,
        IOException { InnerException: Win32Exception { NativeErrorCode: 2 or 3 or 1018 } } => RegistrySkipReason.EntryMissing,
        _ => RegistrySkipReason.Unavailable
    };

    private sealed class WritableValue(RegistryKey key, string name) : IRegistryCleanupValue
    {
        public (string Value, RegistryValueKind Kind)? Read()
        {
            uint size = 0;
            int status = RegQueryValueExW(key.Handle, name, 0, out _, null, ref size);
            if (IsMissingValue(status))
                return null;
            if (status != 0)
                throw new IOException("Windows could not read this registry value.", new Win32Exception(status));
            if (size is < 2 or > (32_768 + 1) * 2)
                return (string.Empty, RegistryValueKind.Unknown);

            byte[] data = new byte[size];
            // Obtain the unexpanded bytes and current type in one query. Leave malformed strings alone.
            status = RegQueryValueExW(key.Handle, name, 0, out uint kind, data, ref size);
            if (IsMissingValue(status))
                return null;
            if (status == 234) // ERROR_MORE_DATA: the value grew between reads.
                return (string.Empty, RegistryValueKind.Unknown);
            if (status != 0)
                throw new IOException("Windows could not read this registry value.", new Win32Exception(status));
            if (kind is not ((uint)RegistryValueKind.String or (uint)RegistryValueKind.ExpandString) ||
                size < 2 || size > data.Length || (size & 1) != 0 || data[size - 2] != 0 || data[size - 1] != 0)
                return (string.Empty, RegistryValueKind.Unknown);
            try
            {
                return (RegistryEncoding.GetString(data, 0, (int)size - 2), (RegistryValueKind)kind);
            }
            catch (DecoderFallbackException)
            {
                return (string.Empty, RegistryValueKind.Unknown);
            }
        }

        private static bool IsMissingValue(int status) => status is 2 or 3 or 1018;

        public void Delete()
        {
            // RegistryKey.DeleteValue suppresses several Win32 failures for compatibility.
            int status = RegDeleteValueW(key.Handle, name);
            if (status != 0)
                throw new IOException("Windows could not delete this registry value.", new Win32Exception(status));
        }
        public void Dispose() => key.Dispose();
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, nint reserved, out uint type,
        [Out] byte[]? data, ref uint size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegDeleteValueW(SafeRegistryHandle key, string name);
}
