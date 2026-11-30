<#
.SYNOPSIS
    Checks (and explains how to install) everything OxygenForge PhoneLink needs on Windows.

.DESCRIPTION
    Verifies the .NET SDK, adb, the Android SDK platform/build-tools, and the Kotlin compiler.
    It never installs silently: it prints the exact command for anything missing.
#>
[CmdletBinding()]
param()

$problems = @()

function Test-Tool {
    param([string]$Name, [string]$Command, [string]$Install)
    $found = Get-Command $Command -ErrorAction SilentlyContinue
    if ($found) {
        Write-Host ("  [ok]   {0}: {1}" -f $Name, $found.Source) -ForegroundColor Green
        return $true
    }
    Write-Host ("  [miss] {0}" -f $Name) -ForegroundColor Yellow
    Write-Host ("         install: {0}" -f $Install) -ForegroundColor DarkGray
    return $false
}

Write-Host "Checking prerequisites" -ForegroundColor Cyan

$dotnet = Test-Tool "dotnet SDK 8+" "dotnet" "winget install Microsoft.DotNet.SDK.8"
if ($dotnet) {
    $sdk = (& dotnet --list-sdks) -join "`n"
    if ($sdk -notmatch "^8\.") {
        Write-Host "  [warn] .NET 8 SDK not found; .NET 8 or newer is required." -ForegroundColor Yellow
    }
}

$adb = Test-Tool "adb" "adb" "winget install Google.PlatformTools  (or install Android Studio)"
if (-not $adb) { $problems += "adb" }

$androidHome = $env:ANDROID_HOME
if (-not $androidHome) {
    $default = Join-Path $env:LOCALAPPDATA "Android\Sdk"
    if (Test-Path $default) { $androidHome = $default }
}
if ($androidHome) {
    Write-Host ("  [ok]   ANDROID_HOME: {0}" -f $androidHome) -ForegroundColor Green
    $platform = Join-Path $androidHome "platforms\android-34\android.jar"
    if (Test-Path $platform) { Write-Host "  [ok]   Android platform 34" -ForegroundColor Green }
    else {
        Write-Host "  [miss] Android platform 34" -ForegroundColor Yellow
        Write-Host ("         install: {0}\cmdline-tools\latest\bin\sdkmanager ""platforms;android-34"" ""build-tools;34.0.0""" -f $androidHome) -ForegroundColor DarkGray
        $problems += "platform-34"
    }
} else {
    Write-Host "  [miss] ANDROID_HOME" -ForegroundColor Yellow
    Write-Host "         install Android Studio or command line tools, then set ANDROID_HOME." -ForegroundColor DarkGray
    $problems += "ANDROID_HOME"
}

$kotlinc = Test-Tool "kotlinc (optional, only to rebuild the phone server)" "kotlinc" "winget install JetBrains.Kotlin  (or use scripts/build-android-server.sh in WSL)"
if (-not $kotlinc) { Write-Host "         A prebuilt artifacts/android/server.dex is committed, so this is optional." -ForegroundColor DarkGray }

Write-Host ""
if ($problems.Count -eq 0) {
    Write-Host "All required prerequisites are present." -ForegroundColor Green
} else {
    Write-Host ("Missing: {0}. See docs/device-setup.md." -f ($problems -join ", ")) -ForegroundColor Yellow
}
