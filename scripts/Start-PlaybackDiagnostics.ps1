[CmdletBinding()]
param(
    [string]$ExecutablePath,
    [string]$DiagnosticsPath
)

$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($ExecutablePath)) {
    $ExecutablePath = Join-Path $repoRoot 'src\AppleMusicDesktopLyrics.App\bin\Release\net10.0-windows10.0.19041.0\AppleMusicDesktopLyrics.App.exe'
}
if ([string]::IsNullOrWhiteSpace($DiagnosticsPath)) {
    $DiagnosticsPath = Join-Path $repoRoot 'artifacts\diagnostics\playback.jsonl'
}

$executablePath = [System.IO.Path]::GetFullPath($ExecutablePath)
$diagnosticsPath = [System.IO.Path]::GetFullPath($DiagnosticsPath)
if (-not (Test-Path -LiteralPath $executablePath)) {
    throw "Desktop lyrics executable not found: $executablePath"
}

$diagnosticsDirectory = [System.IO.Path]::GetDirectoryName($diagnosticsPath)
[System.IO.Directory]::CreateDirectory($diagnosticsDirectory) | Out-Null

$startInfo = [System.Diagnostics.ProcessStartInfo]::new()
$startInfo.FileName = $executablePath
$startInfo.WorkingDirectory = [System.IO.Path]::GetDirectoryName($executablePath)
$startInfo.UseShellExecute = $false
$startInfo.EnvironmentVariables['AMDL_DIAGNOSTICS_PATH'] = $diagnosticsPath

$process = [System.Diagnostics.Process]::Start($startInfo)
if ($null -eq $process) {
    throw 'Failed to start the diagnostics build.'
}

[pscustomobject]@{
    ProcessId = $process.Id
    DiagnosticsPath = $diagnosticsPath
}
