using System.Diagnostics;
using System.Reflection;

namespace CloudCorePdfPrinter;

internal static class Program
{
    private static readonly Assembly AppAssembly = typeof(Program).Assembly;

    internal static string Product { get; } = AppAssembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    internal static string Publisher { get; } = AppAssembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    internal static string PublisherUrl { get; } = AppAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "PublisherUrl").Value!;
    internal static string Version { get; } = AppAssembly.GetName().Version!.ToString(3);

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--verify-about", string publisher, string url])
        {
            using var about = new AboutForm();
            return about.HasBranding(publisher, url) ? 0 : 1;
        }
        if (args is ["--about"])
            Application.Run(new AboutForm());
        else
            Application.Run(new MainForm());
        return 0;
    }

    internal static void OpenWithWindows(string target, IWin32Window owner)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(owner, "Windows could not open this link or file. Check your default apps and try again.",
                Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
