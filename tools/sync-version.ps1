#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version = "",
    [switch]$Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($Check -and -not [string]::IsNullOrWhiteSpace($Version)) {
    throw "Do not specify -Version together with -Check."
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path
$propsPath = Join-Path $repoRoot "Directory.Build.props"
$manifestPath = Join-Path $repoRoot "extension\manifest.json"
$userscriptPath = Join-Path $repoRoot "script\pawland-quota-bridge.user.js"

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Read-Utf8Text {
    param([string]$Path)
    return [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
}

function Write-Utf8Lf {
    param(
        [string]$Path,
        [string]$Content
    )
    $normalized = $Content.Replace("`r`n", "`n")
    [System.IO.File]::WriteAllText($Path, $normalized, $utf8NoBom)
}

function Get-PropsVersion {
    param([string]$Text)
    $match = [regex]::Match($Text, '<Version>([^<]+)</Version>')
    if (-not $match.Success) {
        throw "Could not find <Version> in $propsPath."
    }
    return $match.Groups[1].Value.Trim()
}

function Get-ManifestVersion {
    param([string]$Text)
    $match = [regex]::Match($Text, '"version"\s*:\s*"([^"]+)"')
    if (-not $match.Success) {
        throw "Could not find `"version`" in $manifestPath."
    }
    return $match.Groups[1].Value.Trim()
}

function Get-UserscriptVersion {
    param([string]$Text)
    $match = [regex]::Match($Text, '(?m)^// @version(\s+)([^\r\n]+)$')
    if (-not $match.Success) {
        throw "Could not find // @version in $userscriptPath."
    }
    return $match.Groups[2].Value.Trim()
}

$propsText = Read-Utf8Text -Path $propsPath
$manifestText = Read-Utf8Text -Path $manifestPath
$userscriptText = Read-Utf8Text -Path $userscriptPath

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $targetVersion = $Version.Trim()
    if ($targetVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw "Invalid version format '$targetVersion'. Expected Major.Minor.Patch."
    }
} else {
    $targetVersion = Get-PropsVersion -Text $propsText
    if ($targetVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw "Invalid version format '$targetVersion' in Directory.Build.props. Expected Major.Minor.Patch."
    }
}

$currentProps = Get-PropsVersion -Text $propsText
$currentManifest = Get-ManifestVersion -Text $manifestText
$currentUserscript = Get-UserscriptVersion -Text $userscriptText

if ($Check) {
    $mismatches = New-Object System.Collections.Generic.List[string]
    if ($currentManifest -ne $targetVersion) {
        $mismatches.Add("extension/manifest.json: '$currentManifest' != '$targetVersion'")
    }
    if ($currentUserscript -ne $targetVersion) {
        $mismatches.Add("script/pawland-quota-bridge.user.js: '$currentUserscript' != '$targetVersion'")
    }

    if ($mismatches.Count -gt 0) {
        Write-Host "Version check failed (Directory.Build.props = '$targetVersion'):"
        foreach ($item in $mismatches) {
            Write-Host "  - $item"
        }
        Write-Host "Run .\tools\sync-version.ps1 to synchronize."
        exit 1
    }

    Write-Host "Version check passed: $targetVersion"
    exit 0
}

$updatedFiles = New-Object System.Collections.Generic.List[string]

if ($currentProps -ne $targetVersion) {
    $newPropsText = [regex]::Replace(
        $propsText,
        '<Version>[^<]+</Version>',
        "<Version>$targetVersion</Version>",
        1
    )
    Write-Utf8Lf -Path $propsPath -Content $newPropsText
    $updatedFiles.Add("Directory.Build.props")
}

if ($currentManifest -ne $targetVersion) {
    $newManifestText = [regex]::Replace(
        $manifestText,
        '("version"\s*:\s*")[^"]+(")',
        "`${1}$targetVersion`${2}",
        1
    )
    Write-Utf8Lf -Path $manifestPath -Content $newManifestText
    $updatedFiles.Add("extension/manifest.json")
}

if ($currentUserscript -ne $targetVersion) {
    $newUserscriptText = [regex]::Replace(
        $userscriptText,
        '(?m)^(// @version\s+)[^\r\n]+$',
        "`${1}$targetVersion",
        1
    )
    Write-Utf8Lf -Path $userscriptPath -Content $newUserscriptText
    $updatedFiles.Add("script/pawland-quota-bridge.user.js")
}

if ($updatedFiles.Count -eq 0) {
    Write-Host "All version files already at $targetVersion."
} else {
    Write-Host "Synchronized version to $targetVersion in:"
    foreach ($file in $updatedFiles) {
        Write-Host "  - $file"
    }
}
