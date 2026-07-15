[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,
    [double]$MaximumJumpMilliseconds = 50
)

$ErrorActionPreference = 'Stop'
$pendingPause = $null
$pairs = 0
$maximumObservedJump = 0.0

Get-Content -LiteralPath $Path | ForEach-Object {
    $event = $_ | ConvertFrom-Json
    if ($event.eventName -eq 'lyrics.selection' -and $null -ne $pendingPause) {
        $pendingPause = $null
        return
    }
    if ($event.eventName -ne 'playback.anchor' -or
        $null -eq $event.data.decision) {
        return
    }

    if ($null -ne $pendingPause -and $event.data.decision -in @(
        'accept-observed-discontinuity',
        'accept-discontinuity',
        'retarget-playback-advance',
        'track-change-rebase')) {
        $pendingPause = $null
        return
    }
    if ($event.data.decision -ne 'state-change-preserve') {
        return
    }

    if (-not $event.data.isPlaying) {
        $pendingPause = [double]$event.data.anchoredPositionMilliseconds
        return
    }
    if ($null -eq $pendingPause) {
        return
    }

    $resume = [double]$event.data.anchoredPositionMilliseconds
    $jump = [Math]::Abs($resume - $pendingPause)
    $maximumObservedJump = [Math]::Max($maximumObservedJump, $jump)
    $pairs++
    Write-Host ("pause={0:N3} resume={1:N3} jump={2:N3}ms" -f $pendingPause, $resume, $jump)
    $pendingPause = $null
}

if ($pairs -eq 0) {
    throw 'No uninterrupted pause/resume pair was found.'
}
if ($maximumObservedJump -gt $MaximumJumpMilliseconds) {
    throw ("Pause/resume jump exceeded {0:N3}ms: {1:N3}ms" -f $MaximumJumpMilliseconds, $maximumObservedJump)
}

Write-Host ("PAUSE_RESUME_OK pairs={0} maximumJump={1:N3}ms" -f $pairs, $maximumObservedJump)
