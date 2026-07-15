[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,
    [double]$ObserverToleranceMilliseconds = 1500,
    [double]$AnchorToleranceMilliseconds = 5
)

$ErrorActionPreference = 'Stop'
$errors = [System.Collections.Generic.List[string]]::new()
$counts = @{}

function Add-Count {
    param([string]$Name)
    if (-not $counts.ContainsKey($Name)) {
        $counts[$Name] = 0
    }
    $counts[$Name]++
}

Get-Content -LiteralPath $Path | ForEach-Object {
    $event = $_ | ConvertFrom-Json
    if ($event.eventName -ne 'playback.anchor') {
        return
    }

    $data = $event.data
    $decision = [string]$data.decision
    Add-Count $decision
    $timestamp = [string]$event.timestampUtc

    switch ($decision) {
        'accept-observed-discontinuity' {
            if ($null -eq $data.observedPositionMilliseconds) {
                $errors.Add("$timestamp accepted observed discontinuity without observation")
                return
            }
            $difference = [Math]::Abs(
                [double]$data.rawPositionMilliseconds -
                [double]$data.observedPositionMilliseconds)
            if ($difference -gt $ObserverToleranceMilliseconds) {
                $errors.Add("$timestamp accepted observer mismatch ${difference}ms")
            }
            if (-not [bool]$data.waitingForPlaybackAdvance) {
                $errors.Add("$timestamp discontinuity did not enable playback gate")
            }
        }
        'track-change-rebase' {
            if ($null -ne $data.observedPositionMilliseconds) {
                $difference = [Math]::Abs(
                    [double]$data.anchoredPositionMilliseconds -
                    [double]$data.observedPositionMilliseconds)
                if ($difference -gt $AnchorToleranceMilliseconds) {
                    $errors.Add("$timestamp track rebase differs from slider by ${difference}ms")
                }
            }
            if (-not [bool]$data.waitingForPlaybackAdvance) {
                $errors.Add("$timestamp track rebase did not enable playback gate")
            }
        }
        'wait-for-playback-advance' {
            $difference = [Math]::Abs(
                [double]$data.anchoredPositionMilliseconds -
                [double]$data.playbackAdvanceBaselineMilliseconds)
            if ($difference -gt $AnchorToleranceMilliseconds) {
                $errors.Add("$timestamp playback clock moved while gated by ${difference}ms")
            }
        }
        'playback-advance-started' {
            $advance =
                [double]$data.anchoredPositionMilliseconds -
                [double]$data.playbackAdvanceBaselineMilliseconds
            if ($advance -lt 500 -or $advance -gt 2000) {
                $errors.Add("$timestamp playback gate opened on abnormal ${advance}ms step")
            }
            if ([bool]$data.waitingForPlaybackAdvance) {
                $errors.Add("$timestamp playback gate remained enabled after advance")
            }
        }
        'accept' {
            if ($null -ne $data.correctionMilliseconds -and
                [Math]::Abs([double]$data.correctionMilliseconds) -ge 1500) {
                $errors.Add("$timestamp accepted unvalidated large correction")
            }
        }
    }
}

if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Error $_ }
    throw "Timeline diagnostics failed with $($errors.Count) invariant violation(s)."
}

$important = @(
    'track-change-rebase',
    'accept-observed-discontinuity',
    'ignore-observer-mismatch',
    'ignore-discontinuity-echo',
    'retarget-playback-advance',
    'wait-for-playback-advance',
    'playback-advance-started',
    'state-change-preserve',
    'ignore-coarse-paused-position')
foreach ($name in $important) {
    $value = if ($counts.ContainsKey($name)) { $counts[$name] } else { 0 }
    Write-Host ("{0}={1}" -f $name, $value)
}
Write-Host 'TIMELINE_DIAGNOSTICS_OK'
