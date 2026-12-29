# CloudCore PDF Printer

CloudCore PDF Printer adds a local virtual printer to Windows. Print from Word, Excel, a browser, or any other application with a Windows print command and save the result as a PDF on your PC.

## Install and print

1. Run `CloudCorePdfPrinter-Setup.exe` on an x64 PC. Allow the administrator prompt to install the app and add its printer. Setup uses the inbox Microsoft PDF driver and downloads the x64 .NET Desktop Runtime 10 from Microsoft only if a compatible runtime is missing.
2. Open your document and press **Ctrl+P**. Select **CloudCore PDF Printer**.
3. Choose paper size and orientation if needed, select **Print**, and enter a name and location in the Windows save dialog.

The companion app opens the printer's Windows printing preferences. Its **Save test PDF** action supports A4 or Letter in portrait or landscape and can open the test PDF after saving. For jobs started in other applications, Windows shows the save dialog and the PDF can be opened from its saved location or with **Open PDF** in the companion app.

CloudCore PDF Printer uses the Windows Print Spooler. If Windows policy disables the spooler or prevents the PDF queue from being added, ask your administrator about the applicable printing policy. A Windows restart might be needed if Windows has to enable the Microsoft Print to PDF optional feature.

The setup targets x64 Windows 11 and Windows 10 build 19044 or later with the inbox PDF driver. Microsoft's [Windows support list for .NET 10](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions) applies to production support. Remove the application through **Settings → Apps**. Uninstall removes the queue owned by this app and leaves the shared Windows PDF feature and .NET installation available to other apps.

## Build and verify

Use the .NET 10 SDK on Windows and run `installer/Build.ps1` from PowerShell. The primary artifact is `artifacts/release/CloudCorePdfPrinter-Setup.exe`. The build uses WiX 6 and an official Microsoft runtime download pinned to its published SHA-512. WiX rejects the filename `Setup.exe` because Windows applies unsafe legacy compatibility shims to that name.

After building, use Windows PowerShell for verification:

```powershell
./tests/Test-Publisher.ps1
./tests/Test-Print.ps1
./tests/Test-Print.ps1 -Paper Letter -Landscape
```

The print tests require an installed CloudCore queue. They submit two-page jobs, parse the resulting PDFs with Windows, and verify the page size and orientation. In the installed app, open **About** and confirm that it displays **Publisher: CloudCoreSoft** and the CloudCoreSoft website. Before release, verify installation and app launch both with a compatible runtime already present and on a clean supported Windows PC where Setup must install it.

## 1.0.0 release notes

- Adds **CloudCore PDF Printer** to the Windows printer list using Microsoft's inbox PDF driver.
- Adds a companion app with printer status, preferences, a test page, and a PDF opener.
- Includes a native setup that installs the x64 .NET Desktop Runtime 10 when required.

Publisher: CloudCoreSoft. [CloudCoreSoft website](https://cloudcoresoft.com/)
