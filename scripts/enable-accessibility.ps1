<#
.SYNOPSIS
    Enables or disables the OxygenForge PhoneLink accessibility service over ADB.

.DESCRIPTION
    Android 13+ blocks the Accessibility toggle for apps installed outside a store
    ("restricted settings"). The shell UID already holds WRITE_SECURE_SETTINGS, so the same
    switch can be flipped over the USB debugging connection you already approved.

.EXAMPLE
    .\enable-accessibility.ps1

.EXAMPLE
    .\enable-accessibility.ps1 -Disable
#>
[CmdletBinding()]
param(
    [string]$Adb,
    [string]$Serial,
    [switch]$Disable
)

$ErrorActionPreference = 'Stop'

$Package = 'org.oxygenforge.phonelink.app'
$Service = "$Package/$Package.PhoneLinkAccessibilityService"

if (-not $Adb) {
    $cmd = Get-Command adb -ErrorAction SilentlyContinue
    if ($cmd) {
        $Adb = $cmd.Source
    } else {
        $roots = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk'))
        foreach ($root in $roots) {
            if (-not $root) { continue }
            $candidate = Join-Path $root 'platform-tools\adb.exe'
            if (Test-Path $candidate) { $Adb = $candidate; break }
        }
    }
}
if (-not $Adb) { throw 'adb not found. Install Android platform-tools or pass -Adb <path>.' }

$Base = @()
if ($Serial) { $Base = @('-s', $Serial) }

function Invoke-Adb {
    param([string[]]$Arguments)
    $output = & $Adb @($Base + $Arguments) 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "adb $($Arguments -join ' ') failed: $($output | Out-String)"
    }
    return ($output | Out-String).Trim()
}

$packages = Invoke-Adb @('shell', 'pm', 'list', 'packages')
if ($packages -notmatch [regex]::Escape("package:$Package")) {
    throw "$Package is not installed. Install artifacts\android\OxygenForge.PhoneLink.apk first."
}

$current = Invoke-Adb @('shell', 'settings', 'get', 'secure', 'enabled_accessibility_services')
if ($current -eq 'null') { $current = '' }

$kept = @($current -split ':' | Where-Object { $_ -and $_ -ne $Service })
$desired = if ($Disable) { $kept } else { @($kept + $Service) }
$value = ($desired | Where-Object { $_ }) -join ':'

if ($value) {
    Invoke-Adb @('shell', 'settings', 'put', 'secure', 'enabled_accessibility_services', $value) | Out-Null
} else {
    Invoke-Adb @('shell', 'settings', 'delete', 'secure', 'enabled_accessibility_services') | Out-Null
}

if (-not $Disable) {
    Invoke-Adb @('shell', 'settings', 'put', 'secure', 'accessibility_enabled', '1') | Out-Null
    Write-Host "Enabled: $Service"
} else {
    Write-Host "Disabled: $Service"
}

$now = Invoke-Adb @('shell', 'settings', 'get', 'secure', 'enabled_accessibility_services')
Write-Host "Now active: $now"
Write-Host ''
Write-Host 'Check Settings > Accessibility > Installed apps, or the Logs tab in the desktop app.'
