# Builds the tinyasr native engine (https://github.com/dkaraush/tinyasr, Apache-2.0)
# as a Windows DLL for P/Invoke and stages it in <repo>\native\tinyasr\.
#
# Prerequisites:
#   - Rust toolchain (rustup, stable, x86_64-pc-windows-msvc): https://rustup.rs
#   - Visual Studio Build Tools with the MSVC x64 toolset (libcmt.lib)
#   - git
#
# Notes:
#   - The crate ships crate-type = ["rlib", "staticlib"]; a cdylib is added to the
#     cached clone (idempotent patch) so cargo produces tinyasr.dll.
#   - Some Windows SDK installs lack msvcrt.lib; the build therefore links the
#     static CRT (+crt-static) inside the MSVC developer environment. This is safe
#     for tinyasr: no CRT objects cross the FFI boundary and the crate is panic=abort.
#   - The clone is cached under %LOCALAPPDATA%\Dictate\build\tinyasr-src and is a
#     sparse checkout (code only, models/ and web/ excluded).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\build_tinyasr.ps1 [-ForceClone]

param(
    [string]$CacheDir = (Join-Path $env:LOCALAPPDATA 'Dictate\build\tinyasr-src'),
    [switch]$ForceClone
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$nativeDir = Join-Path $repoRoot 'native\tinyasr'

function Resolve-Cargo {
    $cmd = Get-Command cargo -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidate = Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe'
    if (Test-Path $candidate) { return $candidate }
    throw 'cargo not found. Install Rust from https://rustup.rs, then re-run this script.'
}

function Find-VcVars {
    # Prefer BuildTools 2022: its MSVC toolset carries the CRT libs. VS instances
    # with an empty VC\Tools\MSVC\<ver>\lib\x64 cannot link (LNK1104 on libcmt/msvcrt).
    $candidates = New-Object System.Collections.Generic.List[string]
    $bt = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
    if (Test-Path $bt) { $candidates.Add($bt) }
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installs = & $vswhere -products * -property installationPath 2>$null
        foreach ($inst in $installs) {
            $cand = Join-Path $inst 'VC\Auxiliary\Build\vcvars64.bat'
            if ((Test-Path $cand) -and -not $candidates.Contains($cand)) { $candidates.Add($cand) }
        }
    }
    foreach ($cand in $candidates) {
        # Sanity check: the toolset next to vcvars must provide libcmt.lib for x64.
        # Walk up: vcvars64.bat -> Build -> Auxiliary -> VC
        $buildDir = Split-Path $cand -Parent
        $auxDir = Split-Path $buildDir -Parent
        $vcDir = Split-Path $auxDir -Parent
        $msvcRoot = Join-Path $vcDir 'Tools\MSVC'
        if (Test-Path $msvcRoot) {
            $toolsets = Get-ChildItem $msvcRoot -Directory -ErrorAction SilentlyContinue
            foreach ($ts in $toolsets) {
                if (Test-Path (Join-Path $ts.FullName 'lib\x64\libcmt.lib')) { return $cand }
            }
        }
    }
    throw 'No usable MSVC environment found. Install "Visual Studio Build Tools" with the MSVC v143/v145 x64 toolset, then re-run.'
}

$cargoExe = Resolve-Cargo
$vcvars = Find-VcVars
Write-Host "cargo : $cargoExe"
Write-Host "vcvars: $vcvars"

# --- clone / update (sparse, code only) ---
if ($ForceClone -and (Test-Path $CacheDir)) { Remove-Item $CacheDir -Recurse -Force }
if (-not (Test-Path (Join-Path $CacheDir '.git'))) {
    Write-Host "Cloning tinyasr (code only) into $CacheDir ..."
    git clone --depth 1 --no-checkout https://github.com/dkaraush/tinyasr.git $CacheDir
    if ($LASTEXITCODE -ne 0) { throw 'git clone failed' }
}
$patterns = @('/*', '!/models/', '!/web/', '!/benchmark.html', '!/benchmark.svg')
git -C $CacheDir sparse-checkout init --no-cone 2>$null
[IO.File]::WriteAllText((Join-Path $CacheDir '.git\info\sparse-checkout'), ($patterns -join "`n"))
git -C $CacheDir checkout 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'git checkout failed' }

# --- patch Cargo.toml: add cdylib (idempotent) ---
$cargoToml = Join-Path $CacheDir 'Cargo.toml'
$text = [IO.File]::ReadAllText($cargoToml)
if ($text -notmatch 'cdylib') {
    if ($text.Contains('crate-type = ["rlib", "staticlib"]')) {
        $text = $text.Replace('crate-type = ["rlib", "staticlib"]', 'crate-type = ["rlib", "staticlib", "cdylib"]')
    } else {
        throw "Unexpected crate-type in Cargo.toml; patch it manually: $cargoToml"
    }
    [IO.File]::WriteAllText($cargoToml, $text, (New-Object Text.UTF8Encoding($false)))
    Write-Host 'Patched Cargo.toml: added cdylib crate type.'
}

# --- build inside the MSVC environment with the static CRT ---
$helper = Join-Path $env:TEMP 'tinyasr_build_helper.cmd'
@"
@echo off
call "$vcvars" >nul 2>&1
if errorlevel 1 exit /b 1
set "RUSTFLAGS=-C target-feature=+crt-static"
"$cargoExe" build --release --features c-api --manifest-path "$cargoToml"
exit /b %ERRORLEVEL%
"@ | Set-Content -Path $helper -Encoding ASCII
cmd /c $helper
$buildExit = $LASTEXITCODE
Remove-Item $helper -ErrorAction SilentlyContinue
if ($buildExit -ne 0) { throw "cargo build failed (exit $buildExit)" }

# --- stage into native\tinyasr ---
$dll = Join-Path $CacheDir 'target\release\tinyasr.dll'
if (-not (Test-Path $dll)) { throw "tinyasr.dll not found at $dll" }
New-Item -ItemType Directory -Force -Path $nativeDir | Out-Null
Copy-Item $dll (Join-Path $nativeDir 'tinyasr.dll') -Force
Copy-Item (Join-Path $CacheDir 'include\tinyasr.h') (Join-Path $nativeDir 'tinyasr.h') -Force
$commit = (git -C $CacheDir rev-parse 'HEAD').Trim()
$sha = (Get-FileHash (Join-Path $nativeDir 'tinyasr.dll') -Algorithm SHA256).Hash
@(
    'tinyasr.dll built from https://github.com/dkaraush/tinyasr (Apache-2.0)'
    "commit  : $commit"
    "built   : $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
    "rust    : $(& $cargoExe --version)"
    "sha256  : $sha"
) | Set-Content (Join-Path $nativeDir 'VERSION.txt') -Encoding ASCII

Write-Host ''
Write-Host "Staged $nativeDir\tinyasr.dll (commit $commit)"
Write-Host 'Next: dotnet build Dictate.sln -c Release'