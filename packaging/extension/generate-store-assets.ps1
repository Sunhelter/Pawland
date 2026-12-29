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
    $SourceLogo = Join-Path $repoRoot "assets\logo\pawland-logo-512.png"
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "store-assets"
}

if (-not (Test-Path -LiteralPath $SourceLogo)) {
    throw "Source logo not found: $SourceLogo"
}

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

function Configure-Graphics {
    param([System.Drawing.Graphics]$Graphics)
    $Graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $Graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $Graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $Graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $Graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
}

function New-RoundedRectPath {
    param(
        [float]$X,
        [float]$Y,
        [float]$Width,
        [float]$Height,
        [float]$Radius
    )
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $Radius * 2
    $path.AddArc($X, $Y, $d, $d, 180, 90)
    $path.AddArc($X + $Width - $d, $Y, $d, $d, 270, 90)
    $path.AddArc($X + $Width - $d, $Y + $Height - $d, $d, $d, 0, 90)
    $path.AddArc($X, $Y + $Height - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Save-CenteredLogoPng {
    param(
        [System.Drawing.Image]$Logo,
        [string]$Path,
        [int]$CanvasSize,
        [int]$IconSize
    )
    $bmp = New-Object System.Drawing.Bitmap($CanvasSize, $CanvasSize, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        Configure-Graphics -Graphics $g
        $g.Clear([System.Drawing.Color]::Transparent)
        $offset = [int][Math]::Round(($CanvasSize - $IconSize) / 2.0)
        $destRect = New-Object System.Drawing.Rectangle($offset, $offset, $IconSize, $IconSize)
        $g.DrawImage($Logo, $destRect)
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Get-PreferredFontFamily {
    param([string[]]$Candidates)
    $installed = New-Object System.Drawing.Text.InstalledFontCollection
    try {
        $names = @($installed.Families | ForEach-Object { $_.Name })
        foreach ($candidate in $Candidates) {
            if ($names -contains $candidate) {
                return $candidate
            }
        }
    } finally {
        $installed.Dispose()
    }
    return "Microsoft YaHei"
}

$logoImg = [System.Drawing.Image]::FromFile($SourceLogo)
try {
    # Edge Add-ons 商店图标（300x300 透明底）。
    $edgeLogoPath = Join-Path $OutputDir "store-logo-300x300.png"
    Save-CenteredLogoPng -Logo $logoImg -Path $edgeLogoPath -CanvasSize 300 -IconSize 246

    # Chrome Web Store 推荐图标（128x128 透明底，主体 96x96，四周 16 px 边距）。
    $chromeIconPath = Join-Path $OutputDir "store-icon-128x128.png"
    Save-CenteredLogoPng -Logo $logoImg -Path $chromeIconPath -CanvasSize 128 -IconSize 96

    # Chrome / Edge 通用小号宣传图（440x280）。
    $promoPath = Join-Path $OutputDir "promo-small-440x280.png"
    $width = 440
    $height = 280
    $bmp = New-Object System.Drawing.Bitmap($width, $height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        Configure-Graphics -Graphics $g

        $bgColor = [System.Drawing.ColorTranslator]::FromHtml("#1E1B1A")
        $cardColor = [System.Drawing.ColorTranslator]::FromHtml("#292423")
        $borderColor = [System.Drawing.ColorTranslator]::FromHtml("#59413A")
        $titleColor = [System.Drawing.ColorTranslator]::FromHtml("#F8EFED")
        $subColor = [System.Drawing.ColorTranslator]::FromHtml("#CFC2BE")
        $accentColor = [System.Drawing.ColorTranslator]::FromHtml("#FFB59D")
        $pillBgColor = [System.Drawing.ColorTranslator]::FromHtml("#3A2B26")

        $g.Clear($bgColor)

        # 内层细边框卡片。
        $cardPath = New-RoundedRectPath -X 14 -Y 14 -Width 412 -Height 252 -Radius 16
        $cardBrush = New-Object System.Drawing.SolidBrush($cardColor)
        $borderPen = New-Object System.Drawing.Pen($borderColor, 1.5)
        $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        try {
            $g.FillPath($cardBrush, $cardPath)

            # 在卡片裁剪区内叠加右上角柔和径向暖色光晕。
            $glowPath.AddEllipse(220, -90, 290, 290)
            $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
            $prevClip = $g.Clip
            try {
                $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(46, 255, 181, 157)
                $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 181, 157))
                $g.SetClip($cardPath)
                $g.FillPath($glowBrush, $glowPath)
            } finally {
                $g.Clip = $prevClip
                $glowBrush.Dispose()
            }

            $g.DrawPath($borderPen, $cardPath)
        } finally {
            $glowPath.Dispose()
            $borderPen.Dispose()
            $cardBrush.Dispose()
            $cardPath.Dispose()
        }

        # 左侧 Logo 徽章底板与图标。
        $logoCardPath = New-RoundedRectPath -X 36 -Y 78 -Width 92 -Height 92 -Radius 20
        $logoCardBrush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml("#342F2E"))
        $logoCardPen = New-Object System.Drawing.Pen($borderColor, 1)
        try {
            $g.FillPath($logoCardBrush, $logoCardPath)
            $g.DrawPath($logoCardPen, $logoCardPath)
        } finally {
            $logoCardPen.Dispose()
            $logoCardBrush.Dispose()
            $logoCardPath.Dispose()
        }

        # 将深色母版 Logo 反相为浅色以契合深暖色底板。
        $invertMatrix = New-Object System.Drawing.Imaging.ColorMatrix
        $invertMatrix.Matrix00 = -1
        $invertMatrix.Matrix11 = -1
        $invertMatrix.Matrix22 = -1
        $invertMatrix.Matrix33 = 1
        $invertMatrix.Matrix40 = 1
        $invertMatrix.Matrix41 = 1
        $invertMatrix.Matrix42 = 1
        $invertMatrix.Matrix44 = 1

        $imgAttrs = New-Object System.Drawing.Imaging.ImageAttributes
        try {
            $imgAttrs.SetColorMatrix($invertMatrix)
            $logoRect = New-Object System.Drawing.Rectangle(48, 90, 68, 68)
            $g.DrawImage($logoImg, $logoRect, 0, 0, $logoImg.Width, $logoImg.Height, [System.Drawing.GraphicsUnit]::Pixel, $imgAttrs)
        } finally {
            $imgAttrs.Dispose()
        }

        $fontName = Get-PreferredFontFamily -Candidates @("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI")
        $titleFont = New-Object System.Drawing.Font($fontName, 21, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $subFont = New-Object System.Drawing.Font($fontName, 13, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
        $pillFont = New-Object System.Drawing.Font($fontName, 12, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $eyebrowFont = New-Object System.Drawing.Font("Segoe UI", 11, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)

        $titleBrush = New-Object System.Drawing.SolidBrush($titleColor)
        $subBrush = New-Object System.Drawing.SolidBrush($subColor)
        $accentBrush = New-Object System.Drawing.SolidBrush($accentColor)
        $pillBrush = New-Object System.Drawing.SolidBrush($pillBgColor)
        $pillPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(110, 255, 181, 157), 1)
        try {
            $g.DrawString("PAWLAND EXTENSION", $eyebrowFont, $accentBrush, 148, 76)
            $g.DrawString("Pawland 额度同步", $titleFont, $titleBrush, 146, 98)

            $subRect = New-Object System.Drawing.RectangleF(148, 134, 258, 44)
            $g.DrawString("0 标签页后台同步 · 多账号模型用量", $subFont, $subBrush, $subRect)

            # 底部暖橙色点缀标签。
            $pillText = "Chrome · Edge · 本地回环"
            $pillSize = $g.MeasureString($pillText, $pillFont)
            $pillWidth = [float][Math]::Ceiling($pillSize.Width) + 28
            $pillHeight = 28
            $pillX = 36
            $pillY = 212
            $pillPath = New-RoundedRectPath -X $pillX -Y $pillY -Width $pillWidth -Height $pillHeight -Radius 14
            try {
                $g.FillPath($pillBrush, $pillPath)
                $g.DrawPath($pillPen, $pillPath)
            } finally {
                $pillPath.Dispose()
            }
            $g.DrawString($pillText, $pillFont, $accentBrush, $pillX + 14, $pillY + 6)
        } finally {
            $pillPen.Dispose()
            $pillBrush.Dispose()
            $accentBrush.Dispose()
            $subBrush.Dispose()
            $titleBrush.Dispose()
            $eyebrowFont.Dispose()
            $pillFont.Dispose()
            $subFont.Dispose()
            $titleFont.Dispose()
        }

        $bmp.Save($promoPath, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
} finally {
    $logoImg.Dispose()
}

Write-Host "Generated store assets in $OutputDir"
Get-ChildItem -LiteralPath $OutputDir -Filter "*.png" | Select-Object Name, Length | Format-Table -AutoSize
