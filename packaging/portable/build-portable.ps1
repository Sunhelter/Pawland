#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$Version = "",
    [string]$OutputDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$appProject = Join-Path $repoRoot "src\Pawland.App\Pawland.App.csproj"
$propsFile = Join-Path $repoRoot "Directory.Build.props"
$licenseFile = Join-Path $repoRoot "LICENSE"
$noticesFile = Join-Path $repoRoot "THIRD_PARTY_NOTICES.md"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "out"
}

function Resolve-PortableVersion {
    param([string]$RequestedVersion)

    if (-not [string]::IsNullOrWhiteSpace($RequestedVersion)) {
        $raw = $RequestedVersion.Trim()
    } else {
        [xml]$propsXml = Get-Content -LiteralPath $propsFile -Encoding UTF8
        $raw = ($propsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($raw)) {
            $raw = "0.0.1"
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

$resolvedVersion = Resolve-PortableVersion -RequestedVersion $Version

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outputRoot = (Resolve-Path -LiteralPath $OutputDir).Path
$stagingDir = Join-Path $outputRoot "staging"

if (Test-Path -LiteralPath $stagingDir) {
    Remove-Item -LiteralPath $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

Write-Host "Publishing portable Pawland.App ($Configuration, win-x64, self-contained, v$($resolvedVersion.Full))..."
& dotnet publish $appProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:Version=$($resolvedVersion.Core) `
    -p:InformationalVersion=$($resolvedVersion.Full) `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $stagingDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

# Remove any leftover symbol files to keep the portable archive clean
Get-ChildItem -LiteralPath $stagingDir -Filter "*.pdb" -File -ErrorAction SilentlyContinue |
    Remove-Item -Force

# Bundle open-source license and third-party notices
if (Test-Path -LiteralPath $licenseFile) {
    Copy-Item -LiteralPath $licenseFile -Destination (Join-Path $stagingDir "LICENSE") -Force
}
if (Test-Path -LiteralPath $noticesFile) {
    Copy-Item -LiteralPath $noticesFile -Destination (Join-Path $stagingDir "THIRD_PARTY_NOTICES.md") -Force
}

$exePath = Join-Path $stagingDir "Pawland.exe"
$iconPath = Join-Path $stagingDir "Assets\pawland.ico"
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected executable not found after publish: $exePath"
}
if (-not (Test-Path -LiteralPath $iconPath)) {
    throw "Expected tray icon asset not found after publish: $iconPath"
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipFileName = "Pawland-$($resolvedVersion.Full)-win-x64-portable.zip"
$zipPath = Join-Path $outputRoot $zipFileName
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Write-Host "Packing $zipFileName ..."
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stagingDir,
    $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

$sizeMb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)
Write-Host ""
Write-Host "Portable build succeeded:"
Write-Host "  Archive : $zipPath ($sizeMb MB)"
Write-Host "  Version : $($resolvedVersion.Full)"
