[CmdletBinding()]
param(
    [ValidateRange(1, 20)]
    [int]$Cycles = 5,
    [ValidateRange(100, 10000)]
    [int]$PauseMilliseconds = 500,
    [ValidateRange(200, 10000)]
    [int]$PlayMilliseconds = 900
)

$ErrorActionPreference = 'Stop'
$control = Join-Path $PSScriptRoot 'Invoke-PlaybackControl.ps1'

for ($i = 1; $i -le $Cycles; $i++) {
    Write-Host ("{0:HH:mm:ss.fff} pause cycle={1}" -f [DateTimeOffset]::UtcNow, $i)
    & $control -Action Toggle
    Start-Sleep -Milliseconds $PauseMilliseconds

    Write-Host ("{0:HH:mm:ss.fff} resume cycle={1}" -f [DateTimeOffset]::UtcNow, $i)
    & $control -Action Toggle
    Start-Sleep -Milliseconds $PlayMilliseconds
}
