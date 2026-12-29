using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CloudCoreArchiveManager.Engine;
using CloudCoreArchiveManager.Updates;
using Microsoft.Win32;

namespace CloudCoreArchiveManager;

public partial class MainWindow : Window
{
    private const string ProductName = "CloudCore Archive Manager";
    private static readonly string[] ArchiveExtensions =
    [
        ".7z", ".zip", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".xz", ".txz",
        ".iso", ".cab", ".wim", ".arj", ".lzh", ".lzma", ".cpio", ".rpm", ".deb",
        ".jar", ".001", ".z", ".zst", ".dmg", ".msi", ".vhd", ".vhdx"
    ];

    private static readonly string ArchiveFilter =
        "Archives|" + string.Join(";", ArchiveExtensions.Select(extension => "*" + extension).Append("*.exe")) + "|All files|*.*";
    private static readonly string BookmarksFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CloudCoreSoft", "CloudCore Archive Manager", "bookmarks.json");

    private readonly ArchiveService _archive = new();
    private readonly RarTools _rar = new();
    private readonly ObservableCollection<LocationLink> _bookmarks = [];
    private readonly List<BrowserLocation> _history = [];
    private BrowserLocation? _location;
    private ArchiveContents? _contents;
    private string? _archivePassword;
    private IReadOnlyList<BrowserItem> _folderItems = [];
    private CancellationTokenSource? _operation;
    private int _historyIndex = -1;

    public MainWindow(string[] arguments)
    {
        InitializeComponent();
        Locations.ItemsSource = GetLocations().DistinctBy(link => link.Path, StringComparer.OrdinalIgnoreCase);
        Bookmarks.ItemsSource = RemoveBookmarks.ItemsSource = _bookmarks;
        LoadBookmarks();
        UpdateActions();
        Loaded += async (_, _) => await StartAsync(arguments);
        Closing += KeepOpenWhileWorking;
    }

    private static IEnumerable<LocationLink> GetLocations()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return new("Home", home);
        yield return new("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        yield return new("Downloads", Path.Combine(home, "Downloads"));
        yield return new("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable))
            yield return new(drive.Name, drive.Name);
    }

    private async Task StartAsync(string[] arguments)
    {
        try
        {
            switch (arguments)
            {
                case [var action, var archivePath] when action is "--extract" or "--extract-here" or "--extract-to-folder":
                    await ExtractFromExplorerAsync(action, archivePath);
                    break;
                case ["--add", .. var sources] when sources.Length > 0:
                    await CreateFromAsync(sources.Select(source => Path.GetFullPath(source)).ToArray());
                    break;
                case [var path] when File.Exists(path) || Directory.Exists(path):
                    await OpenPathAsync(path);
                    break;
                default:
                    await NavigateAsync(new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
                    break;
            }
        }
        catch (Exception error) when (IsUserFacing(error))
        {
            ShowError(error);
        }
    }

    private async Task<bool> NavigateAsync(BrowserLocation target, bool addToHistory = true, bool force = false)
    {
        if (_operation is not null)
            return false;

        if (target.IsArchive)
        {
            var reuse = _location?.IsArchive == true && SamePath(_location.Path, target.Path);
            if (!reuse || force)
            {
                var password = reuse ? _archivePassword : null;
                ArchiveContents? archiveContents = null;
                var success = await RunOperationAsync("Reading archive…", async (_, token) =>
                    archiveContents = await WithPasswordAsync(
                        value => _archive.ListAsync(target.Path, value, token), password, value => password = value));
                if (!success)
                    return false;

                _contents = archiveContents;
                _archivePassword = password;
            }
        }
        else
        {
            IReadOnlyList<BrowserItem>? items = null;
            if (!await RunOperationAsync("Reading folder…", async (_, token) =>
                    items = await Task.Run(() => ReadFolder(target.Path, token), token)))
                return false;
            _folderItems = items!;
            _contents = null;
            _archivePassword = null;
        }

        _location = target;
        if (addToHistory && (_historyIndex < 0 || _history[_historyIndex] != target))
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(target);
            _historyIndex = _history.Count - 1;
        }
        if (addToHistory)
            SearchBox.Clear();
        UpdateView();
        return true;
    }

    private static BrowserItem[] ReadFolder(string directory, CancellationToken token)
    {
        var entries = new List<BrowserItem>();
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
            entries.Add(new(entry.Name, entry.FullName, isDirectory, isDirectory ? "Folder" : FileKind(entry.Name),
                isDirectory ? null : ((FileInfo)entry).Length, null, entry.LastWriteTime, null));
        }
        return SortItems(entries);
    }

    private void UpdateView()
    {
        if (_location is null)
            return;

        var prefix = _location.Prefix;
        PathBox.Text = prefix is { Length: > 0 } ? $"{_location.Path} | {prefix.TrimEnd('/')}" : _location.Path;
        Title = _location.IsArchive ? $"{ProductName} · {DisplayName(_location.Path)}" : ProductName;
        ViewDescription.Text = _location.IsArchive ? $"{_contents?.Format} archive" : "Folder";
        PackedColumn.Visibility = CrcColumn.Visibility = _location.IsArchive ? Visibility.Visible : Visibility.Collapsed;
        UpdateRows();
        UpdateActions();
    }

    private void UpdateRows()
    {
        if (_location is null)
            return;

        var search = SearchBox.Text.Trim();
        IReadOnlyList<BrowserItem> items = _location.IsArchive
            ? ArchiveRows(_location.Prefix!, search)
            : _folderItems.Where(item => item.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        FilesGrid.ItemsSource = items;
        EmptyState.Text = search.Length == 0 ? "This folder is empty" : "No items match the filter";
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private BrowserItem[] ArchiveRows(string prefix, string search)
    {
        var rows = new Dictionary<string, BrowserItem>(StringComparer.Ordinal);
        foreach (var entry in _contents!.Entries)
        {
            var key = entry.Path.Replace('\\', '/').TrimEnd('/');
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || key.Length <= prefix.Length)
                continue;
            var relative = key[prefix.Length..];
            if (search.Length != 0 && !relative.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                continue;

            var branch = relative.IndexOf('/');
            if (branch >= 0 && search.Length == 0)
            {
                var name = relative[..branch];
                rows.TryAdd(prefix + name, new(name, prefix + name, true, "Folder", null, null, null, null));
                continue;
            }

            rows[key] = new(relative, key, entry.IsDirectory, entry.IsDirectory ? "Folder" : FileKind(key),
                entry.IsDirectory ? null : entry.Size, entry.PackedSize, entry.Modified, entry.Crc);
        }
        return SortItems(rows.Values);
    }

    private static BrowserItem[] SortItems(IEnumerable<BrowserItem> items) => items
        .OrderByDescending(item => item.IsFolder)
        .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    private async Task OpenPathAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
            await NavigateAsync(new(path));
        else if (File.Exists(path))
            await NavigateAsync(new(path, ""));
        else
            ShowMessage("The folder or archive could not be found.", MessageBoxImage.Warning);
    }

    private async void OnPathEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        try
        {
            var input = PathBox.Text.Trim();
            if (!string.IsNullOrEmpty(input) && input != (_location?.Prefix is { Length: > 0 } prefix
                    ? $"{_location.Path} | {prefix.TrimEnd('/')}" : _location?.Path))
                await OpenPathAsync(Environment.ExpandEnvironmentVariables(input.Trim('"')));
        }
        catch (Exception error) when (IsUserFacing(error))
        {
            ShowError(error);
        }
    }

    private async void OpenArchive(object sender, RoutedEventArgs e)
    {
        if (_operation is not null)
            return;
        var picker = new OpenFileDialog { Title = "Open archive", Filter = ArchiveFilter };
        if (picker.ShowDialog(this) == true)
            await NavigateAsync(new(picker.FileName, ""));
    }

    private async void OpenLocation(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LocationLink link)
            await NavigateAsync(new(link.Path));
    }

    private async void GoUp(object sender, RoutedEventArgs e) => await UpAsync();

    private async Task UpAsync()
    {
        if (_location is not { } location)
            return;
        if (location.Prefix is { Length: > 0 } prefix)
        {
            var separator = prefix.TrimEnd('/').LastIndexOf('/');
            await NavigateAsync(location with { Prefix = prefix[..(separator + 1)] });
        }
        else if (Path.GetDirectoryName(location.Path) is { } parent)
            await NavigateAsync(new(parent));
    }

    private async void GoBack(object sender, RoutedEventArgs e) => await GoHistoryAsync(-1);
    private async void GoForward(object sender, RoutedEventArgs e) => await GoHistoryAsync(1);

    private async Task GoHistoryAsync(int direction)
    {
        var index = _historyIndex + direction;
        if (index >= 0 && index < _history.Count && await NavigateAsync(_history[index], addToHistory: false))
        {
            _historyIndex = index;
            UpdateActions();
        }
    }

    private async void RefreshView(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_location is not null)
            await NavigateAsync(_location, addToHistory: false, force: true);
    }

    private void UpdateActions()
    {
        var ready = _operation is null;
        var inArchive = _location?.IsArchive == true;
        var editable = IsEditableArchive;
        NewCommand.IsEnabled = OpenCommand.IsEnabled = ready;
        BackButton.IsEnabled = BackMenu.IsEnabled = ready && _historyIndex > 0;
        ForwardButton.IsEnabled = ForwardMenu.IsEnabled = ready && _historyIndex + 1 < _history.Count;
        UpButton.IsEnabled = UpMenu.IsEnabled = ready && _location is { } location &&
            (location.Prefix is { Length: > 0 } || Path.GetDirectoryName(location.Path) is not null);
        ExtractButton.IsEnabled = ExtractMenu.IsEnabled = VerifyButton.IsEnabled = VerifyMenu.IsEnabled = ready && inArchive;
        AddButton.IsEnabled = AddMenu.IsEnabled = ready && editable;
        InfoMenu.IsEnabled = ConvertMenu.IsEnabled = ready && inArchive;
        RarMenu.IsEnabled = ready && _rar.IsAvailable;
        RarMenu.ToolTip = _rar.IsAvailable ? null : "Requires a supported, separately installed WinRAR.";
        UpdateSelectionActions();
    }

    private void UpdateSelectionActions()
    {
        if (FilesGrid is null)
            return;
        var ready = _operation is null;
        var selected = FilesGrid.SelectedItems.Count;
        InspectCommand.IsEnabled = InspectMenu.IsEnabled = ready && selected == 1;
        ExtractSelectedMenu.IsEnabled = ready && _location?.IsArchive == true && selected > 0;
        RenameMenu.IsEnabled = ready && IsEditableArchive && selected == 1;
        DeleteMenu.IsEnabled = ready && IsEditableArchive && selected > 0;
    }

    private bool IsEditableArchive => _location?.IsArchive == true && (_contents?.VolumeCount ?? 1) <= 1 &&
        (Path.GetExtension(_location.Path).ToLowerInvariant() is ".7z" or ".zip" or ".tar" ||
         _rar.IsAvailable && IsRar(_location.Path));

    private static bool IsRar(string path) => Path.GetExtension(path).Equals(".rar", StringComparison.OrdinalIgnoreCase);

    private void UpdateStatus()
    {
        if (_operation is not null || FilesGrid is null || StatusText is null)
            return;
        var count = FilesGrid.Items.Count;
        var selected = FilesGrid.SelectedItems.Count;
        StatusText.Text = selected == 0 ? $"{count:N0} items" : $"{selected:N0} selected  ·  {count:N0} items";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => UpdateRows();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
        UpdateSelectionActions();
    }

    private async void OpenRow(object sender, MouseButtonEventArgs e)
    {
        for (var target = e.OriginalSource as DependencyObject; target is Visual; target = VisualTreeHelper.GetParent(target))
        {
            if (target is DataGridRow { Item: BrowserItem item })
            {
                await OpenItemAsync(item);
                return;
            }
        }
    }

    private async void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is BrowserItem item)
            await OpenItemAsync(item);
    }

    private async Task OpenItemAsync(BrowserItem item)
    {
        if (_operation is not null || _location is null)
            return;
        if (item.IsFolder)
        {
            await NavigateAsync(_location.IsArchive ? _location with { Prefix = item.Key + "/" } : new(item.Key));
            return;
        }

        if (_location.IsArchive)
        {
            await PreviewAsync(item);
            return;
        }

        if (LooksLikeArchive(item.Key))
            await OpenPathAsync(item.Key);
        else
        {
            try { OpenInShell(item.Key); }
            catch (Exception error) when (IsUserFacing(error)) { ShowError(error); }
        }
    }

    private void LoadBookmarks()
    {
        try
        {
            if (!File.Exists(BookmarksFile))
                return;
            foreach (var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(BookmarksFile)) ?? [])
                if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                    _bookmarks.Add(new(DisplayName(path), path));
        }
        catch (Exception error) when (IsUserFacing(error) || error is JsonException)
        {
            Debug.WriteLine(error.Message);
        }
    }

    private void BookmarkLocation(object sender, RoutedEventArgs e)
    {
        if (_location is null)
            return;
        var path = _location.IsArchive ? Path.GetDirectoryName(_location.Path)! : _location.Path;
        if (_bookmarks.Any(link => SamePath(link.Path, path)))
            return;
        _bookmarks.Add(new(DisplayName(path), path));
        SaveBookmarks();
    }

    private void RemoveBookmark(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is LocationLink link && _bookmarks.Remove(link))
            SaveBookmarks();
    }

    private void SaveBookmarks()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BookmarksFile)!);
            var pending = BookmarksFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(pending, JsonSerializer.Serialize(_bookmarks.Select(link => link.Path)));
                File.Move(pending, BookmarksFile, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
        }
        catch (Exception error) when (IsUserFacing(error))
        {
            ShowError(error);
        }
    }

    private void PrepareRowMenu(object sender, RoutedEventArgs e)
    {
        var selected = FilesGrid.SelectedItems.Cast<BrowserItem>().ToArray();
        RowOpen.IsEnabled = _operation is null && selected.Length == 1;
        RowExtract.IsEnabled = _operation is null && _location?.IsArchive == true && selected.Length > 0;
        RowRename.IsEnabled = _operation is null && IsEditableArchive && selected.Length == 1;
        RowDelete.IsEnabled = _operation is null && IsEditableArchive && selected.Length > 0;
    }

    private void CopySelectedPath(object sender, RoutedEventArgs e)
    {
        if (FilesGrid.SelectedItem is not BrowserItem item)
            return;
        try
        {
            Clipboard.SetText(_location?.IsArchive == true ? $"{_location.Path} | {item.Key}" : item.Key);
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            ShowError(error);
        }
    }

    private void ShowAbout(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void OpenFileAssociations(object sender, RoutedEventArgs e) =>
        new FileAssociationsWindow { Owner = this }.ShowDialog();

    private async void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        UpdatesMenu.IsEnabled = false;
        try { await ReleaseUpdates.CheckManuallyAsync(this); }
        finally { UpdatesMenu.IsEnabled = true; }
    }

    private void ExitApp(object sender, RoutedEventArgs e) => Close();

    private void FocusFilter(object sender, RoutedEventArgs e) => FocusFilter();

    private void FocusFilter()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (Keyboard.Modifiers, key)
        {
            case (ModifierKeys.Control, Key.O): OpenArchive(this, e); break;
            case (ModifierKeys.Control, Key.N): CreateArchive(this, e); break;
            case (ModifierKeys.Control, Key.E): ExtractArchive(this, e); break;
            case (ModifierKeys.Control, Key.T): TestArchive(this, e); break;
            case (ModifierKeys.Control, Key.F): FocusFilter(); break;
            case (ModifierKeys.Control, Key.L): PathBox.Focus(); PathBox.SelectAll(); break;
            case (ModifierKeys.Alt, Key.Left): await GoHistoryAsync(-1); break;
            case (ModifierKeys.Alt, Key.Right): await GoHistoryAsync(1); break;
            case (ModifierKeys.Alt, Key.Up): await UpAsync(); break;
            case (ModifierKeys.None, Key.F5): await RefreshAsync(); break;
            case (ModifierKeys.None, Key.Escape) when _operation is not null: _operation.Cancel(); break;
            case (ModifierKeys.None, Key.Enter) when FilesGrid.IsKeyboardFocusWithin: OpenSelected(this, e); break;
            case (ModifierKeys.None, Key.F2) when FilesGrid.IsKeyboardFocusWithin: RenameSelected(this, e); break;
            case (ModifierKeys.None, Key.Delete) when FilesGrid.IsKeyboardFocusWithin: DeleteSelected(this, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _operation is null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_operation is not null || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            return;
        e.Handled = true;
        if (paths is [var single] && LooksLikeArchive(single))
            await OpenPathAsync(single);
        else if (IsEditableArchive && Confirm("Add the dropped items to the open archive?"))
            await AddToArchiveAsync(paths);
        else
            await CreateFromAsync(paths);
    }

    private void KeepOpenWhileWorking(object? sender, CancelEventArgs e)
    {
        if (_operation is null)
            return;
        _operation.Cancel();
        e.Cancel = true;
    }

    private void CancelOperation(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private static string ArchiveStem(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(path);
        if (extension == ".001" && HasArchiveExtension(name))
        {
            extension = Path.GetExtension(name).ToLowerInvariant();
            name = Path.GetFileNameWithoutExtension(name);
        }
        if (extension is ".gz" or ".bz2" or ".xz" or ".zst" && name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);
        if (extension == ".rar")
        {
            var volume = name.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
            if (volume > 0 && name.Length > volume + 5 && name[(volume + 5)..].All(char.IsAsciiDigit))
                name = name[..volume];
        }
        return string.IsNullOrWhiteSpace(name) ? "Extracted files" : name;
    }

    private static bool LooksLikeArchive(string path) => File.Exists(path) && HasArchiveExtension(path);

    private static bool HasArchiveExtension(string path) =>
        ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string DisplayName(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;
    private static bool SamePath(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static string FileKind(string path) => Path.GetExtension(path) is { Length: > 1 } extension ? extension[1..].ToUpperInvariant() : "File";
    private static void OpenInShell(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    private sealed record BrowserLocation(string Path, string? Prefix = null)
    {
        public bool IsArchive => Prefix is not null;
    }

    private sealed record LocationLink(string Name, string Path);

    private sealed record BrowserItem(string Name, string Key, bool IsFolder, string Kind, long? Size, long? PackedSize,
        DateTime? Modified, string? Crc)
    {
        public bool IsArchiveFile => !IsFolder && HasArchiveExtension(Key);
        public string SizeText => FormatSize(Size);
        public string PackedText => FormatSize(PackedSize);
        public string ModifiedText => Modified?.ToString("g") ?? "";
    }

    private static string FormatSize(long? bytes)
    {
        if (bytes is null)
            return "";
        double amount = bytes.Value;
        var units = new[] { "B", "KiB", "MiB", "GiB", "TiB" };
        var unit = 0;
        while (amount >= 1024 && unit < units.Length - 1)
        {
            amount /= 1024;
            unit++;
        }
        return $"{amount:0.##} {units[unit]}";
    }
}
