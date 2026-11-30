$ErrorActionPreference = 'Stop'
$request = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encodedRequest)) | ConvertFrom-Json
try {
    if (-not (Get-Command New-NetQosPolicy -ErrorAction SilentlyContinue)) {
        if ($request.clearOwned) { exit 0 }
        exit 51
    }
    if ($request.clearOwned) {
        Get-NetQosPolicy -PolicyStore localhost | Where-Object Name -match '^CloudCoreSoft\.ITM\.[A-F0-9]{64}$' |
            ForEach-Object { Remove-NetQosPolicy -Name $_.Name -PolicyStore localhost -Confirm:$false }
        exit 0
    }
    $policy = Get-NetQosPolicy -PolicyStore localhost | Where-Object Name -eq $request.name
    if ($policy -and $policy.AppPathNameMatchCondition -ine $request.path) { exit 52 }
    if (-not $request.bitsPerSecond) {
        if ($policy) { Remove-NetQosPolicy -Name $request.name -PolicyStore localhost -Confirm:$false }
    } elseif ($policy) {
        Set-NetQosPolicy -Name $request.name -PolicyStore localhost -ThrottleRateActionBitsPerSecond $request.bitsPerSecond
    } else {
        New-NetQosPolicy -Name $request.name -PolicyStore localhost -AppPathNameMatchCondition $request.path `
            -ThrottleRateActionBitsPerSecond $request.bitsPerSecond | Out-Null
    }
    exit 0
} catch { exit 53 }
