#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the fineQ Windows WPF application.

.DESCRIPTION
    Builds fineq-ffi for x86_64-pc-windows-msvc, regenerates the C# UniFFI bindings from
    the resulting DLL, builds apps/windows/FineQ.csproj, and copies the native library next
    to the produced executable.

.PARAMETER Configuration
    .NET build configuration. Defaults to Release.

.PARAMETER RustTarget
    Rust target triple for the native library. Defaults to x86_64-pc-windows-msvc.

.EXAMPLE
    pwsh apps/windows/scripts/build-windows.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$RustTarget = 'x86_64-pc-windows-msvc'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') {
    throw 'This script builds the Windows app and must run on Windows.'
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
Set-Location $repoRoot

function Assert-Command {
    param([Parameter(Mandatory = $true)][string]$Name)

    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Required tool '$Name' was not found on PATH."
    }
}

function Assert-ExitCode {
    param([Parameter(Mandatory = $true)][string]$Description)

    if ($LASTEXITCODE -ne 0) {
        throw "$Description failed with exit code $LASTEXITCODE."
    }
}

Assert-Command 'cargo'
Assert-Command 'dotnet'

if (Get-Command 'rustup' -ErrorAction SilentlyContinue) {
    $installedTargets = & rustup target list --installed
    if ($LASTEXITCODE -ne 0) {
        throw 'rustup target list failed.'
    }

    if ($installedTargets -notcontains $RustTarget) {
        Write-Host "Installing Rust target $RustTarget..."
        & rustup target add $RustTarget
        Assert-ExitCode 'rustup target add'
    }
}
else {
    Write-Warning "rustup was not found; make sure the $RustTarget target is installed."
}

Write-Host 'Building fineq-ffi (release)...'
& cargo build --locked --release -p fineq-ffi --target $RustTarget
Assert-ExitCode 'cargo build'

$nativeDll = Join-Path $repoRoot "target\$RustTarget\release\fineq_ffi.dll"
if (-not (Test-Path $nativeDll)) {
    throw "Native library not found at $nativeDll after the Rust build."
}

$bindgen = $null
if ($env:UNIFFI_BINDGEN_CS) {
    $bindgen = $env:UNIFFI_BINDGEN_CS
}
else {
    $candidate = Join-Path $repoRoot '.tools\bin\uniffi-bindgen-cs.exe'
    if (Test-Path $candidate) {
        $bindgen = $candidate
    }
    else {
        $command = Get-Command 'uniffi-bindgen-cs' -ErrorAction SilentlyContinue
        if ($command) {
            $bindgen = $command.Source
        }
    }
}

if (-not $bindgen) {
    throw @'
uniffi-bindgen-cs was not found.
Set UNIFFI_BINDGEN_CS to its path, put uniffi-bindgen-cs.exe in .tools\bin,
or add it to PATH. The bindings must match uniffi-bindgen-cs 0.12.1 (UniFFI 0.32.2).
'@
}

if (-not (Test-Path $bindgen)) {
    throw "uniffi-bindgen-cs was not found at $bindgen."
}

$bindingsDir = Join-Path $repoRoot 'apps\windows\bindings'
New-Item -ItemType Directory -Force -Path $bindingsDir | Out-Null

Write-Host 'Regenerating C# bindings...'
& $bindgen --library --no-format -o $bindingsDir $nativeDll
Assert-ExitCode 'uniffi-bindgen-cs'

$project = Join-Path $repoRoot 'apps\windows\FineQ.csproj'

Write-Host "Building $project ($Configuration)..."
& dotnet build $project -c $Configuration
Assert-ExitCode 'dotnet build'

$outputDir = Join-Path $repoRoot "apps\windows\bin\$Configuration\net8.0-windows"
if (Test-Path $outputDir) {
    Copy-Item -Path $nativeDll -Destination $outputDir -Force
    Write-Host "Copied fineq_ffi.dll to $outputDir"
}
else {
    Write-Warning "Build output directory not found: $outputDir. Copy fineq_ffi.dll next to FineQ.exe manually."
}

Write-Host 'Windows build finished.'
