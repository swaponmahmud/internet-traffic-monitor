using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CloudCoreArchiveManager.Engine;
using Microsoft.Win32;

namespace CloudCoreArchiveManager;

public partial class MainWindow
{
    private async void CreateArchive(object sender, RoutedEventArgs e)
    {
        if (_operation is not null)
            return;
        var selected = _location?.IsArchive == false ? SelectedKeys() : [];
        if (selected.Length == 0)
            selected = AskSources("Choose input for the new archive") ?? [];
        if (selected.Length != 0)
            await CreateFromAsync(selected);
    }

    private async Task CreateFromAsync(string[] sources)
    {
        var directory = Path.GetDirectoryName(sources[0]) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var name = sources.Length == 1 ? DisplayName(sources[0]) : "Archive";
        var destination = AskArchiveDestination(Path.Combine(directory, name));
        if (destination is null)
            return;
        IReadOnlyList<string>? rarFiles = null;
        if (!await RunOperationAsync("Creating archive…", async (progress, token) =>
            {
                if (destination.RarOptions is { } options)
                    rarFiles = await _rar.CreateAsync(destination.Path, sources, options, progress, token);
                else
                    await _archive.CreateAsync(destination.Path, sources, destination.Options, progress, token);
            }))
            return;

        var first = rarFiles?.FirstOrDefault(path => !path.EndsWith(".rev", StringComparison.OrdinalIgnoreCase))
            ?? FirstVolume(destination.Path);
        await ShowCreatedAsync(first);
    }

    private async Task ShowCreatedAsync(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        await NavigateAsync(new(folder), force: true);
        var created = FilesGrid.Items.OfType<BrowserItem>().FirstOrDefault(item => SamePath(item.Key, path));
        if (created is not null)
        {
            FilesGrid.SelectedItem = created;
            FilesGrid.ScrollIntoView(created);
        }
        StatusText.Text = $"Created {Path.GetFileName(path)}";
    }

    private static string FirstVolume(string path) => File.Exists(path) ? path : path + ".001";

    private async Task ExtractFromExplorerAsync(string action, string path)
    {
        var archivePath = Path.GetFullPath(path);
        if (action == "--extract")
        {
            if (await NavigateAsync(new(archivePath, "")))
                await AskAndExtractAsync(null);
            return;
        }

        var parent = Path.GetDirectoryName(archivePath) ?? throw new IOException("Choose an archive file.");
        var destination = action == "--extract-here" ? parent : Path.Combine(parent, ArchiveStem(archivePath));
        if (await ExtractToAsync(archivePath, destination, new(), showCompletion: false))
            Close();
    }

    private async void ExtractArchive(object sender, RoutedEventArgs e) => await AskAndExtractAsync(null);
    private async void ExtractSelected(object sender, RoutedEventArgs e)
    {
        var selected = SelectedKeys();
        if (selected.Length > 0)
            await AskAndExtractAsync(selected);
    }

    private async Task AskAndExtractAsync(string[]? entries)
    {
        if (_operation is not null || _location?.IsArchive != true)
            return;
        var path = _location.Path;
        var destination = AskExtraction(Path.Combine(Path.GetDirectoryName(path)!, ArchiveStem(path)), entries);
        if (destination is not null)
            await ExtractToAsync(path, destination.Path, destination.Options, showCompletion: true);
    }

    private async Task<bool> ExtractToAsync(string path, string destination, ArchiveExtractOptions options, bool showCompletion)
    {
        var success = await RunOperationAsync("Extracting archive…", (progress, token) =>
            WithActivePasswordAsync(password => _archive.ExtractAsync(path, destination, new()
            {
                Password = password, Entries = options.Entries,
                PreservePaths = options.PreservePaths, Overwrite = options.Overwrite
            }, progress, token)));
        if (success && showCompletion)
        {
            StatusText.Text = $"Extracted to {destination}";
            if (Confirm($"Extraction finished. Open the destination folder?\n\n{destination}"))
            {
                try { OpenInShell(destination); }
                catch (Exception error) when (IsUserFacing(error)) { ShowError(error); }
            }
        }
        return success;
    }

    private async void TestArchive(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _location?.IsArchive != true)
            return;
        var path = _location.Path;
        if (await RunOperationAsync("Testing integrity…", (progress, token) =>
                WithActivePasswordAsync(password => _archive.TestAsync(path, password, progress, token))))
            ShowMessage("All archive entries passed the integrity check.");
    }

    private async void AddFiles(object sender, RoutedEventArgs e)
    {
        if (_operation is null && IsEditableArchive && AskSources("Choose items to add") is { Length: > 0 } sources)
            await AddToArchiveAsync(sources);
    }

    private async Task AddToArchiveAsync(string[] sources)
    {
        if (!IsEditableArchive)
            return;
        var path = _location!.Path;
        await ModifyCurrentAsync("Adding files…", (password, progress, token) =>
            IsRar(path) ? _rar.AddAsync(path, sources, password, progress, token)
                        : _archive.AddAsync(path, sources, password, progress, token));
    }

    private async void DeleteSelected(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || !IsEditableArchive)
            return;
        var keys = SelectedKeys();
        if (keys.Length == 0 || !Confirm($"Remove {keys.Length:N0} selected items from the archive?"))
            return;
        var path = _location!.Path;
        await ModifyCurrentAsync("Deleting entries…", (password, progress, token) =>
            IsRar(path) ? _rar.DeleteAsync(path, keys, password, progress, token)
                        : _archive.DeleteAsync(path, keys, password, progress, token));
    }

    private async void RenameSelected(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || !IsEditableArchive || FilesGrid.SelectedItems.Count != 1 ||
            FilesGrid.SelectedItem is not BrowserItem entry)
            return;
        var name = AskText("Rename archive entry", "Path inside the archive", entry.Key)?.Trim();
        if (string.IsNullOrEmpty(name) || name == entry.Key)
            return;
        var path = _location!.Path;
        await ModifyCurrentAsync("Renaming entry…", (password, progress, token) =>
            IsRar(path) ? _rar.RenameAsync(path, entry.Key, name, password, progress, token)
                        : _archive.RenameAsync(path, entry.Key, name, password, progress, token));
    }

    private async Task ModifyCurrentAsync(string message, Func<string?, IProgress<ArchiveProgress>, CancellationToken, Task> operation)
    {
        if (await RunOperationAsync(message, (progress, token) =>
                WithActivePasswordAsync(password => operation(password, progress, token))))
            await RefreshAsync();
    }

    private async void ConvertArchive(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _location?.IsArchive != true)
            return;
        var original = _location.Path;
        var destination = AskArchiveDestination(Path.Combine(Path.GetDirectoryName(original)!, ArchiveStem(original) + "-converted"), converting: true);
        if (destination is null)
            return;
        IReadOnlyList<string>? rarFiles = null;
        if (await RunOperationAsync("Converting archive…", (progress, token) => WithActivePasswordAsync(async password =>
        {
            if (destination.RarOptions is { } options)
            {
                using var workspace = new ArchiveService.TemporaryDirectory();
                await _archive.ExtractAsync(original, workspace.Path, new() { Password = password }, progress, token);
                rarFiles = await _rar.CreateAsync(destination.Path, Directory.GetFileSystemEntries(workspace.Path), options, progress, token);
            }
            else
                await _archive.ConvertAsync(original, destination.Path, password, destination.Options, progress, token);
        })))
            await ShowCreatedAsync(rarFiles?.FirstOrDefault(path => !path.EndsWith(".rev", StringComparison.OrdinalIgnoreCase))
                ?? FirstVolume(destination.Path));
    }

    private void ShowArchiveInfo(object sender, RoutedEventArgs e)
    {
        if (_location is null || _contents is not { } contents)
            return;
        var files = contents.Entries.Where(entry => !entry.IsDirectory).ToArray();
        var size = files.Sum(entry => (decimal)entry.Size);
        var summary = $"Format: {contents.Format}\nFiles: {files.Length:N0}\nFolders: {contents.Entries.Count - files.Length:N0}\n" +
            $"Uncompressed size: {size:N0} bytes\nArchive size: {FormatSize(contents.PhysicalSize)}\n" +
            $"Volumes: {contents.VolumeCount:N0}\nEncrypted files: {files.Count(entry => entry.IsEncrypted):N0}\n" +
            $"Solid archive: {(contents.IsSolid ? "Yes" : "No")}";
        ShowTextWindow("Archive information", $"{_location.Path}\n\n{summary}" +
            (string.IsNullOrEmpty(contents.Comment) ? "" : $"\n\nComment\n{contents.Comment}"), 570, 460);
    }

    private async void ShowHash(object sender, RoutedEventArgs e)
    {
        if (_operation is not null)
            return;
        var path = _location?.IsArchive == true ? _location.Path : (FilesGrid.SelectedItem as BrowserItem)?.Key;
        if (path is null || !File.Exists(path))
        {
            var picker = new OpenFileDialog { Title = "Choose a file to hash" };
            if (picker.ShowDialog(this) != true)
                return;
            path = picker.FileName;
        }
        string? digest = null;
        if (await RunOperationAsync("Calculating SHA-256…", async (_, token) =>
            {
                await using var file = File.OpenRead(path);
                digest = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
            }))
            ShowTextWindow("SHA-256 checksum", $"{path}\n\n{digest}", 620, 245);
    }

    private async Task PreviewAsync(BrowserItem item)
    {
        const long previewLimit = 8 * 1024 * 1024;
        if (item.Size > previewLimit)
        {
            ShowMessage("Preview is available for entries up to 8 MiB. Extract this entry to open it.");
            return;
        }

        var extension = Path.GetExtension(item.Key).ToLowerInvariant();
        var isImage = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp";
        var path = _location!.Path;
        try
        {
            using var workspace = new ArchiveService.TemporaryDirectory();
            if (!await RunOperationAsync("Preparing preview…", (progress, token) =>
                    WithActivePasswordAsync(password => _archive.ExtractAsync(path, workspace.Path,
                        new() { Entries = [item.Key], PreservePaths = false, Password = password }, progress, token))))
                return;

            var file = Directory.EnumerateFiles(workspace.Path).Single();
            if (new FileInfo(file).Length > previewLimit)
            {
                ShowMessage("Preview is available for entries up to 8 MiB. Extract this entry to open it.");
                return;
            }
            if (isImage)
            {
                var bitmap = new BitmapImage();
                using var stream = File.OpenRead(file);
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 1280;
                bitmap.EndInit();
                var image = new Image { Source = bitmap, Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(14) };
                new Window { Title = item.Name, Owner = this, Content = image, Width = 720, Height = 550,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false }.ShowDialog();
                return;
            }

            using var reader = new StreamReader(file, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[100_001];
            var read = await reader.ReadBlockAsync(buffer);
            var excerpt = buffer.AsSpan(0, Math.Min(read, 100_000));
            if (excerpt.IndexOf('\0') >= 0 || excerpt.Count('\uFFFD') > 2 ||
                excerpt.IndexOfAnyInRange('\u0001', '\u0008') >= 0)
                ShowMessage("This entry has no built-in preview. Extract it to open it.");
            else
                ShowTextWindow(item.Name, new string(excerpt) + (read > 100_000 ? "\n\n[Preview truncated]" : ""), 740, 520);
        }
        catch (Exception error) when (IsUserFacing(error) || error is FormatException or InvalidOperationException)
        {
            ShowError(error);
        }
    }

    private async void RunRarTool(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || !_rar.IsAvailable || ((MenuItem)sender).Tag is not string action)
            return;
        var archive = _location?.IsArchive == true && IsRar(_location.Path)
            ? _location.Path : null;
        if (archive is null || action == "Reconstruct")
        {
            var select = new OpenFileDialog
            {
                Title = "Select a RAR archive or volume",
                Filter = action == "Reconstruct" ? "RAR and recovery volumes|*.rar;*.rev;*.r00|All files|*.*" : "RAR archives|*.rar|All files|*.*"
            };
            if (select.ShowDialog(this) != true)
                return;
            archive = select.FileName;
        }
        var path = archive;
        var current = _location?.IsArchive == true && SamePath(path, _location.Path);
        if (action is "Repair" or "Volumes" or "Reconstruct")
        {
            var select = new OpenFolderDialog { Title = "Choose a folder for the new files" };
            if (select.ShowDialog(this) != true)
                return;
            var destination = select.FolderName;
            int? count = null;
            if (action == "Volumes" && (AskText("Create recovery volumes", "Number of recovery volumes", "1") is not { } input ||
                    !TryOptionalNumber(input, 1, 65_534, "Volume count", out count) || count is null))
                return;
            IReadOnlyList<string> outputs = [];
            var password = current ? _archivePassword : null;
            if (await RunOperationAsync("Processing RAR archive…", async (progress, token) =>
                outputs = action switch
                {
                    "Repair" => await WithPasswordAsync(value => _rar.RepairAsync(path, destination, value, progress, token), password,
                        value => { if (current) _archivePassword = value; }),
                    "Volumes" => await _rar.CreateRecoveryVolumesAsync(path, destination, count!.Value, progress, token),
                    _ => await _rar.ReconstructVolumesAsync(path, destination, progress, token)
                }))
                ShowTextWindow("RAR output", string.Join(Environment.NewLine, outputs), 620, 310);
            return;
        }

        var percent = 0;
        string? comment = null;
        if (action == "Record")
        {
            if (AskText("Add a recovery record", "Recovery record percentage", "3") is not { } input ||
                !TryOptionalNumber(input, 1, 1000, "Recovery record", out var parsed) || parsed is null)
                return;
            percent = parsed.Value;
        }
        if (action == "Comment" && (comment = AskText("Set RAR archive comment", "Comment",
                current ? _contents?.Comment ?? "" : "", multiline: true)) is null)
            return;
        if (action == "Lock" && !Confirm("Lock this RAR archive against editing?"))
            return;

        if (await RunOperationAsync("Updating RAR archive…", async (progress, token) =>
            await WithPasswordAsync(async password =>
            {
                var work = action switch
                {
                    "Record" => _rar.AddRecoveryRecordAsync(path, percent, password, progress, token),
                    "Comment" => _rar.SetCommentAsync(path, comment!, password, progress, token),
                    _ => _rar.LockAsync(path, password, progress, token)
                };
                await work;
                return true;
            }, current ? _archivePassword : null, value => { if (current) _archivePassword = value; })))
        {
            if (current)
                await RefreshAsync();
            ShowMessage("The RAR archive was updated.");
        }
    }

    private async Task WithActivePasswordAsync(Func<string?, Task> action)
    {
        await WithPasswordAsync(async password =>
        {
            await action(password);
            return true;
        }, _archivePassword, password => _archivePassword = password);
    }

    private async Task<T> WithPasswordAsync<T>(Func<string?, Task<T>> action, string? initialPassword, Action<string?> remember)
    {
        var password = initialPassword;
        while (true)
        {
            try
            {
                var result = await action(password);
                remember(password);
                return result;
            }
            catch (ArchiveException error) when (error.PasswordRequired)
            {
                if (password is not null)
                    ShowMessage("The archive did not accept that password.", MessageBoxImage.Warning);
                password = AskPassword() ?? throw new OperationCanceledException();
            }
        }
    }

    private async Task<bool> RunOperationAsync(string title, Func<IProgress<ArchiveProgress>, CancellationToken, Task> action)
    {
        if (_operation is not null)
            return false;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        OperationProgress.IsIndeterminate = true;
        OperationProgress.Visibility = CancelButton.Visibility = Visibility.Visible;
        StatusText.Text = title;
        UpdateActions();
        var progress = new Progress<ArchiveProgress>(value =>
        {
            if (_operation != operation)
                return;
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Value = value.Percent;
            StatusText.Text = value.Message;
        });
        var cancelled = false;
        try
        {
            await action(progress, operation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            return false;
        }
        catch (Exception error) when (IsUserFacing(error))
        {
            ShowError(error);
            return false;
        }
        finally
        {
            _operation = null;
            OperationProgress.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            UpdateActions();
            UpdateStatus();
            if (cancelled)
                StatusText.Text = "Operation cancelled";
        }
    }

    private void ShowTextWindow(string title, string content, double width, double height)
    {
        var output = new TextBox
        {
            Text = content, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(14),
            VerticalContentAlignment = VerticalAlignment.Top
        };
        new Window { Title = title, Owner = this, Width = width, Height = height,
            Content = output, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog();
    }

    private string[] SelectedKeys() => FilesGrid.SelectedItems.Cast<BrowserItem>().Select(item => item.Key).ToArray();

    private void ShowError(Exception error) => ShowMessage(error.Message, MessageBoxImage.Error);

    private void ShowMessage(string message, MessageBoxImage image = MessageBoxImage.Information) =>
        MessageBox.Show(this, message, Title, MessageBoxButton.OK, image);

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static bool IsUserFacing(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or Win32Exception or System.Security.SecurityException;
}
