<#
.SYNOPSIS
    Builds a single, self-contained AudioDeviceDebugger.exe for local testing.

.DESCRIPTION
    Publishes AudioDeviceDebugger using the win-x64-selfcontained profile (no .NET runtime
    required on the target machine) and copies the standalone executable into dist\.

.PARAMETER OutputDir
    Directory to place the standalone .exe in (default: .\dist).

.PARAMETER Test
    Run the unit test suite before publishing.

.PARAMETER NoRestore
    Pass --no-restore to dotnet (for offline builds when packages are already restored).

.PARAMETER Run
    Launch the built executable once publishing succeeds.
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [switch]$Test,
    [switch]$NoRestore,
    [switch]$Run
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $PSScriptRoot 'dist'
}

# Locate dotnet (handles fresh shells where dotnet isn't on PATH yet).
$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -ne $dotnetCmd) {
    $dotnet = $dotnetCmd.Source
} elseif (Test-Path 'C:\Program Files\dotnet\dotnet.exe') {
    $dotnet = 'C:\Program Files\dotnet\dotnet.exe'
} else {
    throw 'dotnet SDK not found. Install the .NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0).'
}

$appProject = Join-Path $PSScriptRoot 'src\AudioDeviceDebugger\AudioDeviceDebugger.csproj'
$testProject = Join-Path $PSScriptRoot 'tests\AudioDeviceDebugger.Tests\AudioDeviceDebugger.Tests.csproj'
$publishedExe = Join-Path $PSScriptRoot 'src\AudioDeviceDebugger\bin\Release\net10.0-windows\win-x64\publish\AudioDeviceDebugger.exe'

if ($Test) {
    Write-Host 'Running unit tests...' -ForegroundColor Cyan
    $testArgs = @('test', $testProject, '-c', 'Release')
    if ($NoRestore) { $testArgs += '--no-restore' }
    & $dotnet @testArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed (exit code $LASTEXITCODE)."
    }
}

Write-Host 'Publishing single-file self-contained executable...' -ForegroundColor Cyan
$publishArgs = @(
    'publish', $appProject,
    '-p:PublishProfile=win-x64-selfcontained',
    '-p:DebugType=none',
    '-p:DebugSymbols=false'
)
if ($NoRestore) { $publishArgs += '--no-restore' }

& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed (exit code $LASTEXITCODE)."
}

if (-not (Test-Path $publishedExe)) {
    throw "Expected published executable was not found at: $publishedExe"
}

if (-not (Test-Path $OutputDir)) {
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
}

$targetExe = Join-Path $OutputDir 'AudioDeviceDebugger.exe'
try {
    Copy-Item -Path $publishedExe -Destination $targetExe -Force
} catch {
    throw "Couldn't copy to '$targetExe' (is a copy of AudioDeviceDebugger.exe still running?): $($_.Exception.Message)"
}

$sizeMb = [Math]::Round((Get-Item $targetExe).Length / 1MB, 1)
Write-Host "Built standalone executable: $targetExe ($sizeMb MB)" -ForegroundColor Green

if ($Run) {
    Start-Process -FilePath $targetExe
}
