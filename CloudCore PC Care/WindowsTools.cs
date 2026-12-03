using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace CloudCorePcCare;

internal sealed record StartupEntry(string Name, string Source, string Command);

internal sealed record StartupInventory(IReadOnlyList<StartupEntry> Entries, int UnreadableSources);

internal enum WindowsTool
{
    StartupApps,
    Storage,
    WindowsUpdate,
    WindowsSecurity
}

internal static class WindowsTools
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    public static StartupInventory ReadStartupEntries()
    {
        var entries = new HashSet<StartupEntry>();
        var unreadableSources = 0;

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            if (!TryReadRunKey(RegistryHive.CurrentUser, view, "Current user registry", entries))
                unreadableSources++;

            if (!TryReadRunKey(RegistryHive.LocalMachine, view, "All users registry", entries))
                unreadableSources++;
        }

        if (!TryReadStartupFolder(Environment.SpecialFolder.Startup, "Current user Startup folder", entries))
            unreadableSources++;

        if (!TryReadStartupFolder(Environment.SpecialFolder.CommonStartup, "All users Startup folder", entries))
            unreadableSources++;

        var sorted = entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Source, StringComparer.Ordinal)
            .ThenBy(entry => entry.Command, StringComparer.Ordinal)
            .ToArray();
        return new StartupInventory(sorted, unreadableSources);
    }

    public static void Open(WindowsTool tool)
    {
        var target = tool switch
        {
            WindowsTool.StartupApps => "ms-settings:startupapps",
            WindowsTool.Storage => "ms-settings:storagesense",
            WindowsTool.WindowsUpdate => "ms-settings:windowsupdate",
            WindowsTool.WindowsSecurity => "ms-settings:windowsdefender",
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };

        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static bool TryReadRunKey(RegistryHive hive, RegistryView view, string source,
        HashSet<StartupEntry> entries)
    {
        try
        {
            using var registry = RegistryKey.OpenBaseKey(hive, view);
            using var run = registry.OpenSubKey(RunKey);
            if (run is null)
                return true;

            foreach (var valueName in run.GetValueNames())
            {
                if (run.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                    is string command && !string.IsNullOrWhiteSpace(command))
                {
                    entries.Add(new StartupEntry(valueName.Length == 0 ? "(Default)" : valueName, source, command));
                }
            }

            return true;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return false;
        }
    }

    private static bool TryReadStartupFolder(Environment.SpecialFolder folder, string source,
        HashSet<StartupEntry> entries)
    {
        try
        {
            // DoNotVerify lets enumeration report denied access instead of hiding an unreadable directory.
            var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (path.Length == 0)
                return false;

            foreach (var file in Directory.EnumerateFiles(path))
            {
                var name = Path.GetFileName(file);
                if (!name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    entries.Add(new StartupEntry(name, source, file));
            }

            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            return false;
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException;
}
