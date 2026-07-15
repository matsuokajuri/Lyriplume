[CmdletBinding(DefaultParameterSetName = 'Absolute')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Absolute')]
    [double]$Seconds,
    [Parameter(Mandatory, ParameterSetName = 'Relative')]
    [double]$DeltaSeconds
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$process = Get-Process -Name 'AppleMusic' | Select-Object -First 1
if ($null -eq $process -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
    throw 'Apple Music main window not found.'
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
$condition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
    'LCDScrubber')
$slider = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
if ($null -eq $slider) {
    throw 'Apple Music progress slider not found.'
}

$pattern = $slider.GetCurrentPattern(
    [System.Windows.Automation.RangeValuePattern]::Pattern)
$range = $pattern.Current
$previous = $range.Value
$target = if ($PSCmdlet.ParameterSetName -eq 'Relative') {
    $previous + $DeltaSeconds
}
else {
    $Seconds
}
$target = [Math]::Min($range.Maximum, [Math]::Max($range.Minimum, $target))
$pattern.SetValue($target)

[pscustomobject]@{
    PreviousSeconds = $previous
    TargetSeconds = $target
    DurationSeconds = $range.Maximum
}
