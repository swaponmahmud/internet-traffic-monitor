using System.Windows;
using System.Windows.Controls;

namespace CloudCorePcCare;

public partial class ReviewWindow : Window
{
    private readonly IReadOnlyList<PreviewRow> rows;
    private readonly HashSet<CleanupCategory> selected;
    private readonly bool chooseSources;

    internal ReviewWindow(IReadOnlyList<CleanupFile> files, IEnumerable<CleanupCategory> categories,
        bool chooseSources = false)
    {
        selected = categories.ToHashSet();
        rows = files.Select(file => new PreviewRow(file)).ToArray();
        this.chooseSources = chooseSources;
        InitializeComponent();
        if (chooseSources)
        {
            Title = "Choose files to clean";
            ReviewHeading.Text = Title;
            OnlySelected.Visibility = Visibility.Collapsed;
            SourceChoices.Visibility = Visibility.Visible;
            CloseButton.Content = "_Cancel";
            ContinueButton.Visibility = Visibility.Visible;
            foreach (var group in files.GroupBy(file => file.Category))
            {
                var checkbox = new CheckBox
                {
                    Content = $"{MainWindow.CategoryName(group.Key)} ({group.Count():N0})",
                    Tag = group.Key,
                    IsChecked = true,
                    Margin = new Thickness(0, 0, 18, 10)
                };
                checkbox.Checked += ChangeSource;
                checkbox.Unchecked += ChangeSource;
                SourceChoices.Children.Add(checkbox);
            }
        }
        UpdateFilter();
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => UpdateFilter();

    private void ChangeSource(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: CleanupCategory category } checkbox)
            return;
        if (checkbox.IsChecked == true)
            selected.Add(category);
        else
            selected.Remove(category);
        UpdateFilter();
    }

    private void UpdateFilter()
    {
        FilesGrid.ItemsSource = chooseSources || OnlySelected.IsChecked == true
            ? rows.Where(row => selected.Contains(row.File.Category)).ToArray()
            : rows;
        ContinueButton.IsEnabled = selected.Count > 0;
    }

    internal CleanupCategory[] SelectedCategories() => selected.ToArray();
    private void ConfirmSelection(object sender, RoutedEventArgs e) => DialogResult = selected.Count > 0;

    private sealed record PreviewRow(CleanupFile File)
    {
        public string Category => MainWindow.CategoryName(File.Category);
        public string Path => File.Path;
        public long Bytes => File.Bytes;
        public string Size => MainWindow.FormatBytes(Bytes);
        public DateTime Modified => File.LastWriteUtc.ToLocalTime();
    }
}
