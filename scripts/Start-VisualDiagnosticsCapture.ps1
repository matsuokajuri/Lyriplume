[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$VideoPath,

    [int]$DurationSeconds = 60,

    [ValidateRange(10, 60)]
    [int]$FrameRate = 30
)

$ErrorActionPreference = 'Stop'
$videoPath = [System.IO.Path]::GetFullPath($VideoPath)
$directory = [System.IO.Path]::GetDirectoryName($videoPath)
[System.IO.Directory]::CreateDirectory($directory) | Out-Null

$ffmpeg = Get-Command ffmpeg -ErrorAction Stop
$stderrPath = [System.IO.Path]::ChangeExtension($videoPath, '.ffmpeg.log')
$stdoutPath = [System.IO.Path]::ChangeExtension($videoPath, '.ffmpeg.out.log')
$arguments = @(
    '-hide_banner',
    '-loglevel', 'warning',
    '-f', 'gdigrab',
    '-framerate', $FrameRate,
    '-draw_mouse', '0',
    '-i', 'desktop',
    '-t', $DurationSeconds,
    '-c:v', 'libx264',
    '-preset', 'ultrafast',
    '-crf', '15',
    '-pix_fmt', 'yuv420p',
    '-y', ('"{0}"' -f $videoPath)
)

$requestedStartUtc = [DateTimeOffset]::UtcNow
$process = Start-Process `
    -FilePath $ffmpeg.Source `
    -ArgumentList $arguments `
    -WindowStyle Hidden `
    -PassThru `
    -RedirectStandardError $stderrPath `
    -RedirectStandardOutput $stdoutPath
$startedUtc = [DateTimeOffset]::UtcNow

$manifestPath = [System.IO.Path]::ChangeExtension($videoPath, '.capture.json')
[ordered]@{
    videoPath = $videoPath
    processId = $process.Id
    frameRate = $FrameRate
    durationSeconds = $DurationSeconds
    requestedStartUtc = $requestedStartUtc.ToString('O')
    startedUtc = $startedUtc.ToString('O')
    stderrPath = $stderrPath
} | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding utf8

[pscustomobject]@{
    ProcessId = $process.Id
    VideoPath = $videoPath
    ManifestPath = $manifestPath
}
