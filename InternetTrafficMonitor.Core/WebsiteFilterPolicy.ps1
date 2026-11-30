$ErrorActionPreference = 'Stop'
$key = 'HKLM:\SOFTWARE\CloudCoreSoft\InternetTrafficMonitor'
$request = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encodedRequest)) | ConvertFrom-Json
$family = @('1.1.1.3', '1.0.0.3', '2606:4700:4700::1113', '2606:4700:4700::1003')

function Read-Plan {
    $value = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if ($value.WebsiteFilter) {
        $plan = $value.WebsiteFilter | ConvertFrom-Json
        if (-not $plan.PSObject.Properties['activityOwner']) { $plan | Add-Member -NotePropertyName activityOwner -NotePropertyValue $null }
        if (-not $plan.PSObject.Properties['activitySession']) { $plan | Add-Member -NotePropertyName activitySession -NotePropertyValue $null }
        if (-not $plan.PSObject.Properties['activityHistory']) { $plan | Add-Member -NotePropertyName activityHistory -NotePropertyValue $null }
        if (-not $plan.PSObject.Properties['manualFilteringPaused']) { $plan | Add-Member -NotePropertyName manualFilteringPaused -NotePropertyValue $false }
        return $plan
    }
    return [pscustomobject]@{ adultEnabled = $false; rules = @(); adapters = @(); activityOwner = $null; activitySession = $null; activityHistory = $null; manualFilteringPaused = $false }
}

function Save-Plan($Plan) {
    if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
    $json = $Plan | ConvertTo-Json -Depth 8 -Compress
    $null = New-ItemProperty -LiteralPath $key -Name WebsiteFilter -Value $json -PropertyType String -Force
}

function Get-StaticDns([string]$Id, [int]$Version) {
    $protocol = if ($Version -eq 4) { 'Tcpip' } else { 'Tcpip6' }
    $path = "HKLM:\SYSTEM\CurrentControlSet\Services\$protocol\Parameters\Interfaces\$Id"
    $static = (Get-ItemProperty -LiteralPath $path -ErrorAction SilentlyContinue).NameServer
    @($static) -split '[,;\s]+' | Where-Object { $_ }
}

function Get-PlanAdapters {
    foreach ($connection in Get-NetIPConfiguration) {
        if ($connection.NetAdapter.Status -ne 'Up' -or
            -not ($connection.IPv4DefaultGateway -or $connection.IPv6DefaultGateway)) { continue }
        $id = ([guid]$connection.NetAdapter.InterfaceGuid).ToString('B')
        $dns = @(Get-DnsClientServerAddress -InterfaceIndex $connection.InterfaceIndex)
        $v4 = @($dns | Where-Object AddressFamily -eq 2 | ForEach-Object ServerAddresses)
        $v6 = @($dns | Where-Object AddressFamily -eq 23 | ForEach-Object ServerAddresses)
        if (-not ($v4.Count -or $v6.Count)) { continue }
        if ($v4 -contains '127.0.0.1' -or $v6 -contains '::1') { throw 'The adapter already uses a local resolver.' }
        [pscustomobject]@{
            id = $id
            suffix = [string](Get-DnsClient -InterfaceIndex $connection.InterfaceIndex).ConnectionSpecificSuffix
            useV4 = $v4.Count -gt 0
            useV6 = $v6.Count -gt 0
            originalV4 = @(Get-StaticDns $id 4)
            originalV6 = @(Get-StaticDns $id 6)
            upstream = @($v4 + $v6)
        }
    }
}

function Set-AdapterDns($Adapter, [bool]$Enable) {
    $interface = Get-NetAdapter -IncludeHidden | Where-Object { [guid]$_.InterfaceGuid -eq [guid]$Adapter.id }
    foreach ($version in @(4, 6)) {
        if (($version -eq 4 -and -not $Adapter.useV4) -or ($version -eq 6 -and -not $Adapter.useV6)) { continue }
        $familyName = if ($version -eq 4) { 'IPv4' } else { 'IPv6' }
        $local = if ($version -eq 4) { '127.0.0.1' } else { '::1' }
        if (-not $interface) {
            if ($Enable -or (Get-StaticDns $Adapter.id $version) -contains $local) {
                throw 'A network adapter became unavailable.'
            }
            continue
        }
        $entry = Get-DnsClientServerAddress -InterfaceIndex $interface.ifIndex -AddressFamily $familyName
        if ($Enable) {
            $entry | Set-DnsClientServerAddress -ServerAddresses @($local)
            $configured = Get-DnsClientServerAddress -InterfaceIndex $interface.ifIndex -AddressFamily $familyName
            if (@($configured.ServerAddresses).Count -ne 1 -or $configured.ServerAddresses -notcontains $local) {
                throw "Windows did not apply the $familyName resolver."
            }
        } elseif ($entry.ServerAddresses -contains $local -or (Get-StaticDns $Adapter.id $version) -contains $local) {
            $original = if ($version -eq 4) { @($Adapter.originalV4) } else { @($Adapter.originalV6) }
            $original = @($original | Where-Object { $_ })
            if ($original.Count) {
                $entry | Set-DnsClientServerAddress -ServerAddresses $original
            } else {
                # Resetting through the DNS Client cmdlet can clear both address families.
                & "$env:WINDIR\System32\netsh.exe" interface ($familyName.ToLowerInvariant()) set dnsservers "name=$($interface.ifIndex)" source=dhcp | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "Windows could not reset the $familyName resolver to automatic." }
            }
            $configured = Get-DnsClientServerAddress -InterfaceIndex $interface.ifIndex -AddressFamily $familyName
            $static = @(Get-StaticDns $Adapter.id $version)
            if ($configured.ServerAddresses -contains $local -or ($static -join ',') -ne ($original -join ',')) {
                throw "Windows did not restore the $familyName resolver."
            }
        }
    }
}

function Restore-Adapters($Adapters) {
    foreach ($adapter in $Adapters) {
        try { Set-AdapterDns $adapter $false }
        catch { $adapter }
    }
}

function Test-Active($Plan) {
    return $Plan.adultEnabled -or (-not $Plan.manualFilteringPaused -and [bool]($Plan.rules | Where-Object { -not $_.allowed }))
}

function Test-FamilyResolver {
    foreach ($server in $family) {
        try {
            $test = Resolve-DnsName -Name 'nudity.testcategory.com.' -Server $server -Type A -DnsOnly -QuickTimeout
            if ($test.IPAddress -notcontains '0.0.0.0') { continue }
            $public = Resolve-DnsName -Name 'example.com.' -Server $server -Type A -DnsOnly -QuickTimeout
            if ($public | Where-Object { $_.IPAddress -and $_.IPAddress -ne '0.0.0.0' }) { return $true }
        } catch {
            # Try the other address or address family.
        }
    }
    return $false
}

function Test-WindowsResolver {
    for ($attempt = 0; $attempt -lt 4; $attempt++) {
        Clear-DnsClientCache -ErrorAction SilentlyContinue
        try {
            $answer = Resolve-DnsName -Name 'web-filter-health.cloudcoresoft.invalid.' -Type A -DnsOnly -NoHostsFile -QuickTimeout
            if ($answer.IPAddress -contains '192.0.2.53') { return $true }
        } catch {
            # Windows can still be refreshing the adapter after the resolver changes.
        }
        Start-Sleep -Milliseconds 450
    }
    return $false
}

$lock = [Threading.Mutex]::new($false, 'Global\CloudCoreSoft.InternetTrafficMonitor.WebsiteFilter')
$locked = $false
try {
    try { $locked = $lock.WaitOne(5000) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { exit 45 }
    if ($request.action -eq 'reset' -and -not (Test-Path -LiteralPath $key)) { exit 0 }

    if ($request.action -eq 'schedule-set') {
        $hours = $request.schedule
        if ($hours.days -lt 1 -or $hours.days -gt 127 -or $hours.startMinutes -lt 0 -or $hours.startMinutes -ge 1440 -or
            $hours.endMinutes -lt 0 -or $hours.endMinutes -ge 1440 -or $hours.startMinutes -eq $hours.endMinutes) { exit 45 }
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try { $owner = $identity.User.Value } finally { $identity.Dispose() }
        if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
        $saved = @{ id = [guid]::NewGuid().ToString(); owner = $owner; days = $hours.days;
            startMinutes = $hours.startMinutes; endMinutes = $hours.endMinutes } | ConvertTo-Json -Compress
        $null = New-ItemProperty -LiteralPath $key -Name WebsiteSchedule -Value $saved -PropertyType String -Force
        exit 0
    }
    if ($request.action -eq 'schedule-clear') {
        Remove-ItemProperty -LiteralPath $key -Name WebsiteSchedule -ErrorAction SilentlyContinue
        Remove-ItemProperty -LiteralPath $key -Name WebsiteScheduleStatus -ErrorAction SilentlyContinue
        if ((Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).WebsiteSchedule) { exit 45 }
        exit 0
    }
    $scheduled = $null
    if ($request.action -in @('scheduled-on', 'scheduled-off')) {
        $saved = (Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).WebsiteSchedule
        if (-not $saved) { exit 0 }
        $scheduled = $saved | ConvertFrom-Json
        if ($scheduled.id -ne $request.scheduleId -or -not $scheduled.owner) { exit 0 }
        $request.action = if ($request.action -eq 'scheduled-on') { 'adult-on' } else { 'adult-off' }
    }

    $old = Read-Plan
    $next = Read-Plan
    switch ($request.action) {
        'adult-on' {
            if ($old.adultEnabled) { exit 0 }
            if (-not (Test-FamilyResolver)) { exit 44 }
            $next.adultEnabled = $true
        }
        'adult-off' {
            $next.adultEnabled = $false
            $next.manualFilteringPaused = $true
        }
        'manual-on' { $next.manualFilteringPaused = $false }
        'reset' {
            $next.adultEnabled = $false
            $next.manualFilteringPaused = $false
            $next.rules = @()
            $next.activityOwner = $null
            $next.activitySession = $null
            $next.activityHistory = $null
        }
        'remove' { $next.rules = @($next.rules | Where-Object domain -ne $request.domain) }
        default {
            if ($request.domain -notmatch '^[a-z0-9-]+(\.[a-z0-9-]+)+$') { exit 40 }
            if ($next.rules | Where-Object domain -eq $request.domain) { exit 41 }
            $next.rules += [pscustomobject]@{
                domain = $request.domain
                includeSubdomains = [bool]$request.subdomains
                allowed = $request.action -eq 'allow'
            }
            if ($request.action -eq 'block') { $next.manualFilteringPaused = $false }
        }
    }

    if ($request.action -eq 'adult-on') {
        # The provisional plan changes DNS routing without recording activity.
        $next.activitySession = $null
    }
    $active = Test-Active $next
    if ($active -and -not (Test-Active $old) -and @($old.adapters).Count) {
        $old.adapters = @(Restore-Adapters $old.adapters)
        Save-Plan $old
        Clear-DnsClientCache -ErrorAction SilentlyContinue
        if ($old.adapters.Count) { exit 47 }
    }
    if ($active -and -not @($old.adapters).Count) {
        $next.adapters = @(Get-PlanAdapters)
        if (-not $next.adapters.Count) { exit 42 }
        Save-Plan $next
        try {
            foreach ($adapter in $next.adapters) { Set-AdapterDns $adapter $true }
            $activation = if (Test-WindowsResolver) { 0 } else { 46 }
        } catch {
            $activation = 45
        }
        if ($activation) {
            $old.adapters = @(Restore-Adapters $next.adapters)
            Save-Plan $old
            Clear-DnsClientCache -ErrorAction SilentlyContinue
            if ($old.adapters.Count) { exit 47 }
            exit $activation
        }
    } elseif (-not $active) {
        # Stop filtering immediately but keep the saved resolvers until restoration is verified.
        Save-Plan $next
        $next.adapters = @(Restore-Adapters $old.adapters)
    }
    if ($request.action -eq 'adult-on') {
        if ($scheduled) {
            $next.activityOwner = $scheduled.owner
        } else {
            $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
            try { $next.activityOwner = $identity.User.Value } finally { $identity.Dispose() }
        }
        $next.activitySession = [guid]::NewGuid().ToString()
        if ($old.activityOwner -ne $next.activityOwner -or -not $old.activityHistory) {
            $next.activityHistory = [guid]::NewGuid().ToString()
        }
    }
    Save-Plan $next
    if ($request.action -eq 'reset') {
        Remove-ItemProperty -LiteralPath "$key\AdultFilterHistory" -Name 'BlockedDomains' -ErrorAction SilentlyContinue
        Remove-ItemProperty -LiteralPath $key -Name WebsiteSchedule -ErrorAction SilentlyContinue
        Remove-ItemProperty -LiteralPath $key -Name WebsiteScheduleStatus -ErrorAction SilentlyContinue
    }
    Clear-DnsClientCache -ErrorAction SilentlyContinue
    if (-not $active) {
        Remove-ItemProperty -LiteralPath $key -Name PrepareWebsiteBlock -ErrorAction SilentlyContinue
        if ($next.adapters.Count) { exit 47 }
    }
    exit 0
} catch {
    exit 45
} finally {
    if ($locked) { $lock.ReleaseMutex() }
    $lock.Dispose()
}
