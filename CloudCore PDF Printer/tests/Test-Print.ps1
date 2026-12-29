#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('A4', 'Letter')]
    [string] $Paper = 'A4',
    [switch] $Landscape,
    [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run this smoke test with Windows PowerShell 5.1 (powershell.exe).'
}

$printerName = 'CloudCore PDF Printer'
$printer = Get-Printer -Name $printerName
if ($printer.DriverName -ne 'Microsoft Print To PDF' -or $printer.PortName -ne 'PORTPROMPT:') {
    throw "The '$printerName' queue does not use Microsoft Print To PDF on PORTPROMPT:."
}

if (-not $OutputPath) {
    $artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\smoke'
    $OutputPath = Join-Path $artifacts "print-$([Guid]::NewGuid().ToString('N')).pdf"
}
$OutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($OutputPath) -ine '.pdf') {
    throw 'OutputPath must end in .pdf.'
}
if (Test-Path -LiteralPath $OutputPath) {
    throw "Output path already exists: $OutputPath"
}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($OutputPath)) | Out-Null

if (-not ('CloudCorePdfPrinterSmoke' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Printing;

public static class CloudCorePdfPrinterSmoke
{
    public static void Print(string printerName, string path, string paper, bool landscape)
    {
        using (var document = new PrintDocument())
        using (var font = new Font("Arial", 16))
        {
            document.DocumentName = "CloudCore PDF Printer smoke test";
            document.PrintController = new StandardPrintController();
            document.PrinterSettings.PrinterName = printerName;
            if (!document.PrinterSettings.IsValid)
                throw new InvalidOperationException("Windows could not open the print queue.");

            var paperKind = (PaperKind)Enum.Parse(typeof(PaperKind), paper);
            PaperSize selectedPaper = null;
            foreach (PaperSize size in document.PrinterSettings.PaperSizes)
            {
                if (size.Kind == paperKind)
                {
                    selectedPaper = size;
                    break;
                }
            }
            if (selectedPaper == null)
                throw new InvalidOperationException("The print queue did not advertise " + paper + ".");

            document.PrinterSettings.PrintToFile = true;
            document.PrinterSettings.PrintFileName = path;
            document.DefaultPageSettings.PaperSize = selectedPaper;
            document.DefaultPageSettings.Landscape = landscape;

            int pageNumber = 0;
            document.PrintPage += (sender, args) =>
            {
                pageNumber++;
                args.Graphics.DrawString("CloudCore PDF Printer smoke test, page " + pageNumber,
                    font, Brushes.Black, 100, 100);
                args.HasMorePages = pageNumber < 2;
            };
            document.Print();
        }
    }
}
'@
}

Add-Type -AssemblyName System.Runtime.WindowsRuntime
$storageFileType = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$pdfDocumentType = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
$asTaskMethod = [System.WindowsRuntimeSystemExtensions].GetMethods() |
    Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
        $_.GetGenericArguments().Length -eq 1 -and $_.GetParameters().Length -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
    } | Select-Object -First 1

function Get-WindowsRuntimeResult {
    param($Operation, [type] $ResultType)
    $task = $asTaskMethod.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    if (-not $task.Wait(5000)) {
        throw 'The Windows PDF reader timed out.'
    }
    return $task.Result
}

[CloudCorePdfPrinterSmoke]::Print($printerName, $OutputPath, $Paper, $Landscape.IsPresent)

# The print spooler can finish writing after the print API returns.
$deadline = [Diagnostics.Stopwatch]::StartNew()
$pdf = $null
$lastReadError = 'The printer did not create an output file.'
do {
    if (Test-Path -LiteralPath $OutputPath -PathType Leaf) {
        try {
            $header = New-Object byte[] 5
            $stream = [IO.File]::Open($OutputPath, 'Open', 'Read', 'ReadWrite')
            try {
                $readCount = $stream.Read($header, 0, $header.Length)
            }
            finally {
                $stream.Dispose()
            }
            if ($readCount -ne 5 -or [Text.Encoding]::ASCII.GetString($header) -cne '%PDF-') {
                throw 'The output has no PDF header.'
            }

            $storageFile = Get-WindowsRuntimeResult ($storageFileType::GetFileFromPathAsync($OutputPath)) $storageFileType
            $pdf = Get-WindowsRuntimeResult ($pdfDocumentType::LoadFromFileAsync($storageFile)) $pdfDocumentType
        }
        catch {
            $lastReadError = $_.Exception.Message
        }
    }
    if ($null -eq $pdf) {
        Start-Sleep -Milliseconds 200
    }
} while ($null -eq $pdf -and $deadline.Elapsed.TotalSeconds -lt 20)

if ($null -eq $pdf) {
    throw "Unable to open the output PDF '$OutputPath'. $lastReadError"
}
if ($pdf.PageCount -ne 2) {
    throw "Expected 2 PDF pages, found $($pdf.PageCount)."
}

if ($Paper -eq 'A4') {
    $width = 210 / 25.4 * 96
    $height = 297 / 25.4 * 96
}
else {
    $width = 8.5 * 96
    $height = 11 * 96
}
if ($Landscape) {
    $width, $height = $height, $width
}

for ($index = 0; $index -lt $pdf.PageCount; $index++) {
    $page = $pdf.GetPage($index)
    try {
        $size = $page.Size
        if ([Math]::Abs($size.Width - $width) -gt 4 -or [Math]::Abs($size.Height - $height) -gt 4) {
            throw "Page $($index + 1) size $($size.Width) x $($size.Height) differs from $width x $height."
        }
    }
    finally {
        $page.Dispose()
    }
}

$orientation = if ($Landscape) { 'Landscape' } else { 'Portrait' }
Write-Output "Passed: '$printerName' produced a readable, two-page $Paper $orientation PDF at '$OutputPath'."
