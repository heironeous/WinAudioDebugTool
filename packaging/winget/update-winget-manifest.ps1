<#
.SYNOPSIS
    Stamps a release version and SHA-256 checksums into the WinGet manifest templates under packaging\winget\.

.EXAMPLE
    .\packaging\winget\update-winget-manifest.ps1 -Version 0.15.0 -X64Sha256 <hex> -Arm64Sha256 <hex>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Version,
    [Parameter(Mandatory)] [string]$X64Sha256,
    [Parameter(Mandatory)] [string]$Arm64Sha256
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ver = $Version.Trim().TrimStart('v', 'V')
if ($ver -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version'. Expected semver like 0.26.0."
}
$tag = "v$ver"
$x64 = $X64Sha256.Trim().ToUpperInvariant()
$arm64 = $Arm64Sha256.Trim().ToUpperInvariant()
if ($x64 -notmatch '^[0-9A-F]{64}$') {
    throw "Invalid X64Sha256 '$X64Sha256'. Expected a 64-character hex SHA-256 hash."
}
if ($arm64 -notmatch '^[0-9A-F]{64}$') {
    throw "Invalid Arm64Sha256 '$Arm64Sha256'. Expected a 64-character hex SHA-256 hash."
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$dir = $PSScriptRoot
foreach ($name in 'AralKaymaz.AudioDeviceDebugger.yaml', 'AralKaymaz.AudioDeviceDebugger.locale.en-US.yaml', 'AralKaymaz.AudioDeviceDebugger.installer.yaml') {
    $path = Join-Path $dir $name
    $text = Get-Content -Path $path -Raw
    $text = $text -replace 'PackageVersion:\s*\S+', "PackageVersion: $ver"
    $text = $text -replace 'releases/tag/v\S+', "releases/tag/$tag"
    $text = $text -replace 'releases/download/v[^/]+/AudioDeviceDebugger-v.+?-win-x64\.exe', "releases/download/$tag/AudioDeviceDebugger-$tag-win-x64.exe"
    $text = $text -replace 'releases/download/v[^/]+/AudioDeviceDebugger-v.+?-win-arm64\.exe', "releases/download/$tag/AudioDeviceDebugger-$tag-win-arm64.exe"
    $text = $text -replace '(?<=Architecture: x64\r?\n\s+InstallerUrl: [^\r\n]+\r?\n\s+InstallerSha256:\s*)\S+', $x64
    $text = $text -replace '(?<=Architecture: arm64\r?\n\s+InstallerUrl: [^\r\n]+\r?\n\s+InstallerSha256:\s*)\S+', $arm64
    [System.IO.File]::WriteAllText($path, $text, $utf8NoBom)
}

Write-Host "Updated WinGet manifests for v$ver (x64=$x64, arm64=$arm64)." -ForegroundColor Green
