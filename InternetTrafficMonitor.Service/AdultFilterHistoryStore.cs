using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using InternetTrafficMonitor.Core;
using Microsoft.Win32;

internal static class AdultFilterHistoryStore
{
    private const string ParentPath = @"SOFTWARE\CloudCoreSoft\InternetTrafficMonitor";
    private const string SubKey = "AdultFilterHistory";
    private const string ValueName = "BlockedDomains";

    public static WebsiteBlockHistory? Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ParentPath + "\\" + SubKey);
        return key?.GetValue(ValueName) is byte[] data ? JsonSerializer.Deserialize<WebsiteBlockHistory>(data) : null;
    }

    public static void Save(WebsiteBlockHistory? history)
    {
        if (history is null)
        {
            using var previous = Registry.LocalMachine.OpenSubKey(ParentPath + "\\" + SubKey, writable: true);
            previous?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        using var parent = Registry.LocalMachine.OpenSubKey(ParentPath, writable: true)
            ?? throw new IOException("The website filter settings key is unavailable.");
        var acl = new RegistrySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            RegistryRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            RegistryRights.FullControl, AccessControlType.Allow));
        using var key = parent.CreateSubKey(SubKey, RegistryKeyPermissionCheck.ReadWriteSubTree, acl)
            ?? throw new IOException("The private website filter history key is unavailable.");
        key.SetValue(ValueName, JsonSerializer.SerializeToUtf8Bytes(history), RegistryValueKind.Binary);
    }
}
