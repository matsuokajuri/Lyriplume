[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$process = Get-Process -Name 'AppleMusic' | Select-Object -First 1
if ($null -eq $process -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
    throw 'Apple Music main window not found.'
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
$condition = [System.Windows.Automation.OrCondition]::new(@(
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Slider),
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ProgressBar)))

$elements = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
foreach ($element in $elements) {
    $rangeValue = $null
    if ($element.TryGetCurrentPattern(
        [System.Windows.Automation.RangeValuePattern]::Pattern,
        [ref]$rangeValue)) {
        $range = $rangeValue.Current
        $value = $range.Value
        $minimum = $range.Minimum
        $maximum = $range.Maximum
        $readOnly = $range.IsReadOnly
    }
    else {
        $value = $null
        $minimum = $null
        $maximum = $null
        $readOnly = $null
    }

    [pscustomobject]@{
        Name = $element.Current.Name
        AutomationId = $element.Current.AutomationId
        ClassName = $element.Current.ClassName
        ControlType = $element.Current.ControlType.ProgrammaticName
        Value = $value
        Minimum = $minimum
        Maximum = $maximum
        IsReadOnly = $readOnly
        Left = $element.Current.BoundingRectangle.Left
        Top = $element.Current.BoundingRectangle.Top
        Width = $element.Current.BoundingRectangle.Width
        Height = $element.Current.BoundingRectangle.Height
    }
}

$buttonCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)
$root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    $buttonCondition) | ForEach-Object {
        [pscustomobject]@{
            Name = $_.Current.Name
            AutomationId = $_.Current.AutomationId
            ClassName = $_.Current.ClassName
            ControlType = $_.Current.ControlType.ProgrammaticName
            Left = $_.Current.BoundingRectangle.Left
            Top = $_.Current.BoundingRectangle.Top
        }
    }
