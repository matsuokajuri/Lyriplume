[CmdletBinding()]
param(
    [string]$EventLogPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($EventLogPath)) {
    $EventLogPath = Join-Path $repoRoot 'artifacts\diagnostics\timeline-chaos-events.jsonl'
}
$EventLogPath = [System.IO.Path]::GetFullPath($EventLogPath)
[System.IO.Directory]::CreateDirectory(
    [System.IO.Path]::GetDirectoryName($EventLogPath)) | Out-Null

function Write-Step {
    param(
        [string]$Action,
        [Nullable[double]]$Target = $null
    )

    $now = [DateTimeOffset]::UtcNow
    $sliderValue = $sliderPattern.Current.Value
    $entry = [ordered]@{
        timestamp = $now.ToString('O')
        action = $Action
        targetSeconds = $Target
        sliderSeconds = $sliderValue
        playPauseName = $playPause.Current.Name
    }
    Add-Content -LiteralPath $EventLogPath -Encoding UTF8 -Value (
        $entry | ConvertTo-Json -Compress)
    Write-Host ("{0:HH:mm:ss.fff} {1} target={2} slider={3} state={4}" -f
        $now,
        $Action,
        $Target,
        $sliderValue,
        $playPause.Current.Name)
}

$appleProcess = Get-Process -Name 'AppleMusic' | Select-Object -First 1
if ($null -eq $appleProcess -or $appleProcess.MainWindowHandle -eq [IntPtr]::Zero) {
    throw 'Apple Music main window not found.'
}

$appleRoot = [System.Windows.Automation.AutomationElement]::FromHandle(
    $appleProcess.MainWindowHandle)
$sliderCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
    'LCDScrubber')
$slider = $appleRoot.FindFirst(
    [System.Windows.Automation.TreeScope]::Descendants,
    $sliderCondition)
$sliderPattern = $slider.GetCurrentPattern(
    [System.Windows.Automation.RangeValuePattern]::Pattern)

$playPause = $appleRoot.FindFirst(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        'TransportControl_PlayPauseStop'))
$previous = $appleRoot.FindFirst(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        'TransportControl_SkipBack'))
$next = $appleRoot.FindFirst(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        'TransportControl_SkipForward'))
if ($null -eq $slider -or $null -eq $playPause -or
    $null -eq $previous -or $null -eq $next) {
    throw 'Required Apple Music transport controls were not found.'
}

$togglePattern = $playPause.GetCurrentPattern(
    [System.Windows.Automation.InvokePattern]::Pattern)
$previousPattern = $previous.GetCurrentPattern(
    [System.Windows.Automation.InvokePattern]::Pattern)
$nextPattern = $next.GetCurrentPattern(
    [System.Windows.Automation.InvokePattern]::Pattern)

function Invoke-Seek {
    param([double]$Target)

    Write-Step 'seek-request' $Target
    $deadline = [DateTimeOffset]::UtcNow.AddMilliseconds(750)
    do {
        try {
            $range = $sliderPattern.Current
            if (-not $range.IsReadOnly -and $range.Maximum -ge $Target) {
                $sliderPattern.SetValue($Target)
                Write-Step 'seek-applied' $Target
                return
            }
        }
        catch {
            # Apple Music temporarily replaces/reconfigures the slider during
            # a track transition. Retry until the new range becomes usable.
        }
        Start-Sleep -Milliseconds 20
    } while ([DateTimeOffset]::UtcNow -lt $deadline)

    throw "Apple Music progress slider did not become seekable for $Target seconds."
}

Write-Step 'scenario-start'
Invoke-Seek 30
Start-Sleep -Milliseconds 75
Write-Step 'next-command'
$nextPattern.Invoke()
Start-Sleep -Milliseconds 1500
Write-Step 'settled'

Write-Step 'pause-command'
$togglePattern.Invoke()
Start-Sleep -Milliseconds 200
Invoke-Seek 40
Start-Sleep -Milliseconds 75
Write-Step 'next-command'
$nextPattern.Invoke()
Start-Sleep -Milliseconds 1500
Write-Step 'resume-command'
$togglePattern.Invoke()
Start-Sleep -Milliseconds 1200
Write-Step 'settled'

Write-Step 'next-command'
$nextPattern.Invoke()
Start-Sleep -Milliseconds 75
Invoke-Seek 25
Start-Sleep -Milliseconds 1500
Write-Step 'settled'

Write-Step 'next-command'
$nextPattern.Invoke()
Start-Sleep -Milliseconds 100
Write-Step 'previous-command'
$previousPattern.Invoke()
Start-Sleep -Milliseconds 100
Write-Step 'next-command'
$nextPattern.Invoke()
Start-Sleep -Milliseconds 1800
Write-Step 'scenario-end'
