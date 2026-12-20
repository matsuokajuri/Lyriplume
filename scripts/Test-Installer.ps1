<#
.SYNOPSIS
Installs, updates in another language and uninstalls, with a stand-in for the app.

Uses a copy of the installer script with an identity of its own and a small program
instead of the app, for the current user only. An installed copy of the app, its
settings and its shortcuts are not touched. Needs Inno Setup 6; takes a few seconds.
#>
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$name = 'AmdlSetupTest'
$work = Join-Path ([System.IO.Path]::GetTempPath()) "$name-$([guid]::NewGuid().ToString('N'))"
$programs = [Environment]::GetFolderPath('Programs')
$uninstallKeys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*'

function Get-Shortcut { @(Get-ChildItem -Path $programs -Filter "$name*.lnk" | ForEach-Object BaseName) }
function Get-Entry { @(Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue | Where-Object DisplayName -like "$name*" | ForEach-Object DisplayName) }
function Assert-Equal($Expected, $Actual, $What) {
    if ("$Expected" -cne "$Actual") { throw "${What}: expected '$Expected', found '$Actual'." }
    Write-Host "ok: $What"
}

$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found.' }

$source = New-Item -ItemType Directory -Path (Join-Path $work 'source')
$program = $null
try {
    Copy-Item "$env:SystemRoot\System32\PING.EXE" (Join-Path $source "$name.exe")
    $script = Get-Content (Join-Path $repoRoot 'installer\AppleMusicDesktopLyrics.iss') -Raw -Encoding utf8
    $changes = [ordered]@{
        'B6A16950-6FCB-41D5-BF33-FC3385CEB511' = '0D1E7A55-5E7B-4C0F-9A11-5A3F0C1D2E4B'
        'AppleMusicDesktopLyrics.App.exe'      = "$name.exe"
        'ValueName: "AppleMusicDesktopLyrics"' = "ValueName: `"$name`""
        'AppTitle=Apple Music'                 = "AppTitle=$name"
        '}\Apple Music'                        = "}\$name"
        'OutputBaseFilename='                  = "OutputBaseFilename=$name-"
        '"Languages\'                          = "`"$repoRoot\installer\Languages\"
        '"..\'                                 = "`"$repoRoot\"
        '=..\src'                              = "=$repoRoot\src"
    }
    foreach ($change in $changes.GetEnumerator()) {
        if (-not $script.Contains($change.Key)) { throw "The installer script no longer contains $($change.Key)." }
        $script = $script.Replace($change.Key, $change.Value)
    }
    Set-Content (Join-Path $work 'test.iss') $script -Encoding utf8BOM
    & $iscc /Q /DAppVersion=0.0.1 "/DSourceDir=$source" "/DOutputDir=$work" (Join-Path $work 'test.iss') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed: $LASTEXITCODE" }

    $setup = (Get-ChildItem $work -Filter "$name*.exe").FullName
    $folder = Join-Path $work 'installed'
    $quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
    Start-Process $setup -Wait -ArgumentList ($quiet + '/CURRENTUSER', '/LANG=chinesesimplified', "/DIR=`"$folder`"")
    Assert-Equal "$name 桌面歌词" (Get-Shortcut) 'one shortcut after installing'

    Start-Process $setup -Wait -ArgumentList ($quiet + '/CURRENTUSER')
    Assert-Equal "$name 桌面歌词" (Get-Shortcut) 'an update keeps the language'

    foreach ($language in @{ english = 'Desktop Lyrics' }, @{ japanese = 'デスクトップ歌詞' }, @{ korean = '데스크톱 가사' }, @{ chinesetraditional = '桌面歌詞' }) {
        Start-Process $setup -Wait -ArgumentList ($quiet + '/CURRENTUSER', "/LANG=$($language.Keys)")
        Assert-Equal "$name $($language.Values)" (Get-Shortcut) "one shortcut after an update in $($language.Keys)"
        Assert-Equal "$name $($language.Values) 0.0.1" (Get-Entry) 'one entry in the list of apps'
    }

    $program = Start-Process (Join-Path $folder "$name.exe") -ArgumentList '-t', '127.0.0.1' -WindowStyle Hidden -PassThru
    Start-Process (Join-Path $folder 'unins000.exe') -Wait -ArgumentList $quiet
    for ($i = 0; $i -lt 50 -and (Test-Path $folder); $i++) { Start-Sleep -Milliseconds 100 }
    Assert-Equal $true $program.HasExited 'uninstalling closes the running program'
    Assert-Equal $false (Test-Path $folder) 'the folder is gone'
    Assert-Equal '' (Get-Shortcut) 'the shortcuts are gone'
    Assert-Equal '' (Get-Entry) 'the entry is gone'
}
finally {
    if ($program -and -not $program.HasExited) { $program | Stop-Process }
    $uninstaller = Join-Path $work 'installed\unins000.exe'
    if (Test-Path $uninstaller) { Start-Process $uninstaller -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES' }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
