param([string]$AppExe, [string]$Port, [string]$Fingerprint, [string]$Scratch, [string]$Screenshot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$element = [Windows.Automation.AutomationElement]
$scope = [Windows.Automation.TreeScope]::Descendants
$root = $element::RootElement

function Find($parent, $property, $value) {
    $parent.FindFirst($scope, [Windows.Automation.PropertyCondition]::new($property, $value))
}
function WaitFor($description, [scriptblock]$action) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($process.HasExited) { throw "App closed while waiting for $description." }
        $value = & $action
        if ($null -ne $value) { return $value }
        Start-Sleep -Milliseconds 160
    } while ($timer.Elapsed.TotalSeconds -lt 12)
    throw "Missing UI element or state: $description."
}
function ById($parent, $name) { Find $parent $element::AutomationIdProperty $name }
function Click($control) { $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function SetValue($parent, $field, $value) {
    $control = ById $parent $field
    if (-not $control) { throw "Missing field $field" }
    $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function Dialog($title) {
    $name = [Windows.Automation.PropertyCondition]::new($element::NameProperty, $title)
    $pidFilter = [Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty, $process.Id)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($name, $pidFilter))
    $window = $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
    if (-not $window) { $window = $main.FindFirst($scope, $condition) }
    $window
}
function FileRow($grid, $name) {
    $rows = $grid.FindAll($scope, [Windows.Automation.PropertyCondition]::new(
        $element::ControlTypeProperty, [Windows.Automation.ControlType]::DataItem))
    foreach ($row in $rows) {
        if ($row.Current.Name -ceq $name -or
            $row.Current.Name.StartsWith("FileEntry { Name = $name,", [StringComparison]::Ordinal)) { return $row }
    }
    $node = Find $grid $element::NameProperty $name
    $walker = [Windows.Automation.TreeWalker]::RawViewWalker
    while ($node -and $node.Current.ControlType -ne [Windows.Automation.ControlType]::DataItem) {
        $node = $walker.GetParent($node)
    }
    $node
}
function Capture($window, $path) {
    Add-Type -AssemblyName System.Drawing
    if (-not ('WorkspaceCapture' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WorkspaceCapture {
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr device, uint flags);
    [DllImport("user32.dll")]
    public static extern IntPtr GetDlgItem(IntPtr dialog, int controlId);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeData { public int Attribute; public IntPtr Data; public UIntPtr Size; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowCompositionAttribute(IntPtr window, ref AttributeData data);
    public static int ReadAccentState(IntPtr window) {
        var buffer = Marshal.AllocHGlobal(16);
        try {
            var data = new AttributeData { Attribute = 19, Data = buffer, Size = (UIntPtr)16 };
            return GetWindowCompositionAttribute(window, ref data) ? Marshal.ReadInt32(buffer) : -1;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
'@
    }
    $bounds = $window.Current.BoundingRectangle
    if ([Environment]::OSVersion.Version.Build -lt 22000) {
        $state = [WorkspaceCapture]::ReadAccentState([IntPtr]$window.Current.NativeWindowHandle)
        Write-Output "Windows 10 accent state for $($window.Current.Name): $state"
    }
    $bitmap = New-Object Drawing.Bitmap([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (-not [WorkspaceCapture]::PrintWindow([IntPtr]$window.Current.NativeWindowHandle, $dc, 2)) {
                throw 'Could not capture the CloudCore SFTP window.'
            }
        }
        finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}
function OpenSiteManager {
    Click (ById $main 'ConnectButton')
    WaitFor 'site manager' { Dialog 'Site Manager' }
}
function PickSite($window, $name) {
    $list = ById $window 'Sites'
    $item = WaitFor 'saved profile in list' { Find $list $element::NameProperty $name }
    $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

$process = Start-Process -FilePath $AppExe -WorkingDirectory (Split-Path -Parent $AppExe) -PassThru
try {
    $main = WaitFor 'main window' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $element::FromHandle($process.MainWindowHandle) }
    }
    $source = Join-Path $Scratch 'ui-files'
    New-Item -Path $source -ItemType Directory | Out-Null
    Set-Content -LiteralPath (Join-Path $source 'ui-file.txt') -Value 'CloudCore UI smoke' -Encoding ASCII
    foreach ($name in 'Backups','Images','Site assets','Updates') {
        New-Item -Path (Join-Path $source $name) -ItemType Directory | Out-Null
    }
    foreach ($name in 'index.html','release-notes.txt','site.css') {
        Set-Content -LiteralPath (Join-Path $source $name) -Value 'Test data only' -Encoding ASCII
    }
    $panel = ById $main 'QueuePanel'
    $expand = $panel.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) {
        throw 'The queue should start collapsed.'
    }
    $dialog = OpenSiteManager
    if (-not (ById $dialog 'Sites')) { throw 'Saved sites selector missing.' }
    $selector = ById $dialog 'ProtocolSelector'
    $protocolPopup = $selector.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $protocolPopup.Expand()
    foreach ($label in 'SFTP', 'SCP', 'FTP', 'FTPS (explicit TLS)', 'WebDAV', 'Amazon S3') {
        $null = WaitFor "$label protocol option" { Find $selector $element::NameProperty $label }
    }
    $protocolPopup.Collapse()
    if ((ById $dialog 'ProtocolBadge').Current.Name -ne 'SFTP') { throw 'Expected SFTP as the initial protocol.' }
    $profileName = "Local demo $Port"
    SetValue $dialog 'SiteName' $profileName
    SetValue $dialog 'Host' '127.0.0.1'
    SetValue $dialog 'Port' $Port
    SetValue $dialog 'Username' 'fixture'
    SetValue $dialog 'Secret' 'test-password'
    Click (ById $dialog 'SaveButton')
    $null = WaitFor 'saved before login' {
        $status = (ById $dialog 'ErrorText').Current.Name
        if ($status -like 'Saved*') { $status }
    }
    $store = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CloudCoreSoft/CloudCore SFTP/sites.json'
    $profiles = ConvertFrom-Json -InputObject (Get-Content -Raw -LiteralPath $store)
    $saved = @($profiles) | Where-Object Name -CEQ $profileName
    if ($saved.Host -ne '127.0.0.1' -or $saved.Port -ne [int]$Port -or $saved.Fingerprint -ne '' -or
        (($saved.PSObject.Properties.Name | Sort-Object) -join ',') -cne 'Fingerprint,Host,KeyPath,Name,Port,Protocol,Region,User') {
        throw 'Saved profile did not contain only the expected local connection settings.'
    }
    Click (ById $dialog 'CloseButton')
    $null = WaitFor 'site manager closed' { if (-not (Dialog 'Site Manager')) { 'Closed' } }
    $dialog = OpenSiteManager
    PickSite $dialog $profileName
    if ($Screenshot) {
        Capture $dialog (Join-Path (Split-Path -Parent $Screenshot) 'site-manager-1.5.0.png')
    }
    $advanced = ById $dialog 'AdvancedOptions'
    $advancedPanel = $advanced.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($advancedPanel.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) {
        throw 'Advanced options must start collapsed.'
    }
    foreach ($field in 'KeyPath', 'Fingerprint') {
        $control = ById $dialog $field
        if ($control -and -not $control.Current.IsOffscreen) { throw "Unexpected visible field: $field." }
    }
    $advancedPanel.Expand()
    $null = WaitFor 'advanced SSH fields' {
        $keyPath = ById $dialog 'KeyPath'
        $fingerprintInput = ById $dialog 'Fingerprint'
        if ($keyPath -and $fingerprintInput -and -not $keyPath.Current.IsOffscreen -and
            -not $fingerprintInput.Current.IsOffscreen) { 'Visible' }
    }
    SetValue $dialog 'Host' '127.0.0.1'
    SetValue $dialog 'Port' $Port
    SetValue $dialog 'Username' 'fixture'
    SetValue $dialog 'Fingerprint' 'SHA256:invalid'
    $advancedPanel.Collapse()
    Click (ById $dialog 'LoginButton')
    $null = WaitFor 'invalid fingerprint reopens advanced options' {
        if ($advancedPanel.Current.ExpandCollapseState -eq [Windows.Automation.ExpandCollapseState]::Expanded) { 'Visible' }
    }
    SetValue $dialog 'Fingerprint' ''
    $advancedPanel.Collapse()
    SetValue $dialog 'Secret' 'test-password'

    function OpenTrustReview {
        Click (ById $dialog 'LoginButton')
        $review = WaitFor 'first-connection key review' { Dialog 'Verify server identity' }
        $offered = ById $review 'OfferedFingerprint'
        if ($offered.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $Fingerprint) {
            throw 'Displayed fingerprint did not match the fixture key.'
        }
        $review
    }
    $review = OpenTrustReview
    Click (ById $review 'CancelTrust')
    $null = WaitFor 'cancellation preserves connection form' {
        if ((ById $dialog 'ErrorText').Current.Name -eq 'Server key approval was cancelled.') { 'Ready' }
    }
    $review = OpenTrustReview
    Click (ById $review 'TrustButton')
    $null = WaitFor 'connected server' {
        $button = ById $main 'ConnectButton'
        if ($button.Current.Name -eq 'Disconnect' -and $button.Current.IsEnabled) { 'Connected' }
    }
    SetValue $main 'LocalPath' $source
    Click (ById $main 'LocalGo')
    $local = ById $main 'LocalFiles'
    $null = WaitFor 'local folder open' {
        if ($local.Current.IsEnabled -and (ById $main 'StatusText').Current.Name -eq 'Local folder opened.') { 'Open' }
    }
    $row = WaitFor 'local file row' { FileRow $local 'ui-file.txt' }
    SetValue $main 'RemotePath' '/files'
    Click (ById $main 'RemoteGo')
    $null = WaitFor 'server folder navigation' {
        if ($local.Current.IsEnabled -and (ById $main 'StatusText').Current.Name -eq 'Server folder opened.') { 'Ready' }
    }
    $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $upload = WaitFor 'enabled Upload' {
        $button = ById $main 'UploadButton'
        if ($button.Current.IsEnabled) { $button }
    }
    Click $upload
    $null = WaitFor 'server-side file uploaded by UI' {
        if (Test-Path -LiteralPath (Join-Path $Scratch 'sftp/files/ui-file.txt')) { 'Uploaded' }
    }
    $queue = ById $main 'TransferQueue'
    $null = WaitFor 'completed transfer in queue' { Find $queue $element::NameProperty 'Complete' }
    if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Expanded) {
        throw 'The queue should expand when a transfer starts.'
    }
    $expand.Collapse()
    (ById $main 'RemotePath').SetFocus()
    Start-Sleep -Milliseconds 450
    if ($Screenshot) { Capture $main $Screenshot }
    $downloadFolder = Join-Path $Scratch 'ui-download'
    New-Item -Path $downloadFolder -ItemType Directory | Out-Null
    SetValue $main 'LocalPath' $downloadFolder
    Click (ById $main 'LocalGo')
    $remote = ById $main 'RemoteFiles'
    $remoteRow = WaitFor 'remote file after changing the local folder' {
        if ($remote.Current.IsEnabled -and (ById $main 'StatusText').Current.Name -eq 'Local folder opened.') {
            FileRow $remote 'ui-file.txt'
        }
    }
    $remoteRow.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Click (ById $main 'DownloadButton')
    $null = WaitFor 'download from server panel' {
        $output = Join-Path $downloadFolder 'ui-file.txt'
        if ((Test-Path -LiteralPath $output) -and (Get-Content -LiteralPath $output) -ceq 'CloudCore UI smoke') { 'Done' }
    }
    $profiles = ConvertFrom-Json -InputObject (Get-Content -Raw -LiteralPath $store)
    $saved = @($profiles) | Where-Object Name -CEQ $profileName
    if ($saved.Fingerprint -cne $Fingerprint) { throw 'Verified key was not stored for the saved site.' }
    $button = WaitFor 'disconnect command' {
        $control = ById $main 'ConnectButton'
        if ($control.Current.IsEnabled) { $control }
    }
    Click $button
    $null = WaitFor 'disconnected' {
        $control = ById $main 'ConnectButton'
        if ($control.Current.IsEnabled -and (ById $main 'ServerText').Current.Name -eq 'Disconnected') { 'Disconnected' }
    }
    $dialog = OpenSiteManager
    PickSite $dialog $profileName
    Click (ById $dialog 'RemoveButton')
    $confirmation = WaitFor 'remove confirmation' { Dialog 'Remove saved site' }
    $yesButton = [WorkspaceCapture]::GetDlgItem([IntPtr]$confirmation.Current.NativeWindowHandle, 6)
    if ($yesButton -eq [IntPtr]::Zero -or
        -not [WorkspaceCapture]::PostMessage($yesButton, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Could not confirm removal of the disposable test profile.'
    }
    $null = WaitFor 'temporary site removed' {
        if ((ById $dialog 'ErrorText').Current.Name -like 'Removed*') { 'Removed' }
    }
    Click (ById $dialog 'CloseButton')
    Write-Output 'Verified save before login, reopening the saved site, key review and persistence, upload/download, and confirmed profile removal.'
}
catch {
    if ($main -and $Screenshot -and -not $process.HasExited) {
        try {
            Capture $main (Join-Path (Split-Path -Parent $Screenshot) 'workspace-check.png')
            if ($local) {
                $local.FindAll($scope, [Windows.Automation.Condition]::TrueCondition) | Select-Object -First 65 |
                    ForEach-Object { "$($_.Current.ControlType.ProgrammaticName): $($_.Current.Name)" }
            }
        } catch { Write-Verbose "Failed to capture diagnostic window: $_" }
    }
    throw
}
finally {
    if (-not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
