#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$OutputDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$extensionDir = Join-Path $repoRoot "extension"
$propsFile = Join-Path $repoRoot "Directory.Build.props"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "out"
}

function Resolve-ExtensionVersion {
    param([string]$RequestedVersion)

    if (-not [string]::IsNullOrWhiteSpace($RequestedVersion)) {
        $raw = $RequestedVersion.Trim()
    } else {
        [xml]$propsXml = Get-Content -LiteralPath $propsFile -Encoding UTF8
        $raw = ($propsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($raw)) {
            throw "Could not read <Version> from $propsFile."
        }
        $raw = $raw.Trim()
    }

    if ($raw.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
        $raw = $raw.Substring(1)
    }

    if ($raw -notmatch '^(?<core>\d+\.\d+\.\d+)(?:-(?<pre>[0-9A-Za-z.-]+))?$') {
        throw "Invalid version format '$raw'. Expected Major.Minor.Build or Major.Minor.Build-prerelease."
    }

    return [PSCustomObject]@{
        Full = $raw
        Core = $Matches["core"]
    }
}

$resolvedVersion = Resolve-ExtensionVersion -RequestedVersion $Version

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outputRoot = (Resolve-Path -LiteralPath $OutputDir).Path
$stagingDir = Join-Path $outputRoot "staging"

if (Test-Path -LiteralPath $stagingDir) {
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

# 仅复制运行时文件，排除 README.md 等说明文档。
$includeItems = @("manifest.json", "background", "content", "popup", "icons")
foreach ($item in $includeItems) {
    $sourcePath = Join-Path $extensionDir $item
    if (-not (Test-Path -LiteralPath $sourcePath)) {
        throw "Expected extension runtime item not found: $sourcePath"
    }
    Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $stagingDir $item) -Recurse -Force
}

# Chrome 与 Edge 商店清单仅接受纯数字分段版本。
$stagedManifestPath = Join-Path $stagingDir "manifest.json"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$manifestText = [System.IO.File]::ReadAllText($stagedManifestPath, [System.Text.Encoding]::UTF8)
if ($manifestText -notmatch '"version"\s*:\s*"[^"]+"') {
    throw "Could not find `"version`" field in $stagedManifestPath."
}
$manifestText = [regex]::Replace(
    $manifestText,
    '("version"\s*:\s*")[^"]+(")',
    "`${1}$($resolvedVersion.Core)`${2}",
    1
)
$manifestText = $manifestText.Replace("`r`n", "`n")
[System.IO.File]::WriteAllText($stagedManifestPath, $manifestText, $utf8NoBom)

# 如环境存在 Node.js，则校验暂存目录内全部 JS 语法。
$nodeCmd = Get-Command node -ErrorAction SilentlyContinue
if ($null -ne $nodeCmd) {
    $jsFiles = Get-ChildItem -LiteralPath $stagingDir -Recurse -Filter "*.js" -File
    foreach ($jsFile in $jsFiles) {
        & $nodeCmd.Source --check $jsFile.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "node --check failed for $($jsFile.FullName)."
        }
    }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zipFileName = "Pawland-Extension-$($resolvedVersion.Full).zip"
$zipPath = Join-Path $outputRoot $zipFileName
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

# 显式使用正斜杠写入 ZIP 条目路径，确保跨平台与商店审核工具正确解包。
$zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::CreateNew)
$archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
try {
    $files = Get-ChildItem -LiteralPath $stagingDir -Recurse -File | Sort-Object FullName
    $stagingPrefix = $stagingDir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($file in $files) {
        $relativePath = $file.FullName.Substring($stagingPrefix.Length)
        $entryName = $relativePath.Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive,
            $file.FullName,
            $entryName,
            [System.IO.Compression.CompressionLevel]::Optimal
        )
    }
} finally {
    $archive.Dispose()
    $zipStream.Dispose()
}

$sizeKb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB, 1)
Write-Host ""
Write-Host "Extension build succeeded:"
Write-Host "  Archive  : $zipPath ($sizeKb KB)"
Write-Host "  Version  : $($resolvedVersion.Full) (manifest $($resolvedVersion.Core))"
