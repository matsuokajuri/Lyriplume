<#
.SYNOPSIS
Installs, updates in another language and from the version with the former name, and
uninstalls, with a stand-in for the app.

Uses a copy of the installer script with an identity of its own and a small program
instead of the app, for the current user only. An installed copy of the app, its
settings and its shortcuts are not touched. Needs Inno Setup 6 and the tag v2.3.0;
takes some seconds.
#>
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$name = 'LyriplumeSetupTest'
$work = Join-Path ([System.IO.Path]::GetTempPath()) "$name-$([guid]::NewGuid().ToString('N'))"
$programs = [Environment]::GetFolderPath('Programs')
$uninstallKeys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# Never the names of the app itself: uninstalling ends programs by their name.
$identity = [ordered]@{
    'B6A16950-6FCB-41D5-BF33-FC3385CEB511' = '0D1E7A55-5E7B-4C0F-9A11-5A3F0C1D2E4B'
    'AppleMusicDesktopLyrics.App.exe'      = "$name.Former.exe"
    'ValueName: "AppleMusicDesktopLyrics"' = "ValueName: `"$name`""
    'OutputBaseFilename='                  = "OutputBaseFilename=$name-"
    '"Languages\'                          = "`"$repoRoot\installer\Languages\"
    '"..\'                                 = "`"$repoRoot\"
}

function New-Setup($Script, $Kind, $Source, $Changes) {
    foreach ($change in $Changes.GetEnumerator()) {
        if (-not $Script.Contains($change.Key)) { throw "The installer script ($Kind) no longer contains $($change.Key)." }
        $Script = $Script.Replace($change.Key, $change.Value)
    }
    $Script = $Script.Replace('=..\src', "=$repoRoot\src")
    $output = New-Item -ItemType Directory -Path (Join-Path $work $Kind)
    $file = Join-Path $work "$Kind.iss"
    Set-Content $file $Script -Encoding utf8BOM
    & $iscc /Q /DAppVersion=0.0.1 "/DSourceDir=$Source" "/DOutputDir=$output" $file | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed: $LASTEXITCODE" }
    (Get-ChildItem $output -Filter '*.exe').FullName
}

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
    $setup = New-Setup (Get-Content (Join-Path $repoRoot 'installer\Lyriplume.iss') -Raw -Encoding utf8) 'present' $source ($identity + [ordered]@{
        'Lyriplume.exe'                         = "$name.exe"
        "RunValue = 'AppleMusicDesktopLyrics'"  = "RunValue = '$name'"
        'AppTitle='                             = "AppTitle=$name "
        '}\Lyriplume.lnk'                       = "}\$name Lyriplume.lnk"
        '}\歌羽.lnk'                            = "}\$name 歌羽.lnk"
    })

    # The last version with the former name of the app.
    $formerSource = New-Item -ItemType Directory -Path (Join-Path $work 'former-source')
    Copy-Item "$env:SystemRoot\System32\PING.EXE" (Join-Path $formerSource "$name.Former.exe")
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $former = ((git -C $repoRoot show 'v2.3.0:installer/AppleMusicDesktopLyrics.iss') -join "`n").TrimStart([char]0xFEFF)
    if (-not $former) { throw 'The tag v2.3.0 was not found.' }
    $formerSetup = New-Setup $former 'former' $formerSource ($identity + [ordered]@{
        'AppTitle=Apple Music'                  = "AppTitle=$name"
        '}\Apple Music'                         = "}\$name"
        '=..\src\AppleMusicDesktopLyrics.App'   = "=$repoRoot\src\Lyriplume.App"
    })

    $folder = Join-Path $work 'Lyriplume'
    $formerFolder = Join-Path $work 'AppleMusicDesktopLyrics'
    $quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
    Start-Process $formerSetup -Wait -ArgumentList ($quiet + '/CURRENTUSER', '/LANG=chinesesimplified', "/DIR=`"$formerFolder`"")
    Assert-Equal "$name 桌面歌词" (Get-Shortcut) 'the version with the former name is installed'
    Set-Content (Join-Path $formerFolder 'notes.txt') 'put there by the user'
    Set-ItemProperty $runKey $name "`"$formerFolder\$name.Former.exe`" --background"
    $program = Start-Process (Join-Path $formerFolder "$name.Former.exe") -ArgumentList '-t', '127.0.0.1' -WindowStyle Hidden -PassThru
    Start-Process $setup -Wait -ArgumentList ($quiet + '/CURRENTUSER')
    Assert-Equal $true $program.HasExited 'the update closes the running program'
    Assert-Equal "$name 歌羽" (Get-Shortcut) 'the update keeps the language and replaces the shortcut'
    Assert-Equal "$name 歌羽 0.0.1" (Get-Entry) 'one entry in the list of apps after that update'
    Assert-Equal $true (Test-Path (Join-Path $folder "$name.exe")) 'it goes to a folder with the new name'
    Assert-Equal 'notes.txt' (Get-ChildItem $formerFolder | ForEach-Object Name) 'of the former folder only what is not of the app is left'
    Assert-Equal "`"$folder\$name.exe`" --background" (Get-ItemPropertyValue $runKey $name) 'it still starts with Windows'

    Start-Process $setup -Wait -ArgumentList ($quiet + '/CURRENTUSER')
    Assert-Equal "$name 歌羽" (Get-Shortcut) 'an update keeps the language'
    Assert-Equal $true (Test-Path (Join-Path $folder "$name.exe")) 'an update keeps the folder'

    foreach ($language in @{ english = 'Lyriplume' }, @{ japanese = '歌羽' }, @{ korean = 'Lyriplume' }, @{ chinesetraditional = '歌羽' }) {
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
    Assert-Equal $false ((Get-Item $runKey).Property -contains $name) 'nothing starts with Windows any more'
}
finally {
    if ($program -and -not $program.HasExited) { $program | Stop-Process }
    foreach ($left in 'Lyriplume', 'AppleMusicDesktopLyrics') {
        $uninstaller = Join-Path $work "$left\unins000.exe"
        if (Test-Path $uninstaller) { Start-Process $uninstaller -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES' }
    }
    Remove-ItemProperty $runKey $name -ErrorAction SilentlyContinue
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
