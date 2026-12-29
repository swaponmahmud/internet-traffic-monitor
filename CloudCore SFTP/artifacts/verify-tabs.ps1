param([string]$AppExe, [string]$PortA, [string]$FingerprintA, [string]$PortB, [string]$FingerprintB,
      [string]$Scratch, [string]$Screenshot)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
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
        Start-Sleep -Milliseconds 120
    } while ($timer.Elapsed.TotalSeconds -lt 11)
    throw "Missing UI element or state: $description."
}
function ById($parent, $name) { Find $parent $element::AutomationIdProperty $name }
function Click($control) { $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function ReadValue($control) { $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }
function FileDigest([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [Convert]::ToBase64String($sha.ComputeHash($stream)) }
    finally { $sha.Dispose(); $stream.Dispose() }
}
function SetValue($parent, $id, $value) {
    $control = ById $parent $id
    $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}
function SiteManager {
    $name = [Windows.Automation.PropertyCondition]::new($element::NameProperty, 'Site Manager')
    $pidFilter = [Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty, $process.Id)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($name, $pidFilter))
    $dialog = $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
    if (-not $dialog) { $dialog = $main.FindFirst($scope, $condition) }
    $dialog
}
function Tab($name) {
    $isTab = [Windows.Automation.PropertyCondition]::new($element::ControlTypeProperty, [Windows.Automation.ControlType]::TabItem)
    $withName = [Windows.Automation.PropertyCondition]::new($element::NameProperty, $name)
    $condition = [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]@($isTab, $withName))
    $main.FindFirst($scope, $condition)
}
function SelectTab($name) {
    $tab = WaitFor "tab $name" { Tab $name }
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Login($name, $hostName, $port, $fingerprint) {
    $dialog = WaitFor "$name Site Manager" { SiteManager }
    SetValue $dialog 'SiteName' $name
    SetValue $dialog 'Host' $hostName
    SetValue $dialog 'Port' $port
    SetValue $dialog 'Username' 'fixture'
    SetValue $dialog 'Secret' 'test-password'
    (ById $dialog 'AdvancedOptions').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $null = WaitFor 'fingerprint input' {
        $field = ById $dialog 'Fingerprint'
        if ($field -and -not $field.Current.IsOffscreen) { $field }
    }
    SetValue $dialog 'Fingerprint' $fingerprint
    Click (ById $dialog 'LoginButton')
    $null = WaitFor "$name connected tab" {
        $tab = Tab $name
        $button = ById $main 'ConnectButton'
        if ($tab -and $button -and $button.Current.Name -eq 'Disconnect' -and $button.Current.IsEnabled) { $tab }
    }
}
function Go($pathId, $buttonId, $path, $status) {
    SetValue $main $pathId $path
    Click (ById $main $buttonId)
    $null = WaitFor "$pathId opened $path" {
        if ((ById $main 'StatusText').Current.Name -eq $status -and (ById $main $buttonId).Current.IsEnabled) { 'Open' }
    }
}
function SelectFile($gridId, $name) {
    $grid = ById $main $gridId
    $row = WaitFor "$gridId row $name" {
        $test = [Windows.Automation.PropertyCondition]::new($element::ControlTypeProperty, [Windows.Automation.ControlType]::DataItem)
        foreach ($item in $grid.FindAll($scope, $test)) {
            if ($item.Current.Name -ceq $name -or $item.Current.Name.StartsWith("FileEntry { Name = $name,", [StringComparison]::Ordinal)) {
                return $item
            }
        }
    }
    $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function CaptureWorkspace {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TabWindowCapture {
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr device, uint flags);
}
'@
    $bounds = $main.Current.BoundingRectangle
    $bitmap = New-Object Drawing.Bitmap([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (-not [TabWindowCapture]::PrintWindow([IntPtr]$main.Current.NativeWindowHandle, $dc, 2)) {
                throw 'Could not capture the tab workspace.'
            }
        } finally { $graphics.ReleaseHdc($dc) }
        $bitmap.Save($Screenshot, [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$process = Start-Process -FilePath $AppExe -WorkingDirectory (Split-Path -Parent $AppExe) -PassThru
try {
    $main = WaitFor 'main window' {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $element::FromHandle($process.MainWindowHandle) }
    }
    $localA = (New-Item -ItemType Directory -Path (Join-Path $Scratch 'local-a')).FullName
    $localB = (New-Item -ItemType Directory -Path (Join-Path $Scratch 'local-b')).FullName
    $fileA = Join-Path $localA 'project.bin'
    $fileB = Join-Path $localB 'release.txt'
    $payload = New-Object byte[] 245001
    [System.Random]::new(42).NextBytes($payload)
    [IO.File]::WriteAllBytes($fileA, $payload)
    [IO.File]::WriteAllText($fileB, 'Only this server should receive the release.')

    $button = WaitFor 'first connect command' {
        $control = ById $main 'ConnectButton'
        if ($control -and $control.Current.IsEnabled) { $control }
    }
    Click $button
    Login 'Host A' '127.0.0.1' $PortA $FingerprintA
    Go 'LocalPath' 'LocalGo' $localA 'Local folder opened.'
    Go 'RemotePath' 'RemoteGo' '/projects' 'Server folder opened.'
    SelectFile 'LocalFiles' 'project.bin'
    Click (ById $main 'UploadButton')
    $null = WaitFor 'first host has an in-progress upload' {
        if (Test-Path -LiteralPath (Join-Path $Scratch 'first-blocked')) { 'Blocked' }
    }

    Click (ById $main 'NewTabButton')
    Login 'Host B' '127.0.0.2' $PortB $FingerprintB
    Go 'LocalPath' 'LocalGo' $localB 'Local folder opened.'
    Go 'RemotePath' 'RemoteGo' '/releases' 'Server folder opened.'
    SelectFile 'LocalFiles' 'release.txt'
    Click (ById $main 'UploadButton')
    $remoteB = Join-Path $Scratch 'server-b/releases/release.txt'
    $null = WaitFor 'second host uploaded while first is blocked' {
        if ((Test-Path -LiteralPath $remoteB) -and (ById $main 'ConnectButton').Current.IsEnabled) { 'Uploaded' }
    }
    $remoteA = Join-Path $Scratch 'server-a/projects/project.bin'
    if (Test-Path -LiteralPath $remoteA) { throw 'The first transfer unexpectedly completed.' }

    SelectTab 'Host A'
    $null = WaitFor 'restored first workspace' {
        $local = ById $main 'LocalPath'
        $remote = ById $main 'RemotePath'
        if ($local -and $remote -and (ReadValue $local) -eq $localA -and (ReadValue $remote) -eq '/projects') { 'Restored' }
    }
    $closeA = Find $main $element::NameProperty 'Close tab: Host A'
    if (-not $closeA -or $closeA.Current.IsEnabled) { throw 'A busy tab should expose a disabled close button.' }
    New-Item -Path (Join-Path $Scratch 'allow-first') -ItemType File | Out-Null
    $null = WaitFor 'first upload completes after switching tabs' {
        if ((Test-Path -LiteralPath $remoteA) -and (ById $main 'ConnectButton').Current.IsEnabled) { 'Uploaded' }
    }
    if ((FileDigest $fileA) -cne (FileDigest $remoteA) -or
        (FileDigest $fileB) -cne (FileDigest $remoteB) -or
        (Test-Path -LiteralPath (Join-Path $Scratch 'server-a/projects/release.txt')) -or
        (Test-Path -LiteralPath (Join-Path $Scratch 'server-b/releases/project.bin'))) {
        throw 'Transfers were mixed between sessions or file content changed.'
    }
    SelectTab 'Host B'
    $null = WaitFor 'restored second workspace' {
        $local = ById $main 'LocalPath'
        $remote = ById $main 'RemotePath'
        if ($local -and $remote -and (ReadValue $local) -eq $localB -and (ReadValue $remote) -eq '/releases') { 'Restored' }
    }
    CaptureWorkspace
    Click (Find $main $element::NameProperty 'Close tab: Host B')
    $null = WaitFor 'first connection persists after second tab closes' {
        if (-not (Tab 'Host B') -and (Tab 'Host A') -and
            (ById $main 'ConnectButton').Current.Name -eq 'Disconnect') { 'Still connected' }
    }
    Click (ById $main 'RemoteUp')
    $null = WaitFor 'retained first connection can browse' {
        if ((ReadValue (ById $main 'RemotePath')) -eq '/') { 'Browsed' }
    }
    Click (Find $main $element::NameProperty 'Close tab: Host A')
    $null = WaitFor 'closing the last tab restores a blank tab' {
        if (Tab 'New connection') { 'Blank' }
    }
    'Verified two independent SSH logins, background transfer, restored folders, and closing one tab without disconnecting the other.'
} finally {
    if (-not $process.HasExited) {
        $null = $process.CloseMainWindow()
        if (-not $process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
