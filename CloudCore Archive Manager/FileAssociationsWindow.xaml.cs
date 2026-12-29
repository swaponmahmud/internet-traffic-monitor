using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace CloudCoreArchiveManager;

public partial class FileAssociationsWindow : Window
{
    private const string ProductName = "CloudCore Archive Manager";
    private static readonly string[] MainFormats = [".rar", ".zip", ".7z", ".iso"];

    public FileAssociationsWindow()
    {
        InitializeComponent();
        Activated += (_, _) => LoadHandlers();
    }

    private void LoadHandlers()
    {
        var scope = App.GetRegistrationScope();
        using var capabilities = scope?.OpenSubKey(@"Software\CloudCoreSoft\CloudCoreArchiveManager\Capabilities\FileAssociations");
        var additionalFormats = capabilities?.GetValueNames() ?? [];
        var extensions = MainFormats.Concat(additionalFormats.Order(StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        HandlersGrid.ItemsSource = extensions.Select(extension => new HandlerRow(extension, GetHandler(extension))).ToArray();
        Instructions.Text = scope is null
            ? "Run CloudCore Setup to register the app with Windows. This list shows what opens each format now."
            : "Open Windows Default Apps and choose CloudCore Archive Manager for the formats you want. This list refreshes when you return.";
    }

    private static string GetHandler(string extension)
    {
        var executable = ReadAssociation(extension, AssociationString.Executable);
        if (string.Equals(Path.GetFileName(executable), "CloudCoreArchiveManager.exe", StringComparison.OrdinalIgnoreCase))
            return ProductName;

        return ReadAssociation(extension, AssociationString.FriendlyAppName)
            ?? (executable is null ? null : Path.GetFileNameWithoutExtension(executable))
            ?? ReadAssociation(extension, AssociationString.ProgId)
            ?? "No handler reported";
    }

    private void OpenDefaults(object sender, RoutedEventArgs e)
    {
        try { App.OpenWindowsDefaultApps(); }
        catch (Win32Exception error) { MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void RefreshHandlers(object sender, RoutedEventArgs e) => LoadHandlers();

    private static string? ReadAssociation(string extension, AssociationString kind)
    {
        var size = 0u;
        _ = AssocQueryString(0, kind, extension, null, null, ref size);
        if (size is 0 or > 32768)
            return null;

        var buffer = new StringBuilder((int)size);
        return AssocQueryString(0, kind, extension, null, buffer, ref size) == 0 && buffer.Length != 0
            ? buffer.ToString()
            : null;
    }

    private enum AssociationString : uint
    {
        Executable = 2,
        FriendlyAppName = 4,
        ProgId = 20
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, AssociationString kind, string association,
        string? extra, StringBuilder? output, ref uint outputLength);

    private sealed record HandlerRow(string Extension, string Handler);
}
