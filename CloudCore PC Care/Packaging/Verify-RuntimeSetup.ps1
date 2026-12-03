[CmdletBinding()]
param([string]$RuntimeInstallerPath)

$ErrorActionPreference = 'Stop'

function Assert-RuntimeSetup {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

$online = Join-Path $PSScriptRoot 'Online'
[xml]$source = Get-Content -LiteralPath (Join-Path $online 'Bundle.wxs') -Raw
[xml]$theme = Get-Content -LiteralPath (Join-Path $online 'SetupTheme.xml') -Raw
$wix = [System.Xml.XmlNamespaceManager]::new($source.NameTable)
$wix.AddNamespace('wix', 'http://wixtoolset.org/schemas/v4/wxs')
$wix.AddNamespace('bal', 'http://wixtoolset.org/schemas/v4/wxs/bal')
$wix.AddNamespace('netfx', 'http://wixtoolset.org/schemas/v4/wxs/netfx')
$thm = [System.Xml.XmlNamespaceManager]::new($theme.NameTable)
$thm.AddNamespace('thm', 'http://wixtoolset.org/schemas/v4/thmutil')

$bundle = $source.SelectSingleNode('/wix:Wix/wix:Bundle', $wix)
Assert-RuntimeSetup ($null -ne $bundle) 'The CloudCore PC Care Burn bundle is required.'
$ba = $bundle.SelectSingleNode('wix:BootstrapperApplication/bal:WixStandardBootstrapperApplication', $wix)
Assert-RuntimeSetup ($null -ne $ba -and [string]$ba.ThemeFile -clike '*SetupTheme.xml') 'Setup must use the runtime-aware theme.'

$search = $bundle.SelectSingleNode('netfx:DotNetCoreSearch[@Variable="DesktopRuntimeVersion"]', $wix)
Assert-RuntimeSetup ($null -ne $search -and $search.RuntimeType -ceq 'desktop' -and
    $search.Platform -ceq 'x64' -and $search.MajorVersion -ceq '10') 'Setup must detect .NET Desktop Runtime 10 for x64.'
$minimum = $bundle.SelectSingleNode('wix:Variable[@Name="RequiredDesktopRuntimeVersion"]', $wix)
Assert-RuntimeSetup ($null -ne $minimum -and $minimum.Type -ceq 'version' -and
    $minimum.Value -ceq '$(var.MinimumRuntime)') 'Setup must use the application minimum compatible runtime.'

$chain = $bundle.SelectNodes('wix:Chain/*', $wix)
Assert-RuntimeSetup ($chain.Count -eq 2 -and $chain.Item(0).Id -ceq 'MicrosoftDesktopRuntime' -and
    $chain.Item(1).Id -ceq 'CloudCorePcCare') 'The runtime package must run before the app package.'
$runtime = $chain.Item(0)
$predicate = 'DesktopRuntimeVersion >= RequiredDesktopRuntimeVersion'
Assert-RuntimeSetup ($runtime.LocalName -ceq 'ExePackage' -and $runtime.DetectCondition -ceq $predicate -and
    $runtime.Vital -ceq 'yes' -and $runtime.PerMachine -ceq 'yes') 'Setup must skip compatible runtimes and require a successful prerequisite install.'
$payload = $runtime.SelectSingleNode('wix:ExePackagePayload', $wix)
Assert-RuntimeSetup ($null -ne $payload) 'The runtime must be defined as a separately downloaded payload.'
$download = [uri]$payload.DownloadUrl
$file = [string]$payload.Name
$runtimeFile = [regex]::Match($file, '^windowsdesktop-runtime-(10\.0\.\d+)-win-x64\.exe$')
Assert-RuntimeSetup ($runtimeFile.Success -and $download.IsAbsoluteUri -and $download.Scheme -ceq 'https' -and
    $download.Host -ceq 'builds.dotnet.microsoft.com' -and $download.IsDefaultPort -and
    -not $download.UserInfo -and -not $download.Query -and -not $download.Fragment -and
    $download.AbsolutePath -ceq "/dotnet/WindowsDesktop/$($runtimeFile.Groups[1].Value)/$file" -and
    $payload.Size -match '^[1-9]\d*$' -and $payload.Hash -match '^[a-f0-9]{128}$') 'Setup must verify a pinned Microsoft HTTPS x64 Desktop Runtime payload.'

$install = $theme.SelectSingleNode('/thm:Theme/thm:Window/thm:Page[@Name="Install"]', $thm)
Assert-RuntimeSetup ($null -ne $install) 'The Setup Install page is missing.'
$button = $install.SelectSingleNode('thm:Button[@Name="InstallButton"]', $thm)
Assert-RuntimeSetup ($null -ne $button -and $button.SelectNodes('thm:*[local-name() != "Text"]', $thm).Count -eq 0 -and
    -not $button.VisibleCondition -and -not $button.EnableCondition) 'Both labels must use the enabled WixStdBA Install action.'
$buttonText = $button.SelectNodes('thm:Text', $thm)
Assert-RuntimeSetup ($buttonText.Count -eq 2 -and -not $buttonText.Item(0).Condition -and
    $buttonText.Item(0).InnerText.Trim() -ceq 'Download runtime and install' -and
    $buttonText.Item(1).Condition -ceq $predicate -and $buttonText.Item(1).InnerText.Trim() -ceq 'Install') 'Setup button labels must match the actual runtime check.'
$requirement = $install.SelectSingleNode('thm:Label[@Name="RuntimeRequirement"]', $thm)
Assert-RuntimeSetup ($null -ne $requirement) 'The Install page must explain the runtime prerequisite.'
$requirementText = $requirement.SelectNodes('thm:Text', $thm)
Assert-RuntimeSetup ($requirementText.Count -eq 2 -and -not $requirementText.Item(0).Condition -and
    $requirementText.Item(0).InnerText -match '\.NET Desktop Runtime 10' -and
    $requirementText.Item(0).InnerText -match 'download' -and
    $requirementText.Item(1).Condition -ceq $predicate) 'Setup must explain the runtime download only when it is needed.'

$failure = $theme.SelectSingleNode('/thm:Theme/thm:Window/thm:Page[@Name="Failure"]', $thm)
Assert-RuntimeSetup ($null -ne $failure -and
    $null -ne $failure.SelectSingleNode('*[@Name="FailureMessageText"]') -and
    $null -ne $failure.SelectSingleNode('*[@Name="FailureLogFileLink"]') -and
    $failure.InnerText -match 'retry|run Setup again|reopen Setup') 'Setup must show a useful error, include its log, and explain how to retry.'

if ($RuntimeInstallerPath) {
    $fileOnDisk = Get-Item -LiteralPath $RuntimeInstallerPath
    $sha512 = (Get-FileHash -LiteralPath $fileOnDisk.FullName -Algorithm SHA512).Hash
    Assert-RuntimeSetup ($fileOnDisk.Length -eq [long]$payload.Size -and
        $sha512 -ieq $payload.Hash) 'The runtime fixture does not match the pinned size and SHA-512.'
    Write-Output 'PASS: local Microsoft runtime fixture matches its pinned size and SHA-512.'
}

Write-Output 'PASS: static runtime setup checks for both labels, prerequisite order, verification pinning, and failure recovery.'
Write-Output 'This does not execute Setup or replace either Windows guest installation test.'
