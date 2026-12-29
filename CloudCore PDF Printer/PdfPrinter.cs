using System.Diagnostics;
using System.Drawing.Printing;
using System.Printing;

namespace CloudCorePdfPrinter;

internal static class PdfPrinter
{
    private const string DriverName = "Microsoft Print To PDF";
    private const string PortName = "PORTPROMPT:";

    internal static bool IsReady()
    {
        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(Program.Product, ["QueueDriver", "QueuePort"]);
            return string.Equals(queue.QueueDriver.Name, DriverName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(queue.QueuePort.Name, PortName, StringComparison.OrdinalIgnoreCase);
        }
        catch (PrintSystemException)
        {
            return false;
        }
    }

    internal static void ShowPreferences()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rundll32.exe"));
        foreach (string argument in new[] { "printui.dll,PrintUIEntry", "/e", "/n", Program.Product })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
    }

    internal static void SaveTestPage(string destination, PaperKind kind, bool landscape, bool replaceExisting)
    {
        if (!IsReady())
            throw new InvalidOperationException("The CloudCore PDF Printer queue is unavailable. Run the installer to restore it.");

        string directory = Path.GetDirectoryName(destination)!;
        string temporaryPdf = Path.Combine(directory, $".cloudcore-{Guid.NewGuid():N}.pdf");
        try
        {
            using var document = new PrintDocument();
            document.DocumentName = $"{Program.Product} test page";
            document.PrinterSettings.PrinterName = Program.Product;
            document.PrinterSettings.PrintToFile = true;
            document.PrinterSettings.PrintFileName = temporaryPdf;
            document.PrintController = new StandardPrintController();
            var paper = document.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(size => size.Kind == kind);
            if (paper is null)
                throw new InvalidOperationException("The PDF printer does not offer the selected page size.");
            document.DefaultPageSettings.PaperSize = paper;
            document.DefaultPageSettings.Landscape = landscape;
            document.PrintPage += DrawTestPage;
            document.Print();

            var deadline = Stopwatch.StartNew();
            while (!IsCompletePdf(temporaryPdf))
            {
                if (deadline.Elapsed >= TimeSpan.FromSeconds(15))
                    throw new IOException("The Windows print spooler did not finish creating the PDF. Check the queue and try again.");
                Thread.Sleep(150);
            }

            File.Move(temporaryPdf, destination, replaceExisting);
        }
        finally
        {
            try { File.Delete(temporaryPdf); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsCompletePdf(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 10)
                return false;

            Span<byte> header = stackalloc byte[5];
            stream.ReadExactly(header);
            if (!header.SequenceEqual("%PDF-"u8))
                return false;

            Span<byte> tail = stackalloc byte[(int)Math.Min(stream.Length, 1024)];
            stream.Seek(-tail.Length, SeekOrigin.End);
            stream.ReadExactly(tail);
            return tail.IndexOf("%%EOF"u8) >= 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void DrawTestPage(object? sender, PrintPageEventArgs args)
    {
        var graphics = args.Graphics!;
        var bounds = args.MarginBounds;
        using var title = new Font("Segoe UI", 24, FontStyle.Bold);
        using var body = new Font("Segoe UI", 13);
        graphics.DrawString(Program.Product, title, Brushes.Black, bounds.Left, bounds.Top);
        graphics.DrawString("This test page was created by the CloudCore PDF Printer queue.",
            body, Brushes.Black, new RectangleF(bounds.Left, bounds.Top + 60, bounds.Width, 70));
        graphics.DrawString($"Publisher: {Program.Publisher}", body, Brushes.Black, bounds.Left, bounds.Top + 132);
    }
}
