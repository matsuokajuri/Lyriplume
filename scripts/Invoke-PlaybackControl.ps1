[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('List', 'Previous', 'Toggle', 'Next')]
    [string]$Action
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class DesktopLyricsWindowFinder
{
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    public static IntPtr Find(uint expectedProcessId)
    {
        IntPtr result = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            uint processId;
            GetWindowThreadProcessId(hwnd, out processId);
            if (processId == expectedProcessId)
            {
                result = hwnd;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return result;
    }
}
'@

$process = Get-Process -Name 'AppleMusicDesktopLyrics.App' |
    Select-Object -First 1
if ($null -eq $process) {
    throw 'Desktop lyrics window not found.'
}

$windowHandle = [DesktopLyricsWindowFinder]::Find($process.Id)
if ($windowHandle -eq [IntPtr]::Zero) {
    throw 'Desktop lyrics top-level window not found.'
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($windowHandle)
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

$playPause = $items | Where-Object AutomationId -EQ 'PlayPauseButton' | Select-Object -First 1
if ($null -eq $playPause) {
    throw 'Play/pause automation element not found.'
}

$target = switch ($Action) {
    'Toggle' { $playPause }
    'Previous' {
        $items |
            Where-Object { $_.Top -eq $playPause.Top -and $_.Left -lt $playPause.Left } |
            Sort-Object Left -Descending |
            Select-Object -First 1
    }
    'Next' {
        $items |
            Where-Object { $_.Top -eq $playPause.Top -and $_.Left -gt $playPause.Left } |
            Sort-Object Left |
            Select-Object -First 1
    }
}
if ($null -eq $target) {
    throw "Playback control not found for action: $Action"
}

$pattern = $target.Element.GetCurrentPattern(
    [System.Windows.Automation.InvokePattern]::Pattern)
$pattern.Invoke()
