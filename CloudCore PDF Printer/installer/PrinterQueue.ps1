[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('Register', 'Unregister', 'RollbackRegister', 'RollbackUnregister')]
    [string] $Action,
    [Parameter(Mandatory, Position = 1)][string] $QueueName,
    [Parameter(Mandatory, Position = 2)][string] $Publisher,
    [Parameter(Mandatory, Position = 3)][guid] $ProductCode
)

$ErrorActionPreference = 'Stop'
$driverName = 'Microsoft Print To PDF'
$portName = 'PORTPROMPT:'
$featureName = 'Printing-PrintToPDFServices-Features'
$ownerPrefix = "Managed by ${Publisher} CloudCorePdfPrinter Setup "
$owner = $ownerPrefix + $ProductCode.ToString('B')
$rollbackKey = "HKLM:\SOFTWARE\$Publisher\CloudCorePdfPrinter\SetupRollback"

function Find-Queue {
    Get-Printer -Full | Where-Object Name -eq $QueueName
}

function Test-OwnedQueue($Queue) {
    $null -ne $Queue -and
        $Queue.DriverName -eq $driverName -and
        $Queue.PortName -eq $portName -and
        ([string] $Queue.Comment).StartsWith($ownerPrefix, [StringComparison]::Ordinal)
}

function Test-PdfDriver {
    [bool] (Get-PrinterDriver | Where-Object Name -eq $driverName)
}

function Add-PdfQueue([string] $Comment) {
    Add-Printer -Name $QueueName -DriverName $driverName -PortName $portName -Comment $Comment
    if (-not (Test-OwnedQueue (Find-Queue))) {
        throw "Windows did not register the '$QueueName' print queue."
    }
}

try {
    # Use the inbox module by absolute path in the elevated installer process.
    Import-Module (Join-Path $PSHOME 'Modules\PrintManagement\PrintManagement.psd1')
    $existing = Find-Queue
    switch ($Action) {
        'Register' {
            if ($existing) {
                if (-not (Test-OwnedQueue $existing)) {
                    throw "A printer named '$QueueName' already exists and belongs to another installation. Resolve the name conflict and run Setup again."
                }
                return
            }

            if (-not (Test-PdfDriver)) {
                Import-Module (Join-Path $PSHOME 'Modules\Dism\Dism.psd1')
                $feature = Get-WindowsOptionalFeature -Online -FeatureName $featureName
                if ([string] $feature.State -match 'Pending$') {
                    throw 'Restart Windows to finish configuring Microsoft Print to PDF, then run Setup again.'
                }
                if ($feature.State -ne 'Enabled') {
                    $enabled = Enable-WindowsOptionalFeature -Online -FeatureName $featureName -All -NoRestart
                    if ($enabled.RestartNeeded) {
                        throw 'Restart Windows to finish enabling Microsoft Print to PDF, then run Setup again.'
                    }
                }
                if (-not (Test-PdfDriver)) {
                    Add-PrinterDriver -Name $driverName
                }
            }
            if (-not (Get-PrinterPort | Where-Object Name -eq $portName)) {
                Add-PrinterPort -Name $portName
            }
            Add-PdfQueue $owner
            Write-Output "Registered '$QueueName' using '$driverName' on '$portName'."
        }
        'Unregister' {
            if (Test-OwnedQueue $existing) {
                $null = New-Item -Path $rollbackKey -Force
                $null = New-ItemProperty -LiteralPath $rollbackKey -Name RemovedComment -Value $existing.Comment -PropertyType String -Force
                Remove-Printer -InputObject $existing
                Write-Output "Removed the '$QueueName' print queue."
            }
        }
        'RollbackRegister' {
            if ((Test-OwnedQueue $existing) -and $existing.Comment -ceq $owner) {
                Remove-Printer -InputObject $existing
            }
        }
        'RollbackUnregister' {
            if (Test-Path -LiteralPath $rollbackKey) {
                $comment = (Get-ItemProperty -LiteralPath $rollbackKey).RemovedComment
                if (-not $existing -and $comment -and $comment.StartsWith($ownerPrefix, [StringComparison]::Ordinal)) {
                    Add-PdfQueue $comment
                }
                Remove-ItemProperty -LiteralPath $rollbackKey -Name RemovedComment
            }
        }
    }
}
catch {
    Write-Error "CloudCore PDF Printer queue setup failed. Confirm that Print Spooler and Microsoft Print to PDF are available, then retry. Details: $($_.Exception.Message)" -ErrorAction Continue
    exit 1
}
