using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudCoreSipClient.Engine;

namespace CloudCoreSipClient;

internal sealed record AccountSettings(
    string Server, string Username, string? AuthUsername, SipTransport Transport, string? ProtectedPassword);

internal static class AccountSettingsStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CloudCoreSoft", "CloudCore SIP Client", "account.json");

    internal static AccountSettings? Load()
    {
        if (!File.Exists(FilePath))
            return null;

        using var file = File.OpenRead(FilePath);
        var settings = JsonSerializer.Deserialize<AccountSettings>(file);
        if (settings is null || !Enum.IsDefined(settings.Transport))
            throw new InvalidDataException("Invalid SIP account settings.");

        return settings;
    }

    internal static string UnprotectPassword(string protectedPassword)
    {
        var clearBytes = ProtectedData.Unprotect(
            Convert.FromBase64String(protectedPassword), null, DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(clearBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
        }
    }

    internal static void Save(SipAccount account, bool rememberPassword)
    {
        var settings = new AccountSettings(account.Server, account.Username, account.AuthUsername, account.Transport,
            rememberPassword ? ProtectPassword(account.Password) : null);
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"account-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(file, settings);

            File.Move(temporaryPath, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static string ProtectPassword(string password)
    {
        var clearBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(clearBytes, null, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
        }
    }
}
