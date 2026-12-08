using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace CloudCoreArchiveManager.Updates;

internal static class ReleaseUpdates
{
    private const string ProductName = "CloudCore Archive Manager";
    private static readonly Version InstalledVersion = Version.Parse(typeof(ReleaseUpdates).Assembly.GetName().Version!.ToString(3));
    private static readonly HttpClient Client = GitHubReleaseFeed.CreateClient(InstalledVersion);
    private static readonly TimeSpan BackgroundInterval = TimeSpan.FromHours(4);
    private static readonly string StateDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudCoreSoft", ProductName);
    private static int _checkingManually;

    internal static async Task CheckManuallyAsync(Window owner)
    {
        if (Interlocked.Exchange(ref _checkingManually, 1) != 0)
            return;

        var previousCursor = owner.Cursor;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        void CancelOnClose(object? sender, EventArgs args) => cancellation.Cancel();
        owner.Closed += CancelOnClose;
        try
        {
            owner.Cursor = Cursors.Wait;
            var release = await GitHubReleaseFeed.GetNewestAsync(Client, InstalledVersion, cancellation.Token);
            owner.Cursor = previousCursor;
            if (!owner.IsLoaded)
                return;
            if (release is null)
            {
                MessageBox.Show(owner, $"Installed version {InstalledVersion}. No newer published version was found.",
                    ProductName, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show(owner, $"Version {release.Version} is available. Open its GitHub release page?",
                ProductName, MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
            if (result == MessageBoxResult.Yes)
                OpenReleasePage(release.Page);
        }
        catch (Exception error) when (IsCheckFailure(error) || error is Win32Exception)
        {
            Debug.WriteLine(error.Message);
            owner.Cursor = previousCursor;
            if (owner.IsLoaded)
                MessageBox.Show(owner, ManualErrorMessage(error), ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            owner.Closed -= CancelOnClose;
            owner.Cursor = previousCursor;
            Volatile.Write(ref _checkingManually, 0);
        }
    }

    internal static async Task CheckInBackgroundAsync()
    {
        try
        {
            Directory.CreateDirectory(StateDirectory);
            using var stateLock = new FileStream(Path.Combine(StateDirectory, "update-check.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var path = Path.Combine(StateDirectory, "update-check.json");
            var state = ReadState(path);
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - state.LastChecked;
            if (elapsed >= TimeSpan.Zero && elapsed < BackgroundInterval)
                return;

            state = state with { LastChecked = now };
            WriteState(path, state);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var release = await GitHubReleaseFeed.GetNewestAsync(Client, InstalledVersion, cancellation.Token);
            if (release is null || Version.TryParse(state.LastNotified, out var alreadyNotified) && alreadyNotified >= release.Version)
                return;

            if (await WindowsUpdateNotification.ShowAsync(ProductName, release))
                WriteState(path, state with { LastNotified = release.Version.ToString() });
        }
        catch (Exception error) when (IsCheckFailure(error) || error is Win32Exception)
        {
            Debug.WriteLine(error.Message);
        }
    }

    internal static void OpenReleasePage(Uri page) =>
        Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    private static CheckState ReadState(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return file.Length <= 4096 ? JsonSerializer.Deserialize<CheckState>(file) ?? new() : new();
        }
        catch (Exception error) when (error is FileNotFoundException or JsonException)
        {
            return new CheckState();
        }
    }

    private static void WriteState(string path, CheckState state)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var file = File.Create(temporary))
                JsonSerializer.Serialize(file, state);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool IsCheckFailure(Exception error) =>
        error is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or JsonException;

    private static string ManualErrorMessage(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden } =>
            "GitHub is limiting public update requests. Try again later.",
        InvalidDataException => error.Message,
        Win32Exception => "Windows could not open the GitHub release page in your browser.",
        _ => "Unable to check for updates. Check your internet connection and try again."
    };

    private sealed record CheckState(DateTimeOffset LastChecked = default, string? LastNotified = null);
}
