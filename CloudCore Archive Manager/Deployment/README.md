# Include CloudCore in a Windows reference image

Prepare CloudCore Archive Manager on a fresh x64 Windows reference installation if you want new users to open archives in CloudCore at first sign-in. Extract the CloudCore deployment ZIP to a folder on the reference machine. It contains `Prepare-ReferenceImage.ps1` and the matching `Setup.exe`.

## Prepare the reference installation

1. From the Windows first-run setup screen, press **Ctrl+Shift+F3** to enter Audit Mode. Finish installing other apps that belong in the image and let Windows finish provisioning its inbox apps before collecting default associations. If you supply an existing baseline XML, use a complete export from the same Windows release. [Microsoft's Audit Mode guide](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/boot-windows-to-audit-mode-or-oobe?view=windows-11) · [Microsoft's association export guidance](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/export-or-import-default-application-associations?view=windows-11)
2. Open 64-bit **Windows PowerShell** as administrator. In the folder where you extracted the ZIP, preview the actions and then run the preparation command. Setup requires internet access when it needs to download the verified x64 Microsoft .NET Desktop Runtime 10.

   ```powershell
   .\Prepare-ReferenceImage.ps1 -Apply -WhatIf
   .\Prepare-ReferenceImage.ps1 -Apply
   ```

3. After confirmation, the script saves the DISM export, runs Setup in all-users mode, and checks the registered archive handlers. To preserve defaults omitted by the user export, the script fills missing entries from the image's existing OEM association file when present. Use `-BaseAssociations` to provide a complete baseline instead. The script merges CloudCore's associations into the baseline and imports the result with DISM. The baseline files, `CloudCore-DefaultAssociations.xml`, `Setup.log`, and `DISM.log` go to a temporary folder by default. Use `-OutputDirectory` to save them with your deployment records. To inspect the imported associations, run `DISM.exe /Online /Get-DefaultAppAssociations`. [Microsoft's DISM association commands](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-default-application-association-servicing-command-line-options?view=windows-11)

4. Finish preparing and capturing the reference image through your Windows deployment workflow. Deploy a test copy, complete Windows first-run setup, and sign in with a fresh user account. Double-click sample `.rar`, `.zip`, `.7z`, and `.iso` files to verify that CloudCore opens them. [Microsoft's image preparation and deployment examples](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/boot-windows-to-audit-mode-or-oobe?view=windows-11#deployment-examples)

From a source checkout, build Setup first. From the CloudCore Archive Manager project folder, the script is `.\Deployment\Prepare-ReferenceImage.ps1` and the matching `-SetupPath` is `.\artifacts\setup\Setup.exe`.

### Windows PowerShell execution policy

If the local execution policy blocks the script, verify the bundle's source before running it. Use `Unblock-File` on the verified script if Windows marked the extracted file as downloaded. The `-ExecutionPolicy` parameter below applies `RemoteSigned` to this PowerShell process. Organization Group Policy still takes precedence. [Microsoft's execution policy guidance](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_execution_policies?view=powershell-5.1)

```powershell
Unblock-File -LiteralPath .\Prepare-ReferenceImage.ps1
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Prepare-ReferenceImage.ps1 -Apply -SetupPath .\Setup.exe
```

## Preview a baseline merge

Use a complete baseline XML and the extensions to include. After confirmation, this command writes a candidate `CloudCore-DefaultAssociations.xml` for review.

```powershell
.\Prepare-ReferenceImage.ps1 -BaseAssociations .\WindowsBaseline.xml -Extensions '.rar','.zip','.7z','.iso' -OutputDirectory .\CloudCoreImagePrep
```

## Update a shared installation

Run `Setup.exe /ALLUSERS` from an elevated prompt to update CloudCore in an image prepared with this workflow. Windows applies the imported associations when each user signs in for the first time. For existing user profiles, use **Settings → Apps → Default apps** to select CloudCore. [Microsoft's first-sign-in behavior](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism-default-application-association-servicing-command-line-options?view=windows-11#import-defaultappassociations)
