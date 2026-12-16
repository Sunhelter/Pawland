#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$SourceLogo = "",
    [string]$OutputDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path

if ([string]::IsNullOrWhiteSpace($SourceLogo)) {
    $SourceLogo = Join-Path $repoRoot "assets\logo\pawland-logo.png"
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "Assets"
}

if (-not (Test-Path -LiteralPath $SourceLogo)) {
    throw "Source logo not found: $SourceLogo"
}

$magick = Get-Command magick -ErrorAction SilentlyContinue
if ($null -eq $magick) {
    throw "ImageMagick (magick.exe) is required to generate MSIX Visual Assets."
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

function New-MsixAsset {
    param(
        [string]$FileName,
        [int]$CanvasWidth,
        [int]$CanvasHeight,
        [double]$FillRatio
    )

    $minDim = [Math]::Min($CanvasWidth, $CanvasHeight)
    $iconSize = [Math]::Max(1, [int][Math]::Round($minDim * $FillRatio))
    $destPath = Join-Path $OutputDir $FileName

    & $magick.Source `
        $SourceLogo `
        -filter Lanczos `
        -resize "${iconSize}x${iconSize}" `
        -background none `
        -gravity center `
        -extent "${CanvasWidth}x${CanvasHeight}" `
        -strip `
        "PNG32:$destPath"

    if ($LASTEXITCODE -ne 0) {
        throw "magick failed for $FileName (exit code $LASTEXITCODE)."
    }
}

$scales = @(100, 125, 150, 200, 400)

# StoreLogo (50x50 base)
foreach ($scale in $scales) {
    $size = [int][Math]::Round(50 * $scale / 100.0)
    New-MsixAsset -FileName "StoreLogo.scale-$scale.png" -CanvasWidth $size -CanvasHeight $size -FillRatio 0.88
}

# Square44x44Logo scale variants (44x44 base)
foreach ($scale in $scales) {
    $size = [int][Math]::Round(44 * $scale / 100.0)
    New-MsixAsset -FileName "Square44x44Logo.scale-$scale.png" -CanvasWidth $size -CanvasHeight $size -FillRatio 0.88
}

# Square44x44Logo targetsize + unplated / lightunplated variants (taskbar & Start)
$targetSizes = @(16, 24, 32, 48, 256)
foreach ($size in $targetSizes) {
    $fill = if ($size -le 24) { 0.94 } else { 0.92 }
    New-MsixAsset -FileName "Square44x44Logo.targetsize-$size.png" -CanvasWidth $size -CanvasHeight $size -FillRatio $fill
    New-MsixAsset -FileName "Square44x44Logo.altform-unplated_targetsize-$size.png" -CanvasWidth $size -CanvasHeight $size -FillRatio $fill
    New-MsixAsset -FileName "Square44x44Logo.altform-lightunplated_targetsize-$size.png" -CanvasWidth $size -CanvasHeight $size -FillRatio $fill
}

# SmallTile (71x71 base)
foreach ($scale in $scales) {
    $size = [int][Math]::Round(71 * $scale / 100.0)
    New-MsixAsset -FileName "SmallTile.scale-$scale.png" -CanvasWidth $size -CanvasHeight $size -FillRatio 0.68
}

# Square150x150Logo (150x150 base)
foreach ($scale in $scales) {
    $size = [int][Math]::Round(150 * $scale / 100.0)
    New-MsixAsset -FileName "Square150x150Logo.scale-$scale.png" -CanvasWidth $size -CanvasHeight $size -FillRatio 0.64
}

# Wide310x150Logo (310x150 base)
foreach ($scale in $scales) {
    $w = [int][Math]::Round(310 * $scale / 100.0)
    $h = [int][Math]::Round(150 * $scale / 100.0)
    New-MsixAsset -FileName "Wide310x150Logo.scale-$scale.png" -CanvasWidth $w -CanvasHeight $h -FillRatio 0.66
}

# LargeTile (310x310 base)
foreach ($scale in $scales) {
    $size = [int][Math]::Round(310 * $scale / 100.0)
    New-MsixAsset -FileName "LargeTile.scale-$scale.png" -CanvasWidth $size -CanvasHeight $size -FillRatio 0.54
}

# SplashScreen (620x300 base)
foreach ($scale in $scales) {
    $w = [int][Math]::Round(620 * $scale / 100.0)
    $h = [int][Math]::Round(300 * $scale / 100.0)
    New-MsixAsset -FileName "SplashScreen.scale-$scale.png" -CanvasWidth $w -CanvasHeight $h -FillRatio 0.60
}

$count = (Get-ChildItem -LiteralPath $OutputDir -Filter "*.png").Count
Write-Host "Generated $count MSIX Visual Assets in $OutputDir"
