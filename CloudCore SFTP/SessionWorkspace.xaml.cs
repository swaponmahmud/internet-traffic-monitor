using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace CloudCoreSftp;

public partial class SessionWorkspace : UserControl
{
    private const string DragFormat = "CloudCoreSftp.FileSelection";
    private readonly ObservableCollection<TransferRow> queue = [];
    private CancellationTokenSource? transfer;
    private RemoteSession? session;
    private string localDirectory = "";
    private string remoteDirectory = "";
    private bool busy;
    private bool remotePane;
    private Point? dragStart;
    private DataGrid? dragSource;

    public static readonly DependencyProperty TabTitleProperty = DependencyProperty.Register(
        nameof(TabTitle), typeof(string), typeof(SessionWorkspace), new PropertyMetadata("New connection"));
    public static readonly DependencyProperty TabDescriptionProperty = DependencyProperty.Register(
        nameof(TabDescription), typeof(string), typeof(SessionWorkspace), new PropertyMetadata("New connection"));
    public static readonly DependencyProperty CanCloseProperty = DependencyProperty.Register(
        nameof(CanClose), typeof(bool), typeof(SessionWorkspace), new PropertyMetadata(true));
    public static readonly DependencyProperty IsConnectedProperty = DependencyProperty.Register(
        nameof(IsConnected), typeof(bool), typeof(SessionWorkspace), new PropertyMetadata(false));

    public string TabTitle
    {
        get => (string)GetValue(TabTitleProperty);
        private set => SetValue(TabTitleProperty, value);
    }

    public string TabDescription
    {
        get => (string)GetValue(TabDescriptionProperty);
        private set => SetValue(TabDescriptionProperty, value);
    }

    public bool CanClose
    {
        get => (bool)GetValue(CanCloseProperty);
        private set => SetValue(CanCloseProperty, value);
    }

    public bool IsConnected
    {
        get => (bool)GetValue(IsConnectedProperty);
        private set => SetValue(IsConnectedProperty, value);
    }

    private Window? OwnerWindow => Window.GetWindow(this);

    internal SessionWorkspace(bool openSiteManager)
    {
        InitializeComponent();
        TransferQueue.ItemsSource = queue;
        async void InitializeWorkspace(object sender, RoutedEventArgs e)
        {
            Loaded -= InitializeWorkspace;
            string start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await LoadLocal(start);
            if (openSiteManager && IsLoaded)
                await ChangeConnection();
        }
        Loaded += InitializeWorkspace;
        UpdateControls();
    }

    private async void ConnectOrDisconnect(object sender, RoutedEventArgs e) => await ChangeConnection();

    private async Task ChangeConnection()
    {
        if (session is not null)
        {
            await Run("Disconnecting…", () =>
            {
                ClearSession();
                StatusText.Text = "Disconnected.";
                return Task.CompletedTask;
            });
            return;
        }

        var dialog = new ConnectionWindow { Owner = OwnerWindow };
        if (dialog.ShowDialog() != true)
            return;

        var profile = dialog.LoginProfile;
        string protocol = ProtocolCatalog.Label(profile.Protocol);
        var site = dialog.SiteToRemember;
        string secret = dialog.TakeSecret();
        string token = dialog.TakeSessionToken();

        await Run($"Connecting to {profile.Host}…", async () =>
        {
            var connected = await Task.Run(() => ProtocolCatalog.Connect(profile, secret, token));
            session = connected;
            IsConnected = true;
            string endpoint = profile.Protocol is ConnectionProtocol.WebDav or ConnectionProtocol.AmazonS3
                ? profile.Host : $"{profile.Host} · port {profile.Port}";
            ServerText.Text = $"{protocol}  ·  {endpoint}";
            TabTitle = string.IsNullOrWhiteSpace(profile.Name) ? profile.Host : profile.Name;
            TabDescription = $"Connected · {protocol} · {endpoint}";
            RemoteHeading.Text = profile.Protocol == ConnectionProtocol.AmazonS3 ? "S3 bucket" : $"{protocol} server";
            await ShowRemoteFolder(connected.WorkingDirectory);
            StatusText.Text = "Connected. Select files or folders to transfer.";
            if (site is not null)
            {
                try
                {
                    await Task.Run(() => SavedSites.Update(site.Name, site with { Fingerprint = profile.Fingerprint },
                        site, ignoreConflict: true));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    StatusText.Text = $"Connected. Could not remember the verified fingerprint. {ex.Message}";
                }
            }
        });
    }

    private async Task Run(string message, Func<Task> operation)
    {
        if (busy)
            return;

        busy = true;
        CanClose = false;
        StatusText.Text = message;
        Activity.Visibility = Visibility.Visible;
        UpdateControls();
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            if (session is { IsConnected: false })
                ClearSession();

            LocalPath.Text = localDirectory;
            RemotePath.Text = remoteDirectory;
            StatusText.Text = ex.Message;
        }
        finally
        {
            busy = false;
            CanClose = true;
            Activity.Visibility = Visibility.Collapsed;
            UpdateControls();
        }
    }

    private void ClearSession()
    {
        var disconnected = session;
        session = null;
        IsConnected = false;
        remotePane = false;
        remoteDirectory = "";
        RemoteFiles.ItemsSource = null;
        RemotePath.Clear();
        ServerText.Text = "Disconnected";
        if (disconnected is not null)
            TabDescription = $"Disconnected · {TabTitle}";
        RemoteHeading.Text = "Remote files";
        disconnected?.Dispose();
    }

    private void UpdateControls()
    {
        bool connected = session is not null;
        ConnectButton.Content = connected ? "Disconnect" : "Connect…";
        ConnectButton.IsEnabled = !busy;
        LocalFiles.IsEnabled = LocalPath.IsEnabled = LocalGo.IsEnabled = LocalBrowse.IsEnabled = !busy;
        LocalUp.IsEnabled = !busy && localDirectory.Length > 0;
        RemoteFiles.IsEnabled = RemotePath.IsEnabled = RemoteGo.IsEnabled =
            RemoteUp.IsEnabled = !busy && connected;
        UploadButton.IsEnabled = !busy && connected && remoteDirectory.Length > 0 &&
            Selection(LocalFiles).Any(file => file.CanCopy);
        DownloadButton.IsEnabled = !busy && connected && localDirectory.Length > 0 &&
            Selection(RemoteFiles).Any(file => file.CanCopy);
        LocalPathBar.SetResourceReference(Border.BackgroundProperty, remotePane ? "InactivePathBrush" : "ActivePathBrush");
        RemotePathBar.SetResourceReference(Border.BackgroundProperty, remotePane ? "ActivePathBrush" : "InactivePathBrush");
        CopyButton.IsEnabled = remotePane ? DownloadButton.IsEnabled : UploadButton.IsEnabled;
        var selected = Selection(ActiveGrid);
        bool canManage = !busy && (remotePane ? remoteDirectory.Length > 0 : localDirectory.Length > 0);
        NewFolderButton.IsEnabled = RefreshButton.IsEnabled = canManage;
        RenameButton.IsEnabled = canManage && selected.Length == 1 && (!remotePane || session!.SupportsRename);
        DeleteButton.IsEnabled = canManage && selected.Length > 0;
        CancelQueueButton.IsEnabled = transfer is { IsCancellationRequested: false };
        ClearQueueButton.IsEnabled = !busy && queue.Count > 0;
        QueueCount.Text = queue.Count == 0 ? "" : $"{queue.Count} {(queue.Count == 1 ? "item" : "items")}";
    }

    private DataGrid ActiveGrid => remotePane ? RemoteFiles : LocalFiles;
    private static FileEntry[] Selection(DataGrid grid) => grid.SelectedItems.OfType<FileEntry>().ToArray();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();
    private void FocusPane(object sender, KeyboardFocusChangedEventArgs e)
    {
        remotePane = sender == RemotePane;
        UpdateControls();
    }

    private Task LoadLocal(string path) => Run("Opening local folder…", async () =>
    {
        await ShowLocalFolder(path);
        StatusText.Text = "Local folder opened.";
    });

    private async Task ShowLocalFolder(string path)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        LocalFiles.ItemsSource = await Task.Run(() => ReadLocalFolder(fullPath));
        localDirectory = LocalPath.Text = fullPath;
    }

    private static FileEntry[] ReadLocalFolder(string directory) => new DirectoryInfo(directory)
        .EnumerateFileSystemInfos()
        .Select(DescribeLocal)
        .OrderByDescending(file => file.IsDirectory)
        .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static FileEntry DescribeLocal(FileSystemInfo entry)
    {
        bool link = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
        return new FileEntry(entry.Name, entry.FullName, !link && entry is DirectoryInfo,
            !link && entry is FileInfo, !link && entry is FileInfo file ? file.Length : null, entry.LastWriteTime);
    }

    private async Task ShowRemoteFolder(string path)
    {
        var connected = session!;
        var folder = await Task.Run(() =>
        {
            var entries = connected.List(path);
            connected.ChangeDirectory(path);
            return (Path: connected.WorkingDirectory, Entries: entries);
        });
        remoteDirectory = RemotePath.Text = folder.Path;
        RemoteFiles.ItemsSource = folder.Entries;
    }

    private Task LoadRemote(string path) => Run("Opening server folder…", async () =>
    {
        await ShowRemoteFolder(path);
        StatusText.Text = "Server folder opened.";
    });

    private async void BrowseLocal(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose local folder" };
        if (localDirectory.Length > 0)
            dialog.InitialDirectory = localDirectory;
        if (dialog.ShowDialog(OwnerWindow) == true)
            await LoadLocal(dialog.FolderName);
    }

    private async void GoLocal(object sender, RoutedEventArgs e) => await LoadLocal(LocalPath.Text.Trim());
    private async void GoLocalUp(object sender, RoutedEventArgs e)
    {
        var parent = Directory.GetParent(localDirectory);
        if (parent is not null)
            await LoadLocal(parent.FullName);
    }

    private async void GoRemote(object sender, RoutedEventArgs e) => await LoadRemote(RemotePath.Text);
    private async void GoRemoteUp(object sender, RoutedEventArgs e) => await LoadRemote("..");

    private void LocalPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            GoLocal(sender, e);
    }

    private void RemotePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            GoRemote(sender, e);
    }

    private void OpenLocalFolder(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(LocalFiles, source) is DataGridRow)
            NavigateLocalSelection();
    }

    private void OpenRemoteFolder(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(RemoteFiles, source) is DataGridRow)
            NavigateRemoteSelection();
    }

    private void LocalGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            NavigateLocalSelection();
        }
    }

    private void RemoteGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            NavigateRemoteSelection();
        }
    }

    private async void NavigateLocalSelection()
    {
        if (LocalFiles.SelectedItem is FileEntry { IsDirectory: true } folder)
            await LoadLocal(folder.Path);
    }

    private async void NavigateRemoteSelection()
    {
        if (RemoteFiles.SelectedItem is FileEntry { IsDirectory: true } folder)
            await LoadRemote(folder.Path);
    }

    private async void Upload(object sender, RoutedEventArgs e) => await Transfer(false, Selection(LocalFiles));
    private async void Download(object sender, RoutedEventArgs e) => await Transfer(true, Selection(RemoteFiles));
    private async void TransferActive(object sender, RoutedEventArgs e) => await Transfer(remotePane, Selection(ActiveGrid));

    private async Task Transfer(bool download, FileEntry[] entries)
    {
        var connected = session;
        string directory = download ? localDirectory : remoteDirectory;
        var items = entries.Where(file => file.CanCopy).ToArray();
        if (busy || connected is null || directory.Length == 0 || items.Length == 0)
            return;

        using var cancellation = new CancellationTokenSource();
        transfer = cancellation;
        var token = cancellation.Token;
        string direction = download ? "Download" : "Upload";
        var rows = items.Select(item => new TransferRow(direction, item.Name)).ToArray();
        foreach (var row in rows)
            queue.Add(row);
        QueuePanel.IsExpanded = true;

        await Run($"{direction} started.", async () =>
        {
            Activity.IsIndeterminate = false;
            try
            {
                for (int i = 0; i < items.Length; i++)
                    await RunTransferItem(connected, download, items[i], directory, rows[i], token);

                transfer = null;
                UpdateControls();
                int succeeded = rows.Count(row => row.State == "Complete");
                int failed = rows.Count(row => row.State == "Failed");
                int cancelled = rows.Length - succeeded - failed;
                string summary = $"{direction}: {succeeded} complete, {failed} failed, {cancelled} cancelled.";
                if (!connected.IsConnected)
                {
                    ClearSession();
                    StatusText.Text = summary + " Server disconnected.";
                    return;
                }
                await RefreshAfterTransfer(summary, () => download ? ShowLocalFolder(directory) : ShowRemoteFolder(directory));
            }
            finally
            {
                transfer = null;
                Activity.IsIndeterminate = true;
            }
        });
    }

    private async Task RunTransferItem(RemoteSession connected, bool download, FileEntry item, string directory,
        TransferRow row, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            row.Update("Cancelled");
            return;
        }
        if (!connected.IsConnected)
        {
            row.Update("Failed", "Server disconnected.");
            return;
        }

        row.Update("Transferring");
        Activity.Value = 0;
        StatusText.Text = $"{row.Direction} · {item.Name}";
        IProgress<(string Name, long Bytes, long Total)> progress = new Progress<(string Name, long Bytes, long Total)>(value =>
        {
            if (row.State != "Transferring")
                return;
            double percent = value.Total > 0 ? Math.Min(100, value.Bytes * 100.0 / value.Total) : 0;
            row.Update("Transferring", $"{value.Name} · {value.Bytes:N0} B", percent);
            Activity.Value = percent;
        });
        void Report(string name, long bytes, long total) => progress.Report((name, bytes, total));
        try
        {
            await Task.Run(() =>
            {
                if (download)
                    connected.DownloadTree(item, directory, token, Report);
                else
                    connected.UploadTree(item.Path, directory, token, Report);
            });
            row.Update("Complete", "", 100);
        }
        catch (OperationCanceledException) { row.Update("Cancelled", "Completed files are kept."); }
        catch (Exception ex) { row.Update("Failed", ex.Message); }
    }

    private void CancelBatch(object sender, RoutedEventArgs e)
    {
        transfer?.Cancel();
        UpdateControls();
    }

    private void ClearQueue(object sender, RoutedEventArgs e)
    {
        queue.Clear();
        UpdateControls();
    }

    private async void RefreshActive(object sender, RoutedEventArgs e)
    {
        if (remotePane)
            await LoadRemote(remoteDirectory);
        else
            await LoadLocal(localDirectory);
    }

    private async void NewFolder(object sender, RoutedEventArgs e)
    {
        bool remote = remotePane;
        string directory = remote ? remoteDirectory : localDirectory;
        var connected = session;
        string? name = PromptName("New folder", "");
        if (name is null)
            return;
        await Run("Creating folder…", async () =>
        {
            await Task.Run(() =>
            {
                if (remote)
                {
                    connected!.CreateDirectory(directory, name);
                    return;
                }
                string path = Path.Combine(directory, SftpSession.ValidateWindowsName(name));
                if (Directory.Exists(path) || File.Exists(path))
                    throw new IOException("That name already exists in this folder.");
                Directory.CreateDirectory(path);
            });
            await RefreshAfterTransfer($"Created {name}.", () => remote ? ShowRemoteFolder(directory) : ShowLocalFolder(directory));
        });
    }

    private async void RenameEntry(object sender, RoutedEventArgs e)
    {
        var entry = Selection(ActiveGrid).Single();
        bool remote = remotePane;
        string directory = remote ? remoteDirectory : localDirectory;
        var connected = session;
        string? name = PromptName("Rename", entry.Name);
        if (name is null || name == entry.Name)
            return;

        await Run("Renaming…", async () =>
        {
            await Task.Run(() =>
            {
                if (remote)
                {
                    connected!.Rename(entry, directory, name);
                    return;
                }
                string target = Path.Combine(directory, SftpSession.ValidateWindowsName(name));
                if ((File.GetAttributes(entry.Path) & FileAttributes.Directory) != 0)
                    Directory.Move(entry.Path, target);
                else
                    File.Move(entry.Path, target);
            });
            await RefreshAfterTransfer($"Renamed to {name}.", () => remote ? ShowRemoteFolder(directory) : ShowLocalFolder(directory));
        });
    }

    private async void DeleteEntries(object sender, RoutedEventArgs e)
    {
        var entries = Selection(ActiveGrid);
        bool remote = remotePane;
        string directory = remote ? remoteDirectory : localDirectory;
        var connected = session;
        string location = remote ? TabTitle : "this PC";
        if (MessageBox.Show(OwnerWindow,
            $"Permanently delete {entries.Length} selected item(s) from {location}? Only empty folders can be deleted.",
            "Delete selected items", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        await Run("Deleting selected items…", async () =>
        {
            var result = await Task.Run(() =>
            {
                int deleted = 0;
                string? firstError = null;
                foreach (var entry in entries)
                {
                    try
                    {
                        if (remote)
                            connected!.Delete(entry);
                        else if ((File.GetAttributes(entry.Path) & FileAttributes.Directory) != 0)
                            Directory.Delete(entry.Path);
                        else
                            File.Delete(entry.Path);
                        deleted++;
                    }
                    catch (Exception ex) { firstError ??= $"{entry.Name}: {ex.Message}"; }
                }
                return (deleted, firstError);
            });
            string detail = result.firstError is null ? "" : $" {result.firstError}";
            await RefreshAfterTransfer($"Deleted {result.deleted} of {entries.Length} item(s).{detail}",
                () => remote ? ShowRemoteFolder(directory) : ShowLocalFolder(directory));
        });
    }

    private string? PromptName(string title, string initial)
    {
        var input = new TextBox { Text = initial, MinHeight = 30, Margin = new Thickness(0, 0, 0, 12) };
        var confirm = new Button { Content = "OK", IsDefault = true, MinWidth = 65, Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 65 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new Label { Content = "_Name", Target = input });
        content.Children.Add(input);
        content.Children.Add(buttons);
        var dialog = new GlassWindow
        {
            Title = title, Content = content, Owner = OwnerWindow, Width = 380, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        confirm.IsEnabled = initial.Trim().Length > 0;
        input.TextChanged += (_, _) => confirm.IsEnabled = input.Text.Trim().Length > 0;
        confirm.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private void WorkspaceKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        Button? command = e.Key switch
        {
            Key.F2 => RenameButton,
            Key.F5 => CopyButton,
            Key.F7 => NewFolderButton,
            Key.F8 => DeleteButton,
            _ => null
        };
        if (command is { IsEnabled: true })
        {
            e.Handled = true;
            command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        var grid = (DataGrid)sender;
        remotePane = grid == RemoteFiles;
        UpdateControls();
        dragStart = e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(grid, source) is DataGridRow ? e.GetPosition(grid) : null;
    }

    private void DragFiles(object sender, MouseEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (busy || session is null || dragStart is not Point start || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point position = e.GetPosition(grid);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        dragStart = null;
        if (!Selection(grid).Any(entry => entry.CanCopy))
            return;
        dragSource = grid;
        try { DragDrop.DoDragDrop(grid, new DataObject(DragFormat, "selection"), DragDropEffects.Copy); }
        finally { dragSource = null; }
    }

    private bool CanDrop(DataGrid target, IDataObject data)
    {
        if (busy || session is null || localDirectory.Length == 0 || remoteDirectory.Length == 0)
            return false;
        if (dragSource is not null)
            return dragSource != target && data.GetDataPresent(DragFormat);
        return target == RemoteFiles && data.GetDataPresent(DataFormats.FileDrop);
    }

    private void CheckFileDrop(object sender, DragEventArgs e)
    {
        e.Effects = CanDrop((DataGrid)sender, e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!CanDrop((DataGrid)sender, e.Data))
            return;

        if (dragSource is not null)
        {
            await Transfer(dragSource == RemoteFiles, Selection(dragSource));
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return;

        try
        {
            var entries = paths.Select(path => Directory.Exists(path)
                ? DescribeLocal(new DirectoryInfo(path))
                : DescribeLocal(new FileInfo(path))).ToArray();
            await Transfer(false, entries);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task RefreshAfterTransfer(string success, Func<Task> refresh)
    {
        try
        {
            await refresh();
            StatusText.Text = success;
        }
        catch (Exception ex)
        {
            if (session is { IsConnected: false })
                ClearSession();
            StatusText.Text = $"{success} The file list could not refresh. {ex.Message}";
        }
    }

    internal void CloseSession() => ClearSession();

    internal void ExplainCloseBlocked() =>
        StatusText.Text = "This tab is still working. Let it finish or cancel its transfer before closing.";
}
