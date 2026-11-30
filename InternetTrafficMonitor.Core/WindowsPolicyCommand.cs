using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace InternetTrafficMonitor.Core;

internal static class WindowsPolicyCommand
{
    public static async Task<int> RunAsync(string resourceName, object request)
    {
        using var resource = typeof(WindowsPolicyCommand).Assembly.GetManifestResourceStream("InternetTrafficMonitor.Core." + resourceName)
            ?? throw new InvalidOperationException("The Windows policy script is missing.");
        using var reader = new StreamReader(resource);
        string arguments = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request));
        string script = "$encodedRequest = '" + arguments + "'\n" + reader.ReadToEnd();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "[ScriptBlock]::Create([Console]::In.ReadToEnd()).Invoke()")));

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return -1;
            using (var input = process.StandardInput)
                await input.WriteAsync(script).ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Exception e) when (e is Win32Exception or IOException)
        {
            return -1;
        }
    }
}
