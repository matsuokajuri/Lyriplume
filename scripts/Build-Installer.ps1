[CmdletBinding()]
param(
    # Defaults to <Version> in Directory.Build.props.
    [ValidatePattern('^(\d+\.\d+\.\d+(?:\.\d+)?)?$')]
    [string]$Version = '',

    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectPath = Join-Path $repoRoot 'src\AppleMusicDesktopLyrics.App\AppleMusicDesktopLyrics.App.csproj'
$publishDirectory = Join-Path $repoRoot "artifacts\publish\$Runtime"
$installerDirectory = Join-Path $repoRoot 'artifacts\installer'
$installerScript = Join-Path $repoRoot 'installer\AppleMusicDesktopLyrics.iss'

if (-not $Version) {
    $buildProps = [xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)
    $Version = ($buildProps.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    if ($Version -notmatch '^\d+\.\d+\.\d+(?:\.\d+)?$') {
        throw "Directory.Build.props 中没有有效的 <Version>：$Version"
    }
}

function Clear-DirectoryWithinArtifacts {
    param([Parameter(Mandatory)][string]$Path)

    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $artifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
    if (-not $fullPath.StartsWith($artifactsRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "拒绝清理 artifacts 目录以外的路径：$fullPath"
    }

    if (Test-Path -LiteralPath $fullPath) {
        Remove-Item -LiteralPath $fullPath -Recurse -Force
    }
    New-Item -ItemType Directory -Path $fullPath -Force | Out-Null
}

$isccCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -Unique

$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) {
    throw '找不到 Inno Setup 6 编译器 ISCC.exe。请先安装 JRSoftware.InnoSetup。'
}

Clear-DirectoryWithinArtifacts -Path $publishDirectory
New-Item -ItemType Directory -Path $installerDirectory -Force | Out-Null

Write-Host "正在发布 $Runtime 自包含程序……"
& dotnet publish $projectPath `
    --configuration $Configuration `
    --runtime $Runtime `
    --self-contained true `
    --output $publishDirectory `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -p:PublishReadyToRun=true `
    -p:SatelliteResourceLanguages=zh-Hans `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:Version=$Version
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败，退出代码：$LASTEXITCODE"
}

$publishedExe = Join-Path $publishDirectory 'AppleMusicDesktopLyrics.App.exe'
if (-not (Test-Path -LiteralPath $publishedExe)) {
    throw "发布目录中缺少主程序：$publishedExe"
}

Write-Host '正在编译安装包……'
& $iscc `
    "/DAppVersion=$Version" `
    "/DSourceDir=$publishDirectory" `
    "/DOutputDir=$installerDirectory" `
    $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup 编译失败，退出代码：$LASTEXITCODE"
}

$installerPath = Join-Path $installerDirectory "AppleMusicDesktopLyrics-Setup-$Version-win-x64.exe"
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "未找到生成的安装包：$installerPath"
}

$installer = Get-Item -LiteralPath $installerPath
$stream = [System.IO.File]::OpenRead($installerPath)
try {
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = [System.BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '')
    }
    finally {
        $sha256.Dispose()
    }
}
finally {
    $stream.Dispose()
}
Write-Host ''
Write-Host "安装包：$($installer.FullName)"
Write-Host ("大小：{0:N2} MiB" -f ($installer.Length / 1MB))
Write-Host "SHA256：$hash"
