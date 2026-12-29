using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CloudCoreSftp;

public partial class MainWindow : GlassWindow
{
    private readonly ObservableCollection<SessionWorkspace> workspaces = [];

    public MainWindow()
    {
        InitializeComponent();
        Workspaces.ItemsSource = workspaces;
        AddTab(openSiteManager: false);
        Closing += CloseWindow;
    }

    private void AddTab(bool openSiteManager)
    {
        var workspace = new SessionWorkspace(openSiteManager);
        workspaces.Add(workspace);
        Workspaces.SelectedItem = workspace;
    }

    private void OpenNewTab(object sender, RoutedEventArgs e) => AddTab(openSiteManager: true);

    private void ShowAbout(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void CloseTabButton(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionWorkspace workspace })
            CloseTab(workspace);
    }

    private void CloseTab(SessionWorkspace workspace)
    {
        if (!workspace.CanClose)
        {
            workspace.ExplainCloseBlocked();
            return;
        }

        int index = workspaces.IndexOf(workspace);
        bool selected = ReferenceEquals(Workspaces.SelectedItem, workspace);
        workspace.CloseSession();
        workspaces.RemoveAt(index);
        if (workspaces.Count == 0)
            AddTab(openSiteManager: false);
        else if (selected)
            Workspaces.SelectedIndex = Math.Min(index, workspaces.Count - 1);
    }

    private void TabsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Workspaces))
            return;
        Dispatcher.InvokeAsync(() =>
        {
            if (Workspaces.SelectedItem is SessionWorkspace workspace &&
                Workspaces.ItemContainerGenerator.ContainerFromItem(workspace) is TabItem tab)
                tab.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key, Keyboard.Modifiers)
        {
            case (Key.T, ModifierKeys.Control):
                e.Handled = true;
                AddTab(openSiteManager: true);
                break;
            case (Key.W, ModifierKeys.Control) when Workspaces.SelectedItem is SessionWorkspace workspace:
                e.Handled = true;
                CloseTab(workspace);
                break;
            case (Key.Tab, ModifierKeys.Control):
                e.Handled = true;
                Workspaces.SelectedIndex = (Workspaces.SelectedIndex + 1) % workspaces.Count;
                break;
            case (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift):
                e.Handled = true;
                Workspaces.SelectedIndex = (Workspaces.SelectedIndex + workspaces.Count - 1) % workspaces.Count;
                break;
        }
    }

    private void CloseWindow(object? sender, CancelEventArgs e)
    {
        var running = workspaces.FirstOrDefault(tab => !tab.CanClose);
        if (running is not null)
        {
            Workspaces.SelectedItem = running;
            running.ExplainCloseBlocked();
            e.Cancel = true;
            return;
        }

        foreach (var workspace in workspaces)
            workspace.CloseSession();
    }
}
