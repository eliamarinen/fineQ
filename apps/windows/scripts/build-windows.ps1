#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the fineQ Windows WPF application and, optionally, a Velopack release.

.DESCRIPTION
    Builds fineq-ffi for x86_64-pc-windows-msvc, regenerates the C# UniFFI bindings from
    the resulting DLL, builds apps/windows/FineQ.csproj, and copies the native library next
    to the produced executable.

    With -Publish the script instead produces a self-contained win-x64 publish folder in
    apps/windows/publish (the input vpk packs). With -Pack it also runs a local
    `vpk pack`; uploading is left to the release workflow so the token stays off argv.

.PARAMETER Configuration
    .NET build configuration. Defaults to Release.

.PARAMETER RustTarget
    Rust target triple for the native library. Defaults to x86_64-pc-windows-msvc.

.PARAMETER Version
    Semver version used by -Publish and -Pack. Accepts a leading "v" and a two-part
    version (v0.1 becomes 0.1.0). Defaults to 0.1.0, matching FineQ.csproj.

.PARAMETER Publish
    Run `dotnet publish -c Release -r win-x64 --self-contained true` into
    apps/windows/publish and copy fineq_ffi.dll beside FineQ.exe.

.PARAMETER Pack
    After publishing, run `vpk pack` with channel win, pack id FineQ and main executable
    FineQ.exe, writing to apps/windows/Releases. Implies -Publish.

.EXAMPLE
    pwsh apps/windows/scripts/build-windows.ps1

.EXAMPLE
    pwsh apps/windows/scripts/build-windows.ps1 -Publish -Version 0.1.0

.EXAMPLE
    pwsh apps/windows/scripts/build-windows.ps1 -Publish -Pack -Version v0.1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$RustTarget = 'x86_64-pc-windows-msvc',
    [string]$Version = '0.1.0',
    [switch]$Publish,
    [switch]$Pack
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') {
    throw 'This script builds the Windows app and must run on Windows.'
}

function Resolve-Semver {
    param([Parameter(Mandatory = $true)][string]$Value)

    $candidate = $Value.Trim()
    if ($candidate.StartsWith('v') -or $candidate.StartsWith('V')) {
        $candidate = $candidate.Substring(1)
    }

    # Both v0.1 and v0.1.0 are accepted for the first release; Velopack needs three parts.
    if ($candidate -match '^\d+\.\d+$') {
        $candidate = "$candidate.0"
    }

    if ($candidate -notmatch '^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$') {
        throw "'$Value' is not a semver version. Expected v0.1, 0.1.0 or 0.1.0-beta.1."
    }

    return $candidate
}

$versionValue = Resolve-Semver -Value $Version

if ($Pack -and -not $Publish) {
    Write-Host '-Pack implies -Publish; publishing before packing.'
    $Publish = $true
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
$publishDir = Join-Path $repoRoot 'apps\windows\publish'
$releasesDir = Join-Path $repoRoot 'apps\windows\Releases'

if ($Publish) {
    # A clean folder prevents stale assemblies or an old fineq_ffi.dll from being packed.
    if (Test-Path $publishDir) {
        Remove-Item -Path $publishDir -Recurse -Force
    }

    Write-Host "Publishing $project (win-x64, self-contained, version $versionValue)..."
    & dotnet publish $project `
        -c $Configuration `
        -r 'win-x64' `
        --self-contained true `
        "-p:Version=$versionValue" `
        "-p:FineqNativeLibrary=$nativeDll" `
        -o $publishDir
    Assert-ExitCode 'dotnet publish'

    Copy-Item -Path $nativeDll -Destination $publishDir -Force
    Write-Host "Copied fineq_ffi.dll to $publishDir"

    $publishedExe = Join-Path $publishDir 'FineQ.exe'
    $publishedDll = Join-Path $publishDir 'fineq_ffi.dll'
    if (-not (Test-Path $publishedExe)) {
        throw "FineQ.exe was not produced in $publishDir."
    }
    if (-not (Test-Path $publishedDll)) {
        throw "fineq_ffi.dll is missing from $publishDir; the app cannot start without it."
    }

    if ($Pack) {
        Assert-Command 'vpk'

        Write-Host "Packing Velopack release $versionValue..."
        & vpk pack `
            --packId 'FineQ' `
            --packVersion $versionValue `
            --packDir $publishDir `
            --mainExe 'FineQ.exe' `
            --icon (Join-Path $repoRoot 'apps\windows\Assets\fineq.ico') `
            --packTitle 'fineQ' `
            --channel 'win' `
            --outputDir $releasesDir
        Assert-ExitCode 'vpk pack'

        Write-Host "Velopack packages written to $releasesDir."
        Write-Host @'
Upload them from CI (never put the token on the command line):

    $env:VPK_TOKEN = '<token>'
    vpk upload github --repoUrl https://github.com/eliamarinen/fineQ `
        --channel win --outputDir apps/windows/Releases --merge --publish
'@
    }

    Write-Host 'Windows publish finished.'
}
else {
    Write-Host "Building $project ($Configuration, version $versionValue)..."
    & dotnet build $project -c $Configuration "-p:Version=$versionValue"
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
}
