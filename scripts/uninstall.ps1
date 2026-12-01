# QuadVitals uninstaller.
#
# Stops the agent/dashboard, removes the logon task, unregisters the DeskBand and deletes the
# Program Files install folder. User settings are KEPT by default - pass -RemoveSettings to
# delete %APPDATA%\QuadVitals too.
#
#   powershell -File scripts\uninstall.ps1
#   powershell -File scripts\uninstall.ps1 -RemoveSettings
#   powershell -File scripts\uninstall.ps1 -KeepFiles
#
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'QuadVitals'),
    [string]$TaskName = 'QuadVitals Sensor',
    [switch]$KeepFiles,
    [switch]$RemoveSettings,
    [switch]$SkipTask
)
$ErrorActionPreference = 'Continue'

function Step([string]$text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }

# A file held open by Explorer (the taskbar DLL) cannot be deleted now; queue it for the next boot
# instead of leaving it in the install folder forever. The wizard restarts Explorer and retries
# first; this is the fallback for the script path and for a file even a restart cannot release.
function Schedule-DeleteAtReboot([string]$Path) {
    if (-not ('QVUninstallNative' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QVUninstallNative {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
}
'@
    }
    try { [void][QVUninstallNative]::MoveFileEx($Path, $null, 4) } catch { }
}

# Same owner as the installer: the elevated script ends processes, never the window (see the header of
# stop-quadvitals.ps1). A survivor here would fail the file removal below anyway.
# The install folder is a parameter and uninstall deletes it recursively, so a drive root, a system
# folder or a folder that contains one is refused instead of escaped. A child of Program Files is the
# expected case; a folder under the user profile is refused. A valid path is not enough either: the
# folder has to still look like this product's install folder.
function Test-SafeInstallDir([string]$Dir) {
    if ([string]::IsNullOrWhiteSpace($Dir)) { return $false }
    $sep = [IO.Path]::DirectorySeparatorChar
    try { $full = [IO.Path]::GetFullPath($Dir).TrimEnd($sep, [IO.Path]::AltDirectorySeparatorChar) } catch { return $false }
    if ($full.Length -le 2) { return $false }

    foreach ($dir in @($env:SystemRoot, $env:ProgramData)) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        $dir = [IO.Path]::GetFullPath($dir).TrimEnd($sep, [IO.Path]::AltDirectorySeparatorChar)
        if ($full -eq $dir -or $full.StartsWith($dir + $sep, [StringComparison]::OrdinalIgnoreCase)) { return $false }
        if ($dir.StartsWith($full + $sep, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    }

    foreach ($dir in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        $dir = [IO.Path]::GetFullPath($dir).TrimEnd($sep, [IO.Path]::AltDirectorySeparatorChar)
        if ($full -eq $dir) { return $false }
        if ($dir.StartsWith($full + $sep, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    }

    foreach ($dir in @($env:USERPROFILE, $env:LOCALAPPDATA, $env:APPDATA, [IO.Path]::GetTempPath())) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        $dir = [IO.Path]::GetFullPath($dir).TrimEnd($sep, [IO.Path]::AltDirectorySeparatorChar)
        if ($full -eq $dir -or $full.StartsWith($dir + $sep, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    }

    foreach ($marker in @('QuadVitals.Agent.exe', 'QuadVitals.SensorHost.exe', 'QuadVitals.UI.dll', 'QuadVitals-Uninstall.exe')) {
        if (Test-Path -LiteralPath (Join-Path $full $marker)) { return $true }
    }
    return $false
}

Step 'stop running QuadVitals processes'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'stop-quadvitals.ps1') -InstallDir $InstallDir
if ($LASTEXITCODE -ne 0) {
    throw "QuadVitals is still running (QV-STOP-FAILED above); close it, then run the uninstaller again"
}

# ---------------------------------------------------------------- legacy driver service ----
# The service is not part of this build; removing it keeps an uninstall from leaving a dead
# registration behind.
. (Join-Path $PSScriptRoot 'legacy-agent-service.ps1')
Remove-LegacyAgentServices

$taskExists = $false
& schtasks.exe /Query /TN $TaskName *> $null
if ($LASTEXITCODE -eq 0) { $taskExists = $true }

if ($SkipTask) {
    Write-Host '  logon task skipped (-SkipTask)'
} elseif (-not $taskExists) {
    Write-Host '  no logon task installed'
} else {
    Step 'remove logon task (one UAC prompt)'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'uninstall-agent-task.ps1') `
        -TaskName $TaskName
}

# An upgrade from the single-process build leaves "QuadVitals Agent" behind; if it stays, the next
# logon starts a second publisher that fights for the shared-memory channel.
if ($TaskName -ne 'QuadVitals Agent') {
    & cmd.exe /c 'schtasks /Delete /TN "QuadVitals Agent" /F >nul 2>&1'
}

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
Remove-ItemProperty -Path $runKey -Name 'QuadVitals Agent' -ErrorAction SilentlyContinue

Step 'unregister DeskBand'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'uninstall-deskband.ps1')

if ($KeepFiles) {
    Step 'keep install files (-KeepFiles)'
} elseif (-not (Test-SafeInstallDir $InstallDir)) {
    Step "skip removing $InstallDir"
    Write-Host '  this folder does not look like a QuadVitals install folder; left untouched' -ForegroundColor Yellow
    Write-Host '  delete it by hand if you are sure' -ForegroundColor Yellow
} else {
    Step "remove $InstallDir"
    if (Test-Path -LiteralPath $InstallDir) {
        # The band DLL is mapped by Explorer, so an elevated delete cannot touch it while the shell runs.
        # Stop the shell here and leave starting it to the unelevated installer: an elevated process
        # must never start Explorer. Without this the uninstall left 19 files in Program Files because
        # the delete happens in an elevated script.
        if (@(Get-Process -Name explorer -ErrorAction SilentlyContinue).Count -gt 0) {
            Write-Host '  stopping Explorer to release the taskbar component'
            Get-Process -Name explorer -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Milliseconds 1500
        }
        try {
            Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction Stop
            Write-Host '  removed'
        } catch {
            Write-Host "  could not remove everything: $($_.Exception.Message)" -ForegroundColor Yellow
        }
        # A recursive delete can return without an exception and still leave locked files behind, so
        # the folder is checked afterwards rather than trusting the call. Removing it at logon is not
        # an option under Program Files (the user cannot delete there); the reboot queue runs as SYSTEM.
        if (Test-Path -LiteralPath $InstallDir) {
            $left = @(Get-ChildItem -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue |
                      Sort-Object FullName -Descending)
            foreach ($item in $left) { Schedule-DeleteAtReboot $item.FullName }
            Schedule-DeleteAtReboot $InstallDir
            Write-Host ("  still in use: {0} item(s) scheduled for the next restart" -f $left.Count) -ForegroundColor Yellow
            Write-Host '  restart Windows to finish the removal' -ForegroundColor Yellow
        }
    } else {
        Write-Host '  not present'
    }
}

# ---------------------------------------------------------------- legacy layout ----
# Builds up to 1.2.0 installed into %LOCALAPPDATA%. An upgrade removes that copy, but a failed or
# skipped upgrade can leave it behind; it must not stay, because that folder is what made the
# highest-privilege logon task a local privilege escalation.
$legacyDir = Join-Path $env:LOCALAPPDATA 'QuadVitals'
$legacyMarkers = @('QuadVitals.Agent.exe', 'QuadVitals.Core.dll', 'QuadVitals.UI.dll', 'QuadVitalsDeskBand.dll')
$legacyLooksLikeOurs = $false
foreach ($marker in $legacyMarkers) {
    if (Test-Path -LiteralPath (Join-Path $legacyDir $marker)) { $legacyLooksLikeOurs = $true }
}
if (@(Get-ChildItem -LiteralPath $legacyDir -Filter 'QuadVitalsDeskBand-*.dll' -File -ErrorAction SilentlyContinue).Count -gt 0) {
    $legacyLooksLikeOurs = $true
}
if ($legacyDir -ne $InstallDir -and (Test-Path -LiteralPath $legacyDir) -and $legacyLooksLikeOurs) {
    Step "remove old per-user install $legacyDir"
    Remove-Item -LiteralPath $legacyDir -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $legacyDir) {
        Get-ChildItem -LiteralPath $legacyDir -ErrorAction SilentlyContinue | ForEach-Object {
            Schedule-DeleteAtReboot $_.FullName
        }
        Schedule-DeleteAtReboot $legacyDir
        Write-Host '  still in use; scheduled for the next restart' -ForegroundColor Yellow
    }
}

# ------------------------------------------------------------ uninstaller copies ----
# The uninstaller runs from a copy under ProgramData; each run leaves its own folder behind. Clean
# the ones that are not in use and queue the rest.
$relocatedRoot = Join-Path $env:ProgramData 'QuadVitals\temp'
if (Test-Path -LiteralPath $relocatedRoot) {
    Get-ChildItem -LiteralPath $relocatedRoot -Directory -Filter 'QuadVitals-Uninstall-*' -ErrorAction SilentlyContinue | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $_.FullName) {
            Get-ChildItem -LiteralPath $_.FullName -File -ErrorAction SilentlyContinue | ForEach-Object {
                Schedule-DeleteAtReboot $_.FullName
            }
            Schedule-DeleteAtReboot $_.FullName
        }
    }
}

$dataDir = Join-Path $env:APPDATA 'QuadVitals'
if ($RemoveSettings) {
    Step "remove user data $dataDir"
    if (Test-Path -LiteralPath $dataDir) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
} else {
    Write-Host ''
    Write-Host "  user settings kept: $dataDir" -ForegroundColor DarkGray
    Write-Host '  (use -RemoveSettings to delete settings.json and crash logs)'
}

Write-Host ''
Write-Host 'Uninstalled. The taskbar entry disappears after Explorer re-reads the toolbar list;' -ForegroundColor Green
Write-Host 'if it lingers, restart Explorer or uncheck Toolbars -> QuadVitals.'
