[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Values,
    [ValidateRange(50, 5000)]
    [int]$IntervalMilliseconds = 200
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
$targets = @($Values -split '[,;]' | ForEach-Object {
    [double]::Parse(
        $_,
        [System.Globalization.NumberStyles]::Float,
        [System.Globalization.CultureInfo]::InvariantCulture)
})
foreach ($value in $targets) {
    $target = [Math]::Min($range.Maximum, [Math]::Max($range.Minimum, $value))
    Write-Host ("{0:HH:mm:ss.fff} seek {1:N3}" -f [DateTimeOffset]::UtcNow, $target)
    $pattern.SetValue($target)
    Start-Sleep -Milliseconds $IntervalMilliseconds
}
