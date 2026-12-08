using System.IO;
using System.Windows;
using System.Windows.Controls;
using CloudCoreArchiveManager.Engine;
using Microsoft.Win32;

namespace CloudCoreArchiveManager;

public partial class MainWindow
{
    private ArchiveDestination? AskArchiveDestination(string suggestedPath, bool converting = false)
    {
        var formats = new List<Choice<string>>
        {
            new("7z (.7z)", "7z"), new("ZIP (.zip)", "zip"), new("TAR (.tar)", "tar"),
            new("TAR + Gzip (.tar.gz)", "tar.gz"), new("TAR + Bzip2 (.tar.bz2)", "tar.bz2"),
            new("TAR + XZ (.tar.xz)", "tar.xz"), new("Gzip (.gz)", "gzip"),
            new("Bzip2 (.bz2)", "bzip2"), new("XZ (.xz)", "xz")
        };
        if (_rar.IsAvailable)
            formats.Add(new("RAR (.rar) · installed WinRAR", "rar"));
        var format = Select(formats, 0);
        var level = Select(new[]
        {
            new Choice<int>("Store", 0), new("Fast", 3), new("Normal", 5), new("Maximum", 7), new("Ultra", 9)
        }, 2);
        var password = new PasswordBox();
        var headers = new CheckBox { Content = "Encrypt file names" };
        var solid = new CheckBox { Content = "Solid compression", IsChecked = true };
        var sfx = new CheckBox { Content = "Self-extracting archive (.exe)" };
        var volumes = new TextBox { ToolTip = "Leave blank for a single file" };
        var rarRecord = new TextBox { ToolTip = "Leave blank to omit the recovery record" };
        var recordRow = Labelled("RAR recovery record (%)", rarRecord);
        var rarVolumes = new TextBox { ToolTip = "Available with split RAR archives" };
        var rarVolumeRow = Labelled("RAR recovery volumes (optional)", rarVolumes);
        var rarComment = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 58 };
        var commentRow = Labelled("RAR comment (optional)", rarComment);
        var rarLock = new CheckBox { Content = "Lock this RAR archive after creation" };
        var dialog = Dialog("Archive options", converting ? "Convert archive" : "Create archive",
            Labelled("Format", format), Labelled("Compression level", level), Labelled("Password (optional)", password),
            headers, solid, sfx, Labelled("Volume size in MiB (optional)", volumes), recordRow, rarVolumeRow, commentRow, rarLock);
        dialog.Height = 620;
        dialog.SizeToContent = SizeToContent.Manual;

        void UpdateOptions()
        {
            var choice = (string)format.SelectedValue;
            var compressed = choice != "tar";
            var encrypted = choice is "7z" or "zip" or "rar";
            level.IsEnabled = compressed;
            password.IsEnabled = encrypted;
            headers.IsEnabled = choice is "7z" or "rar" && password.Password.Length != 0;
            solid.IsEnabled = choice is "7z" or "rar";
            sfx.IsEnabled = choice == "rar" || (choice == "7z" && File.Exists(
                Path.Combine(AppContext.BaseDirectory, "Tools", "7-Zip", "7z.sfx")));
            recordRow.Visibility = rarVolumeRow.Visibility = commentRow.Visibility = rarLock.Visibility =
                choice == "rar" ? Visibility.Visible : Visibility.Collapsed;
            rarVolumes.IsEnabled = volumes.Text.Trim().Length != 0;
            rarComment.IsEnabled = sfx.IsChecked != true;
        }

        format.SelectionChanged += (_, _) => UpdateOptions();
        password.PasswordChanged += (_, _) => UpdateOptions();
        volumes.TextChanged += (_, _) => UpdateOptions();
        sfx.Checked += (_, _) => UpdateOptions();
        sfx.Unchecked += (_, _) => UpdateOptions();
        UpdateOptions();
        if (dialog.ShowDialog() != true)
            return null;

        var type = (string)format.SelectedValue;
        var makeSfx = sfx.IsEnabled && sfx.IsChecked == true;
        if (makeSfx && volumes.Text.Trim().Length != 0 && type == "7z")
        {
            ShowMessage("Choose either self-extracting 7z or split volumes.", MessageBoxImage.Warning);
            return null;
        }

        var isRar = type == "rar";
        if (!TryOptionalNumber(volumes.Text, 1, int.MaxValue, "Volume size", out var size) ||
            !TryOptionalNumber(isRar ? rarRecord.Text : "", 1, 1000, "Recovery record", out var record) ||
            !TryOptionalNumber(isRar && size.HasValue ? rarVolumes.Text : "", 1, 65_534, "Recovery volume count", out var recoveryVolumes))
            return null;

        var extension = makeSfx ? ".exe" : type switch { "gzip" => ".gz", "bzip2" => ".bz2", _ => "." + type };
        var destination = new SaveFileDialog
        {
            Title = "Save archive",
            DefaultExt = extension,
            AddExtension = true,
            FileName = Path.GetFileName(suggestedPath) + extension,
            InitialDirectory = Path.GetDirectoryName(suggestedPath) ?? "",
            Filter = $"Archive (*{extension})|*{extension}",
            OverwritePrompt = false
        };
        if (destination.ShowDialog(this) != true)
            return null;
        if (!destination.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage($"Enter a file name ending in {extension}.", MessageBoxImage.Warning);
            return null;
        }
        var options = new ArchiveCreationOptions
        {
            Format = type,
            CompressionLevel = level.IsEnabled ? (int)level.SelectedValue : 0,
            Password = password.IsEnabled && password.Password.Length != 0 ? password.Password : null,
            EncryptHeaders = headers.IsEnabled && headers.IsChecked == true,
            Solid = solid.IsEnabled && solid.IsChecked == true,
            SelfExtracting = makeSfx,
            VolumeSizeBytes = size * 1024L * 1024
        };
        var rarOptions = isRar ? new RarCreationOptions(
            CompressionLevel: options.CompressionLevel, Password: options.Password,
            EncryptFileNames: options.EncryptHeaders, Solid: options.Solid, VolumeSizeBytes: options.VolumeSizeBytes,
            RecoveryRecordPercent: record, RecoveryVolumeCount: recoveryVolumes, Lock: rarLock.IsChecked == true,
            Comment: rarComment.IsEnabled && rarComment.Text.Length > 0 ? rarComment.Text : null,
            SelfExtracting: makeSfx) : null;
        return new(destination.FileName, options, rarOptions);
    }

    private string[]? AskSources(string title)
    {
        var dialog = Dialog(title, "Select files…");
        var folderButton = new Button { Content = "Select folder…", MinWidth = 100 };
        var selectedFolder = false;
        folderButton.Click += (_, _) =>
        {
            selectedFolder = true;
            dialog.DialogResult = true;
        };
        ((DockPanel)dialog.Content).Children.OfType<StackPanel>().First().Children.Insert(0, folderButton);
        if (dialog.ShowDialog() != true)
            return null;
        if (selectedFolder)
        {
            var picker = new OpenFolderDialog { Title = title, Multiselect = true };
            return picker.ShowDialog(this) == true ? picker.FolderNames : null;
        }
        var files = new OpenFileDialog { Title = title, Filter = "All files|*.*", Multiselect = true };
        return files.ShowDialog(this) == true ? files.FileNames : null;
    }

    private ExtractionDestination? AskExtraction(string initial, string[]? entries)
    {
        var path = new TextBox { Text = initial, MinWidth = 300 };
        var browse = new Button { Content = "Browse…", Margin = new Thickness(9, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "Choose extraction folder" };
            if (Directory.Exists(path.Text))
                picker.InitialDirectory = path.Text;
            if (picker.ShowDialog(this) == true)
                path.Text = picker.FolderName;
        };
        var destination = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        destination.Children.Add(browse);
        destination.Children.Add(path);
        var preserve = new CheckBox { IsChecked = true, Content = "Preserve folder structure" };
        var overwrite = Select(new[]
        {
            new Choice<ArchiveOverwrite>("Skip existing files", ArchiveOverwrite.Skip),
            new("Rename incoming files", ArchiveOverwrite.Rename),
            new("Replace existing files", ArchiveOverwrite.Replace)
        }, 0);
        var dialog = Dialog("Extract archive", "Extract", Labelled("Destination folder", destination),
            Labelled("If a file already exists", overwrite), preserve);
        path.SelectAll();
        if (dialog.ShowDialog() != true)
            return null;
        var value = Environment.ExpandEnvironmentVariables(path.Text.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(value))
        {
            ShowMessage("Enter a full destination folder path.", MessageBoxImage.Warning);
            return null;
        }
        return new(value, new()
        {
            Entries = entries,
            PreservePaths = preserve.IsChecked == true,
            Overwrite = (ArchiveOverwrite)overwrite.SelectedValue
        });
    }

    private string? AskPassword()
    {
        var input = new PasswordBox();
        var dialog = Dialog("Archive password", "Continue", Labelled("Password", input));
        dialog.Loaded += (_, _) => input.Focus();
        if (dialog.ShowDialog() != true || input.Password.Length == 0)
            return null;
        return input.Password;
    }

    private string? AskText(string title, string label, string initial = "", bool multiline = false)
    {
        var input = new TextBox { Text = initial };
        if (multiline)
        {
            input.Height = 140;
            input.AcceptsReturn = true;
            input.TextWrapping = TextWrapping.Wrap;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        var dialog = Dialog(title, "Apply", Labelled(label, input));
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private bool TryOptionalNumber(string text, int minimum, int maximum, string name, out int? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (int.TryParse(text.Trim(), out var value) && value >= minimum && value <= maximum)
        {
            result = value;
            return true;
        }
        ShowMessage($"{name} must be between {minimum:N0} and {maximum:N0}.", MessageBoxImage.Warning);
        return false;
    }

    private Window Dialog(string title, string buttonLabel, params FrameworkElement[] elements)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, Width = 505, MaxHeight = SystemParameters.WorkArea.Height - 45,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var frame = new DockPanel { Margin = new Thickness(20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var accept = new Button { Content = buttonLabel, IsDefault = true, Style = (Style)FindResource("Primary") };
        accept.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(accept);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) });
        frame.Children.Add(buttons);
        if (elements.Length > 0)
        {
            var fields = new StackPanel { Margin = new Thickness(0, 0, 0, 13) };
            foreach (var element in elements)
            {
                element.Margin = new Thickness(0, 0, 0, 9);
                fields.Children.Add(element);
            }
            frame.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        dialog.Content = frame;
        return dialog;
    }

    private static StackPanel Labelled(string title, FrameworkElement control)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, title);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(control);
        return panel;
    }

    private static ComboBox Select<T>(IEnumerable<Choice<T>> options, int selected) => new()
    {
        ItemsSource = options, DisplayMemberPath = nameof(Choice<T>.Label),
        SelectedValuePath = nameof(Choice<T>.Value), SelectedIndex = selected
    };

    private sealed record Choice<T>(string Label, T Value);
    private sealed record ArchiveDestination(string Path, ArchiveCreationOptions Options, RarCreationOptions? RarOptions);
    private sealed record ExtractionDestination(string Path, ArchiveExtractOptions Options);
}
