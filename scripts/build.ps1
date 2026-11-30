<#
.SYNOPSIS
    Builds OxygenForge PhoneLink on Windows.

.DESCRIPTION
    Builds the .NET solution, then (when a Kotlin compiler is available) rebuilds the Android
    server dex so the desktop app can push a fresh one to the phone.

.EXAMPLE
    ./scripts/build.ps1
    ./scripts/build.ps1 -SkipAndroid
#>
[CmdletBinding()]
param(
    [switch]$SkipAndroid,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Write-Host "==> Building .NET solution ($Configuration)" -ForegroundColor Cyan
dotnet build "$root/OxygenForge.PhoneLink.sln" -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

if ($SkipAndroid) {
    Write-Host "Skipping Android artifacts (-SkipAndroid)." -ForegroundColor Yellow
    return
}

$kotlinc = Get-Command kotlinc -ErrorAction SilentlyContinue
if (-not $kotlinc) {
    Write-Host "kotlinc not found; keeping the existing artifacts/android/server.dex." -ForegroundColor Yellow
    Write-Host "Install the Kotlin compiler, or use WSL/Git Bash to run scripts/build-android-server.sh." -ForegroundColor Yellow
    return
}

Write-Host "==> Building Android server dex" -ForegroundColor Cyan
& bash "$root/scripts/build-android-server.sh"
if ($LASTEXITCODE -ne 0) { throw "Android server build failed" }

Write-Host "Done. Run src/PhoneLink.Desktop/bin/$Configuration/net8.0-windows/OxygenForge.PhoneLink.exe" -ForegroundColor Green
