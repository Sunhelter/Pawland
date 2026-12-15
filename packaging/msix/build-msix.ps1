#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$Version = "",
    [string]$Publisher = "",
    [string]$OutputDir = "",
    [switch]$Sign,
    [string]$CertPath = "",
    [string]$CertPassword = "",
    [switch]$CreateUploadPackage,
    [switch]$SkipPublish
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$appProject = Join-Path $repoRoot "src\Pawland.App\Pawland.App.csproj"
$propsFile = Join-Path $repoRoot "Directory.Build.props"
$manifestTemplate = Join-Path $scriptDir "Package.appxmanifest"
$assetsDir = Join-Path $scriptDir "Assets"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "out"
}

function Find-WindowsSdkToolDir {
    $candidates = New-Object System.Collections.Generic.List[string]

    $kitsBin = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsBin) {
        Get-ChildItem -LiteralPath $kitsBin -Directory -Filter "10.*" |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object {
                $x64 = Join-Path $_.FullName "x64"
                if (Test-Path -LiteralPath (Join-Path $x64 "makeappx.exe")) {
                    $candidates.Add($x64)
                }
            }
    }

    $nugetRoot = if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) {
        $env:NUGET_PACKAGES
    } else {
        Join-Path $env:USERPROFILE ".nuget\packages"
    }

    $buildToolsPkg = Join-Path $nugetRoot "microsoft.windows.sdk.buildtools"
    if (Test-Path -LiteralPath $buildToolsPkg) {
        Get-ChildItem -LiteralPath $buildToolsPkg -Directory |
            Sort-Object Name -Descending |
            ForEach-Object {
                $binDir = Join-Path $_.FullName "bin"
                if (Test-Path -LiteralPath $binDir) {
                    Get-ChildItem -LiteralPath $binDir -Directory -Filter "10.*" |
                        Sort-Object { [version]$_.Name } -Descending |
                        ForEach-Object {
                            $x64 = Join-Path $_.FullName "x64"
                            if (Test-Path -LiteralPath (Join-Path $x64 "makeappx.exe")) {
                                $candidates.Add($x64)
                            }
                        }
                }
            }
    }

    if ($candidates.Count -eq 0) {
        throw "Windows SDK packaging tools (makeappx.exe / makepri.exe / signtool.exe) were not found. Install Windows 11 SDK or restore Microsoft.Windows.SDK.BuildTools."
    }

    return $candidates[0]
}

function Resolve-PackageVersion {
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

    $parts = $raw.Split(".")
    if ($parts.Length -eq 3) {
        $normalized = "$raw.0"
    } elseif ($parts.Length -eq 4) {
        $normalized = $raw
    } else {
        throw "Invalid version format '$raw'. Expected Major.Minor.Build or Major.Minor.Build.Revision."
    }

    if ($normalized -notmatch '^\d+\.\d+\.\d+\.\d+$') {
        throw "Invalid version format '$normalized'. All segments must be non-negative integers."
    }

    return $normalized
}

function Ensure-DevSigningCertificate {
    param([string]$SubjectName)

    $existing = Get-ChildItem -Path "Cert:\CurrentUser\My" |
        Where-Object {
            $_.Subject -eq $SubjectName -and
            $_.HasPrivateKey -and
            $_.NotAfter -gt (Get-Date).AddDays(7) -and
            ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq "1.3.6.1.5.5.7.3.3" })
        } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1

    if ($null -ne $existing) {
        return $existing
    }

    Write-Host "Creating self-signed development certificate for $SubjectName ..."
    return New-SelfSignedCertificate `
        -Type Custom `
        -Subject $SubjectName `
        -KeyUsage DigitalSignature `
        -FriendlyName "Pawland Local Sideload Dev Cert" `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}") `
        -NotAfter (Get-Date).AddYears(2)
}

if (-not (Test-Path -LiteralPath $manifestTemplate)) {
    throw "Manifest template not found: $manifestTemplate"
}

if (-not (Test-Path -LiteralPath $assetsDir) -or (Get-ChildItem -LiteralPath $assetsDir -Filter "*.png").Count -eq 0) {
    throw "MSIX Visual Assets not found in $assetsDir. Run generate-assets.ps1 first."
}

$toolDir = Find-WindowsSdkToolDir
$makeAppx = Join-Path $toolDir "makeappx.exe"
$makePri = Join-Path $toolDir "makepri.exe"
$signTool = Join-Path $toolDir "signtool.exe"
Write-Host "Using Windows SDK tools: $toolDir"

$msixVersion = Resolve-PackageVersion -RequestedVersion $Version
$threePartVersion = ($msixVersion.Split(".")[0..2]) -join "."

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$outputRoot = (Resolve-Path -LiteralPath $OutputDir).Path
$stagingDir = Join-Path $outputRoot "staging"
$appStageDir = Join-Path $stagingDir "Pawland"
$assetsStageDir = Join-Path $stagingDir "Assets"
$symbolsDir = Join-Path $outputRoot "symbols"

if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $appStageDir | Out-Null

    Write-Host "Publishing Pawland.App ($Configuration, win-x64, self-contained, v$threePartVersion)..."
    & dotnet publish $appProject `
        -c $Configuration `
        -r win-x64 `
        --self-contained true `
        -p:Version=$threePartVersion `
        -o $appStageDir `
        --nologo

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
} elseif (-not (Test-Path -LiteralPath (Join-Path $appStageDir "Pawland.exe"))) {
    throw "-SkipPublish was specified, but $appStageDir\Pawland.exe does not exist."
}

# Move PDB symbols out of MSIX payload (kept separately for optional .appxsym)
if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $symbolsDir) {
        Remove-Item -LiteralPath $symbolsDir -Recurse -Force
    }
    $pdbs = Get-ChildItem -LiteralPath $appStageDir -Filter "*.pdb" -File -ErrorAction SilentlyContinue
    if ($pdbs) {
        New-Item -ItemType Directory -Force -Path $symbolsDir | Out-Null
        foreach ($pdb in $pdbs) {
            Move-Item -LiteralPath $pdb.FullName -Destination (Join-Path $symbolsDir $pdb.Name) -Force
        }
    }
}

# Stage Visual Assets
if (Test-Path -LiteralPath $assetsStageDir) {
    Remove-Item -LiteralPath $assetsStageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $assetsStageDir | Out-Null
Copy-Item -Path (Join-Path $assetsDir "*.png") -Destination $assetsStageDir -Force

# Stage AppxManifest.xml
$manifestRaw = [System.IO.File]::ReadAllText($manifestTemplate, [System.Text.Encoding]::UTF8)
$manifestRaw = $manifestRaw.Replace('$targetnametoken$.exe', 'Pawland\Pawland.exe')

[xml]$manifestXml = $manifestRaw
$manifestXml.Package.Identity.Version = $msixVersion
if (-not [string]::IsNullOrWhiteSpace($Publisher)) {
    $manifestXml.Package.Identity.Publisher = $Publisher.Trim()
}

$effectivePublisher = $manifestXml.Package.Identity.Publisher
$effectiveName = $manifestXml.Package.Identity.Name
$stagedManifestPath = Join-Path $stagingDir "AppxManifest.xml"

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$xmlSettings = New-Object System.Xml.XmlWriterSettings
$xmlSettings.Encoding = $utf8NoBom
$xmlSettings.Indent = $true
$xmlSettings.IndentChars = "  "
$xmlSettings.NewLineChars = "`n"
$xmlWriter = [System.Xml.XmlWriter]::Create($stagedManifestPath, $xmlSettings)
try {
    $manifestXml.Save($xmlWriter)
} finally {
    $xmlWriter.Dispose()
}

# Generate a single non-split resources.pri containing all scales and targetsize variants
$priConfigPath = Join-Path $outputRoot "priconfig.xml"
$priTempOutputPath = Join-Path $outputRoot "resources.pri"
$priStageOutputPath = Join-Path $stagingDir "resources.pri"
if (Test-Path -LiteralPath $priStageOutputPath) {
    Remove-Item -LiteralPath $priStageOutputPath -Force
}
if (Test-Path -LiteralPath $priTempOutputPath) {
    Remove-Item -LiteralPath $priTempOutputPath -Force
}

Write-Host "Generating resources.pri ..."
& $makePri createconfig /cf $priConfigPath /dq zh-Hans /pv 10.0.0 /o | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw "makepri createconfig failed with exit code $LASTEXITCODE."
}

# Remove <packaging> auto-split block so all scale/targetsize qualifiers stay in one resources.pri
[xml]$priConfigXml = Get-Content -LiteralPath $priConfigPath -Encoding UTF8
$packagingNode = $priConfigXml.SelectSingleNode("/resources/packaging")
if ($null -ne $packagingNode) {
    [void]$packagingNode.ParentNode.RemoveChild($packagingNode)
    $priConfigXml.Save($priConfigPath)
}

& $makePri new /pr $stagingDir /cf $priConfigPath /mn $stagedManifestPath /of $priTempOutputPath /o | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw "makepri new failed with exit code $LASTEXITCODE."
}

Move-Item -LiteralPath $priTempOutputPath -Destination $priStageOutputPath -Force

# Pack MSIX
$msixFileName = "Pawland_${msixVersion}_x64.msix"
$msixPath = Join-Path $outputRoot $msixFileName
if (Test-Path -LiteralPath $msixPath) {
    Remove-Item -LiteralPath $msixPath -Force
}

Write-Host "Packing $msixFileName ..."
& $makeAppx pack /d $stagingDir /p $msixPath /o | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw "makeappx pack failed with exit code $LASTEXITCODE."
}

# Optionally build .msixupload (unsigned MSIX + optional .appxsym) before local signing
$uploadPath = $null
if ($CreateUploadPackage) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $uploadTemp = Join-Path $outputRoot "upload-stage"
    if (Test-Path -LiteralPath $uploadTemp) {
        Remove-Item -LiteralPath $uploadTemp -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $uploadTemp | Out-Null

    Copy-Item -LiteralPath $msixPath -Destination (Join-Path $uploadTemp $msixFileName) -Force
    if (Test-Path -LiteralPath $symbolsDir) {
        $appxSymPath = Join-Path $uploadTemp "Pawland_${msixVersion}_x64.appxsym"
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $symbolsDir,
            $appxSymPath,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $false)
    }

    $uploadPath = Join-Path $outputRoot "Pawland_${msixVersion}_x64.msixupload"
    if (Test-Path -LiteralPath $uploadPath) {
        Remove-Item -LiteralPath $uploadPath -Force
    }
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $uploadTemp,
        $uploadPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)
    Remove-Item -LiteralPath $uploadTemp -Recurse -Force
}

# Optional signing for local sideload verification
$exportedCerPath = $null
if ($Sign) {
    if (-not (Test-Path -LiteralPath $signTool)) {
        throw "signtool.exe not found in $toolDir"
    }

    if (-not [string]::IsNullOrWhiteSpace($CertPath)) {
        Write-Host "Signing MSIX with certificate file: $CertPath"
        $signArgs = @("sign", "/fd", "SHA256", "/f", $CertPath)
        if (-not [string]::IsNullOrWhiteSpace($CertPassword)) {
            $signArgs += @("/p", $CertPassword)
        }
        $signArgs += $msixPath
        & $signTool @signArgs | Out-Host
    } else {
        $devCert = Ensure-DevSigningCertificate -SubjectName $effectivePublisher
        $exportedCerPath = Join-Path $outputRoot "Pawland-Dev.cer"
        Export-Certificate -Cert $devCert -FilePath $exportedCerPath -Force | Out-Null

        Write-Host "Signing MSIX with local dev certificate ($($devCert.Thumbprint))..."
        & $signTool sign /fd SHA256 /sha1 $devCert.Thumbprint $msixPath | Out-Host
    }

    if ($LASTEXITCODE -ne 0) {
        throw "signtool failed with exit code $LASTEXITCODE."
    }
}

$sizeMb = [Math]::Round((Get-Item -LiteralPath $msixPath).Length / 1MB, 2)
Write-Host ""
Write-Host "MSIX build succeeded:"
Write-Host "  Package   : $msixPath ($sizeMb MB)"
Write-Host "  Identity  : $effectiveName"
Write-Host "  Publisher : $effectivePublisher"
Write-Host "  Version   : $msixVersion"
Write-Host "  Signed    : $($Sign.IsPresent)"
if ($null -ne $exportedCerPath) {
    Write-Host "  Dev Cert  : $exportedCerPath"
}
if ($null -ne $uploadPath) {
    Write-Host "  Upload    : $uploadPath"
}
