[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('List', 'Previous', 'Toggle', 'Next')]
    [string]$Action
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$process = Get-Process -Name 'AppleMusic' | Select-Object -First 1
if ($null -eq $process -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
    throw 'Apple Music main window not found.'
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle(
    $process.MainWindowHandle)
$condition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)
$buttons = @($root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    $condition))

$items = @($buttons | ForEach-Object {
    [pscustomobject]@{
        Element = $_
        Name = $_.Current.Name
        AutomationId = $_.Current.AutomationId
        Left = $_.Current.BoundingRectangle.Left
        Top = $_.Current.BoundingRectangle.Top
    }
})

if ($Action -eq 'List') {
    $items | Select-Object Name, AutomationId, Left, Top
    return
}

$playPause = $items |
    Where-Object AutomationId -EQ 'TransportControl_PlayPauseStop' |
    Select-Object -First 1
if ($null -eq $playPause) {
    throw 'Play/pause automation element not found.'
}

$target = switch ($Action) {
    'Toggle' { $playPause }
    'Previous' {
        $items | Where-Object AutomationId -EQ 'TransportControl_SkipBack' |
            Select-Object -First 1
    }
    'Next' {
        $items | Where-Object AutomationId -EQ 'TransportControl_SkipForward' |
            Select-Object -First 1
    }
}
if ($null -eq $target) {
    throw "Playback control not found for action: $Action"
}

$pattern = $target.Element.GetCurrentPattern(
    [System.Windows.Automation.InvokePattern]::Pattern)
$pattern.Invoke()
