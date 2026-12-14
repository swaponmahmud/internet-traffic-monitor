param(
    [string]$PackageDirectory = (Join-Path $PSScriptRoot '..\bin\windows'),
    [ValidateSet('10','11')][string]$Expected,
    [switch]$KeepInstalled
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$os = Get-CimInstance Win32_OperatingSystem
Write-Host "Testing $($os.Caption) build $($os.BuildNumber)"
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 10240) { throw 'A Windows client is required.' }
$actual = if ([int]$os.BuildNumber -ge 22000) {'11'} else {'10'}
if ($Expected -and $actual -ne $Expected) { throw "Expected Windows $Expected" }
$base = Join-Path $env:LOCALAPPDATA 'Programs\CloudCore NetFlow Monitor'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CloudCoreNetFlowMonitor'
$exe = Join-Path $base 'CloudCoreNetFlow.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'CloudCore NetFlow Monitor.lnk'
$startLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'CloudCore NetFlow Monitor.lnk'
if ((Test-Path -LiteralPath $base) -or (Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $startLink)) {
    throw 'Use a clean profile for the installer smoke test. An existing installation was detected.'
}
$setup = (Get-Item -LiteralPath (Join-Path $PackageDirectory 'Setup.exe')).FullName
$portable = (Get-Item -LiteralPath (Join-Path $PackageDirectory 'CloudCoreNetFlow.exe')).FullName
foreach ($f in @($setup,$portable)) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($f)
    if ($info.CompanyName -cne 'CloudCoreSoft' -or $info.ProductName -cne 'CloudCore NetFlow Monitor') {throw 'Wrong PE publisher or title'}
    Write-Host "$($info.OriginalFilename) $($info.ProductVersion) $($info.CompanyName) SHA256=$((Get-FileHash -LiteralPath $f).Hash)"
}
$p = Start-Process -FilePath $setup -ArgumentList '/S' -Wait -WindowStyle Hidden -PassThru
if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw 'Setup did not install the executable.' }
if ((Get-ItemProperty -LiteralPath $reg).Publisher -cne 'CloudCoreSoft') {throw 'Wrong installed publisher'}
if (!(Test-Path -LiteralPath $shortcut) -or !(Test-Path -LiteralPath $startLink)) {throw 'Missing shortcut'}
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $portable).Hash) {throw 'Payload mismatch'}
$before = $env:LOCALAPPDATA
$env:LOCALAPPDATA = Join-Path ([IO.Path]::GetTempPath()) ('ccflow-test-' + [guid]::NewGuid().ToString('N'))
$stateFile = Join-Path $env:LOCALAPPDATA 'CloudCoreSoft\NetFlowMonitor\running.json'
$app = $null
try {
    foreach ($pass in 1,2) {
        $app = Start-Process -FilePath $exe -ArgumentList '--no-browser' -WindowStyle Hidden -PassThru
        for ($i=0; $i -lt 150 -and !(Test-Path -LiteralPath $stateFile); $i++) {
            if ($app.HasExited) { throw 'Early termination' }
            Start-Sleep -Milliseconds 120
        }
        $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
        $url = "http://127.0.0.1:$($state.Port)"
        $headers = @{'X-CloudCore-Action'='desktop'; Origin=$url}
        $web = New-Object Microsoft.PowerShell.Commands.WebRequestSession
        $null = Invoke-WebRequest -UseBasicParsing -Uri "$url/login" -Method Post -Headers $headers -Body $state.Key -ContentType 'text/plain' -WebSession $web
        $page = Invoke-WebRequest -UseBasicParsing -Uri "$url/" -WebSession $web
        foreach ($label in @('Publisher: CloudCoreSoft','https://cloudcoresoft.com/','>About</button>','Windows x64','id="setupDialog"')) {
            if (!$page.Content.Contains($label)) { throw "Missing text $label" }
        }
        $stats = Invoke-RestMethod -Uri "$url/api/status" -WebSession $web
        if ($stats.publisher -cne 'CloudCoreSoft') { throw 'API publisher mismatch' }
        $second = Start-Process -FilePath $exe -ArgumentList '--no-browser' -WindowStyle Hidden -PassThru
        if (!$second.WaitForExit(10000) -or $second.ExitCode -ne 0 -or $app.HasExited) {throw 'Single-instance guard failed'}
        $null = Invoke-WebRequest -UseBasicParsing -Uri "$url/desktop/quit" -Method Post -Headers $headers -WebSession $web
        if (!$app.WaitForExit(12000) -or $app.ExitCode -ne 0) {throw 'Shutdown failed'}
        Write-Host "Launch $pass passed, including About, connection form, single instance and quit."
    }
} finally {
    $env:LOCALAPPDATA = $before
    if ($app -and !$app.HasExited) { Stop-Process -InputObject $app }
}
if (!$KeepInstalled) {
    $uninstall = Start-Process -FilePath (Join-Path $base 'Uninstall.exe') -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
    if ($uninstall.ExitCode -ne 0 -or (Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $startLink)) { throw 'Uninstall failed' }
}
Write-Host "Windows $actual verification passed."
