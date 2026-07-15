[CmdletBinding()]
param(
    [string]$Path,
    [switch]$TransitionsOnly
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Path)) {
    $Path = Join-Path $PSScriptRoot '..\artifacts\diagnostics\playback.jsonl'
}

Get-Content -LiteralPath $Path | ForEach-Object {
    $event = $_ | ConvertFrom-Json
    $data = $event.data
    switch ($event.eventName) {
        'playback.anchor' {
            if ($TransitionsOnly -and -not $data.force) {
                continue
            }
            '{0:HH:mm:ss.fff} anchor {1,-24} force={2,-5} play={3,-5} fresh={4,-5} raw={5,8:N0} projected={6,8:N0} predicted={7,8:N0} correction={8,8:N0} anchored={9,8:N0}' -f @(
                $event.timestampUtc,
                $data.decision,
                $data.force,
                $data.isPlaying,
                $data.hasFreshTimeline,
                $data.rawPositionMilliseconds,
                $data.projectedPositionMilliseconds,
                $data.predictedPositionMilliseconds,
                $data.correctionMilliseconds,
                $data.anchoredPositionMilliseconds)
        }
        'lyrics.selection' {
            '{0:HH:mm:ss.fff} track  {1} / {2} provider={3} lines={4} status={5}' -f @(
                $event.timestampUtc,
                $data.title,
                $data.artist,
                $data.provider,
                $data.lineCount,
                $data.statusMessage)
        }
        'ui.line-change' {
            if ($TransitionsOnly) {
                continue
            }
            '{0:HH:mm:ss.fff} line   {1}->{2} clock={3:N0} start={4:N0}' -f @(
                $event.timestampUtc,
                $data.previousIndex,
                $data.index,
                $data.lyricsPositionMilliseconds,
                $data.lineStartMilliseconds)
        }
    }
}
