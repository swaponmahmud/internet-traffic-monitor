using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace CloudCorePcCare;

internal static class RegistryAdminReview
{
    internal const string ModeArgument = "--review-machine-registry";

    internal static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static Process Open()
    {
        var executable = Environment.ProcessPath;
        if (executable is null || !Path.IsPathFullyQualified(executable) ||
            !Path.GetFileName(executable).Equals("CloudCorePcCare.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Open CloudCore PC Care from its Windows executable first.");

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        // No registry paths or selected values cross the elevation boundary.
        start.ArgumentList.Add(ModeArgument);
        return Process.Start(start) ?? throw new InvalidOperationException("Windows did not open administrator review.");
    }
}
