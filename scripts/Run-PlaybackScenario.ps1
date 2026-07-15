[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$control = Join-Path $PSScriptRoot 'Invoke-PlaybackControl.ps1'

function Invoke-Step {
    param(
        [Parameter(Mandatory)][string]$Action,
        [Parameter(Mandatory)][int]$WaitSeconds
    )

    Write-Host ("{0:HH:mm:ss.fff} {1}" -f [DateTimeOffset]::UtcNow, $Action)
    & $control -Action $Action
    Start-Sleep -Seconds $WaitSeconds
}

Invoke-Step -Action Toggle -WaitSeconds 2
Invoke-Step -Action Next -WaitSeconds 5
Invoke-Step -Action Toggle -WaitSeconds 8
Invoke-Step -Action Next -WaitSeconds 10
Invoke-Step -Action Toggle -WaitSeconds 3
Invoke-Step -Action Toggle -WaitSeconds 8
Invoke-Step -Action Previous -WaitSeconds 8
