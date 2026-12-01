# QuadVitals installer.
#
# Copies a built tree into the Program Files install folder (administrator-only), registers the
# DeskBand for the current user (HKCU), creates the logon task when asked, and starts the agent.
# The folder is deliberately not writable by the logged-on user: the sensor host runs with the
# highest privileges, so a user-writable folder would let any process of that user replace it.
#
#   powershell -File scripts\install.ps1                 # task follows settings.json preference
#   powershell -File scripts\install.ps1 -Task           # force the logon task
#   powershell -File scripts\install.ps1 -NoTask         # never create the task
#   powershell -File scripts\install.ps1 -InstallDir 'D:\Apps\QuadVitals'
#
# Needs administrator rights for the file copy; a hand run raises one UAC prompt.
#
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'QuadVitals'),
    [string]$SetupExe = '',
    [switch]$Task,
    [switch]$NoTask,
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'build\out'
$agentOut = Join-Path $out 'agent'
$sensorOut = Join-Path $out 'sensorhost'
$uiOut = Join-Path $out 'ui'
$bandOut = Join-Path $out 'deskband'

function Step([string]$text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }

# The install target must be a folder only an administrator can write to. Roots, Windows, ProgramData
# and everything under the user profile are refused, the same rules InstallerCore.ValidateInstallDir
# enforces in the wizard; Program Files and its children are the expected case.
function Test-InstallDir([string]$Dir) {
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
    return $true
}

if (-not (Test-InstallDir $InstallDir)) {
    Write-Host ''
    Write-Host "refusing to install into $InstallDir" -ForegroundColor Red
    Write-Host '  pick a folder only an administrator can write to (the default is %ProgramFiles%\QuadVitals)' -ForegroundColor Yellow
    exit 2
}

# The file copy needs administrator rights. The wizard already elevates; a hand run re-launches itself
# through cmd.exe, which keeps the UAC prompt on a Microsoft-signed publisher.
function Test-Elevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Elevated)) {
    $log = Join-Path $env:TEMP 'QuadVitals-install-elevated.log'
    $inner = 'powershell -NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -InstallDir "' + $InstallDir + '"'
    if ($Task) { $inner += ' -Task' }
    if ($NoTask) { $inner += ' -NoTask' }
    if ($NoStart) { $inner += ' -NoStart' }
    $inner += ' > "' + $log + '" 2>&1'
    Write-Host 'requesting elevation (one UAC prompt)...'
    $proc = $null
    try {
        $proc = Start-Process cmd -ArgumentList '/c', $inner -Verb RunAs -PassThru -Wait -WindowStyle Hidden
    } catch {
        Write-Host ''
        Write-Host '  elevation cancelled: nothing was installed' -ForegroundColor Yellow
        exit 2
    }
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Encoding UTF8 | ForEach-Object { "  | $_" } }
    exit $proc.ExitCode
}

# ---------------------------------------------------------------- source files ----
Step 'check build outputs'
$required = @(
    @{ Src = (Join-Path $agentOut 'QuadVitals.Agent.exe');      Dst = 'QuadVitals.Agent.exe' },
    @{ Src = (Join-Path $sensorOut 'QuadVitals.SensorHost.exe'); Dst = 'QuadVitals.SensorHost.exe' },
    @{ Src = (Join-Path $agentOut 'QuadVitals.Core.dll');       Dst = 'QuadVitals.Core.dll' },
    @{ Src = (Join-Path $agentOut 'tray.ico');                  Dst = 'tray.ico' },
    @{ Src = (Join-Path $uiOut 'QuadVitals.Settings.exe');      Dst = 'QuadVitals.Settings.exe' },
    @{ Src = (Join-Path $uiOut 'QuadVitals.UI.dll');            Dst = 'QuadVitals.UI.dll' },
    @{ Src = (Join-Path $bandOut 'QuadVitalsDeskBand.dll');     Dst = 'QuadVitalsDeskBand.dll' },
    # licence + third-party notices must ship with the binaries (MPL 2.0 / Apache 2.0)
    @{ Src = (Join-Path $root 'LICENSE');                       Dst = 'LICENSE' },
    @{ Src = (Join-Path $root 'LICENSE.zh.md');                 Dst = 'LICENSE.zh.md' },
    @{ Src = (Join-Path $root 'THIRD-PARTY-NOTICES.txt');       Dst = 'THIRD-PARTY-NOTICES.txt' }
)
foreach ($item in $required) {
    if (-not (Test-Path -LiteralPath $item.Src)) {
        throw "missing $($item.Src) - run scripts\build-agent.ps1, build-ui.ps1 and build-deskband.ps1 first"
    }
}

. (Join-Path $PSScriptRoot 'sensor-runtime.ps1')
$optional = @(Get-SensorRuntimeFiles $agentOut | ForEach-Object { @{ Src = $_.FullName; Dst = $_.Name } })
if ($optional.Count -eq 0) {
    Write-Host "  warning: sensor runtime missing - CPU temperature, power and fans will show '--'" -ForegroundColor Yellow
}
foreach ($item in $optional) {
    if (-not (Test-Path -LiteralPath $item.Src)) {
        Write-Host "  warning: $($item.Dst) missing - CPU temperature will show '--'" -ForegroundColor Yellow
    }
}

# ---------------------------------------------------------------- stop processes ----
# This script runs elevated, which is exactly why ending processes happens here and not in the
# installer window: the window is per-user and can never end an agent started by the highest-privilege
# logon task. stop-quadvitals.ps1 prints QV-STOP-OK, or QV-STOP-FAILED lines the window turns into a
# "cannot close" page.
Step 'stop running QuadVitals processes'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'stop-quadvitals.ps1') -InstallDir $InstallDir
if ($LASTEXITCODE -ne 0) {
    # A surviving process means a locked directory and a half-copied install; stop before touching files.
    throw "QuadVitals is still running (QV-STOP-FAILED above); close it, then run the installer again"
}

# ---------------------------------------------------------------- legacy driver service ----
# An upgrade from the WinRing0 chain leaves a kernel service behind. Deleting it here stops the
# service manager from retrying a driver this build no longer uses.
. (Join-Path $PSScriptRoot 'legacy-agent-service.ps1')
Remove-LegacyAgentServices

# ---------------------------------------------------------------- install dir ----
# Program Files inherits its ACL: Users read + execute, administrators and SYSTEM full control.
# There is no write probe anymore: the sensor driver lives in the system driver store since PawnIO
# replaced WinRing0, so the folder does not need to be writable at run time.
Step "install to $InstallDir"
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Write-Host '  path: administrator-only (Users: read + execute)'

# ---------------------------------------------------------- legacy per-user install ----
# Builds up to 1.2.0 lived in %LOCALAPPDATA%, which is what made the elevated logon task a local
# privilege escalation. Removing that copy is part of the upgrade, not an optional cleanup.
function Test-OurFolder([string]$Dir) {
    # A failed earlier removal can leave only the band and runtime DLLs behind; recognise those too,
    # otherwise a user-writable copy of the product survives every upgrade.
    foreach ($marker in @('QuadVitals.Agent.exe', 'QuadVitals.Core.dll', 'QuadVitals.UI.dll',
                          'QuadVitals-Uninstall.exe', 'QuadVitalsDeskBand.dll')) {
        if (Test-Path -LiteralPath (Join-Path $Dir $marker)) { return $true }
    }
    if (@(Get-ChildItem -LiteralPath $Dir -Filter 'QuadVitalsDeskBand-*.dll' -File -ErrorAction SilentlyContinue).Count -gt 0) {
        return $true
    }
    return $false
}

$legacyDir = Join-Path $env:LOCALAPPDATA 'QuadVitals'
if ($legacyDir -ne $InstallDir -and (Test-Path -LiteralPath $legacyDir) -and (Test-OurFolder $legacyDir)) {
    Step "remove old per-user install $legacyDir"
    try {
        Remove-Item -LiteralPath $legacyDir -Recurse -Force -ErrorAction Stop
        Write-Host '  removed'
    } catch {
        # The old band DLL is mapped by Explorer until the shell restarts. Queue what is left for the
        # next restart instead of leaving a user-writable copy behind indefinitely.
        Write-Host "  some files are still in use; scheduled for the next restart: $legacyDir" -ForegroundColor Yellow
        if (-not ('QVInstallNative' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QVInstallNative {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
}
'@
        }
        foreach ($item in @(Get-ChildItem -LiteralPath $legacyDir -Recurse -Force -ErrorAction SilentlyContinue | Sort-Object FullName -Descending)) {
            try { [void][QVInstallNative]::MoveFileEx($item.FullName, $null, 4) } catch { }
        }
        try { [void][QVInstallNative]::MoveFileEx($legacyDir, $null, 4) } catch { }
    }
}

# ---------------------------------------------------------------- uninstaller copy ----
# The uninstaller hands the work to a copy outside its own folder. That copy lives in ProgramData,
# not %TEMP%: a copy under the user profile can be replaced between the copy and the launch. Users
# keep write access so the unelevated uninstaller can still create that folder.
$relocated = Join-Path $env:ProgramData 'QuadVitals\temp'
New-Item -ItemType Directory -Path $relocated -Force | Out-Null
& icacls $relocated /grant '*S-1-5-32-545:(OI)(CI)M' /T /C | Out-Null
# The root shell outlives the uninstall (its temp folder is in use until the process exits), so the
# user-level cleanup at the next sign-in needs to be allowed to remove it once it is empty. Delete
# rights only: the updates folder carries its own protected DACL and stays closed to the user.
& icacls (Split-Path -Parent $relocated) /grant '*S-1-5-32-545:(D)' /C | Out-Null

# ---------------------------------------------------------------- release band ----
# ---------------------------------------------------------------- locked band dll ----
# No band toggling here on purpose: hiding the band makes Explorer ask "是否要在任务栏上显示…" when it
# is shown again, and the hide does not actually release the loaded DLL anyway (measured: HideDeskBand
# returns S_OK while the module stays mapped). The copy step below falls back to a versioned file name
# instead, so the upgrade works and the taskbar is left alone.

# ---------------------------------------------------------------- copy ----
Step 'copy files'

function Copy-WithRetry([string]$Source, [string]$Destination) {
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            Copy-Item -LiteralPath $Source -Destination $Destination -Force -ErrorAction Stop
            return
        } catch {
            if ($attempt -eq 4) {
                throw "cannot write $Destination ($($_.Exception.Message))"
            }
            # Locked files here are the band DLL and the exes stopped above. The band falls back to a
            # versioned name below; anything else needs Explorer restarted, which the wizard does
            # from its unelevated process after this script returns.
            Start-Sleep -Milliseconds 700
        }
    }
}
$bandDllDst = Join-Path $InstallDir 'QuadVitalsDeskBand.dll'
foreach ($item in $required) {
    $target = Join-Path $InstallDir $item.Dst

    if ($item.Dst -eq 'QuadVitalsDeskBand.dll') {
        # Explorer keeps the loaded band DLL mapped even after the band is hidden, so an upgrade that
        # overwrites it in place can fail with "file in use" for as long as the shell lives. Falling
        # back to a versioned file name keeps the upgrade working without an Explorer restart.
        try {
            Copy-WithRetry $item.Src $bandDllDst
        } catch {
            $version = (Get-Item -LiteralPath $item.Src).VersionInfo.FileVersion
            if (-not $version) { $version = 'new' }
            $bandDllDst = Join-Path $InstallDir ('QuadVitalsDeskBand-{0}.dll' -f $version)
            Write-Host "  the old band DLL is still loaded by Explorer; installing as $(Split-Path -Leaf $bandDllDst)" -ForegroundColor Yellow
            Copy-WithRetry $item.Src $bandDllDst
        }
    } else {
        Copy-WithRetry $item.Src $target
    }

    Write-Host "  $($item.Dst)"
}
foreach ($item in $optional) {
    if (Test-Path -LiteralPath $item.Src) {
        Copy-WithRetry $item.Src (Join-Path $InstallDir $item.Dst)
        Write-Host "  $($item.Dst)"
    }
}

# ---------------------------------------------------------------- uninstaller copy ----
# The wizard runs unelevated, so it cannot place this copy itself. Without it, 应用和功能 and the
# start-menu entry point at the downloaded exe, which the user may delete right after installing.
if ($SetupExe -and (Test-Path -LiteralPath $SetupExe)) {
    $uninstallTarget = Join-Path $InstallDir 'QuadVitals-Uninstall.exe'
    if (-not [string]::Equals([IO.Path]::GetFullPath($SetupExe), [IO.Path]::GetFullPath($uninstallTarget), [StringComparison]::OrdinalIgnoreCase)) {
        Copy-WithRetry $SetupExe $uninstallTarget
        Write-Host '  QuadVitals-Uninstall.exe'
    }
}

# ---------------------------------------------------------------- register band ----
# Registering also tells the shell the registration changed. Do NOT ask it to show the band: ShowDeskBand
# makes Explorer raise its own two dialogs ("是否要在任务栏上显示 QuadVitals 工具栏?" and "工具栏与此版本的
# Windows 不兼容"), and answering those races the shell. A band the user already enabled comes back by
# itself; a fresh install gets it by ticking 右键任务栏 -> 工具栏 (a local check keeps that call dead
# keeps the show call from returning).
Step 'register DeskBand (per-user)'
# The shell re-read is an optimisation (an already enabled band comes back by itself). It needs a
# live Explorer: without one - a session 0 install, a CI box - the call fails on its COM refresh and
# would abort a registration that already landed in HKCU. Skip it there; the shell picks the band up
# at the next sign-in.
$bandArgs = @('-DllPath', $bandDllDst)
if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) {
    $bandArgs += '-NoRefresh'
    Write-Host '  no Explorer in this session; the registration takes effect at the next sign-in' -ForegroundColor DarkGray
}
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'install-deskband.ps1') @bandArgs



# ---------------------------------------------------------------- logon task ----
# Driver installation reuses the installer's elevation and never removes a shared driver.
Step 'install sensor driver'
$driverResult = if ($optional.Count -gt 0) { Install-PawnIoDriver (Join-Path $agentOut 'PawnIO_setup.exe') } else { 0 }
$driverRebootRequired = $driverResult -eq 3010
if ($driverRebootRequired) { Write-Host 'QV-PAWNIO-REBOOT: Windows restart required for the sensor driver' -ForegroundColor Yellow }

# ---------------------------------------------------------------- logon task ----
# The dashboard's "start with Windows" checkbox writes a preference; honour it here so the
# checkbox is not a dead setting. -Task/-NoTask override the file.
$wantTask = $false
$monitorOnBattery = $false
$settingsPath = Join-Path $env:APPDATA 'QuadVitals\settings.json'
if (Test-Path -LiteralPath $settingsPath) {
    try {
        $preference = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        $wantTask = [bool]$preference.startAgentWithWindows
        $monitorOnBattery = [bool]$preference.monitorOnBattery
    } catch {
        Write-Host '  settings.json could not be parsed; task preference ignored' -ForegroundColor Yellow
    }
}

if ($NoTask) {
    Write-Host ''
    Write-Host '  logon task skipped (-NoTask). Run scripts\install-agent-task.ps1 when needed.' -ForegroundColor Yellow
} elseif (-not $Task -and -not $wantTask) {
    Write-Host ''
    Write-Host '  logon task skipped: startAgentWithWindows is false in settings.json' -ForegroundColor DarkGray
    Write-Host '  (use -Task to force it, or tick the box in the dashboard and install again)'
} else {
    Step 'install logon task (one UAC prompt)'
    # The old single-process build created "QuadVitals Agent"; two agents at logon would fight for
    # the shared-memory channel. cmd swallows the "not found" on a machine that never had it, which
    # PowerShell would turn into a terminating error.
    & cmd.exe /c 'schtasks /Delete /TN "QuadVitals Agent" /F >nul 2>&1'
    # Cancelling the UAC prompt must not abort the install: the files and the band registration are
    # already in place, and the only thing missing is autostart. Report it and carry on.
    try {
        $taskArgs = @('-AgentExe', (Join-Path $InstallDir 'QuadVitals.SensorHost.exe'), '-TaskName', 'QuadVitals Sensor')
        if ($monitorOnBattery) { $taskArgs += '-MonitorOnBattery' }
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'install-agent-task.ps1') @taskArgs
        if ($LASTEXITCODE -ne 0) { throw "install-agent-task.ps1 exit code $LASTEXITCODE" }
    } catch {
        Write-Host ''
        Write-Host ('  logon task NOT created: ' + $_.Exception.Message) -ForegroundColor Yellow
        Write-Host '  install continues; run scripts\install-agent-task.ps1 later to add it.' -ForegroundColor Yellow
    }
}

# Autostart for the unelevated agent: HKCU Run needs no rights and no task file. It follows the same
# preference as the host task so "start with Windows" stays a single switch in the dashboard.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($Task -or $wantTask) {
    $runValue = '"' + (Join-Path $InstallDir 'QuadVitals.Agent.exe') + '" --quiet'
    Set-ItemProperty -Path $runKey -Name 'QuadVitals Agent' -Value $runValue -ErrorAction SilentlyContinue
} else {
    Remove-ItemProperty -Path $runKey -Name 'QuadVitals Agent' -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- start ----
if (-not $NoStart -and -not $driverRebootRequired) {
    Step 'start sensor host and agent'
    # The host must run elevated: this script already is, so a plain start inherits the token.
    $hostExe = Join-Path $InstallDir 'QuadVitals.SensorHost.exe'
    if (Get-ScheduledTask -TaskName 'QuadVitals Sensor' -ErrorAction SilentlyContinue) {
        # Prefer the task so the process is owned by the same path the next logon uses.
        & cmd.exe /c 'schtasks /Run /TN "QuadVitals Sensor" >nul 2>&1'
    }
    if (-not (Get-Process -Name 'QuadVitals.SensorHost' -ErrorAction SilentlyContinue)) {
        Start-Process -FilePath $hostExe
    }
    Start-Sleep -Seconds 2

    # The agent must NOT inherit this elevated token: it owns the tray, the dashboard entry and the
    # shared-memory publisher, none of which need an administrator. Explorer launches it with the
    # user's normal token; the plain start is only the fallback for a machine without a shell.
    $agentExe = Join-Path $InstallDir 'QuadVitals.Agent.exe'
    Start-Process -FilePath 'explorer.exe' -ArgumentList ('"' + $agentExe + '"')
    Start-Sleep -Seconds 3
    if (-not (Get-Process -Name 'QuadVitals.Agent' -ErrorAction SilentlyContinue)) {
        Start-Process -FilePath $agentExe
        Start-Sleep -Seconds 2
    }
    $hostProcess = Get-Process -Name 'QuadVitals.SensorHost' -ErrorAction SilentlyContinue | Select-Object -First 1
    $agent = Get-Process -Name 'QuadVitals.Agent' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($hostProcess) { Write-Host ("  sensor host up (pid {0})" -f $hostProcess.Id) -ForegroundColor Green }
    else { Write-Host '  sensor host did NOT start (see %APPDATA%\QuadVitals\agent-temp.log)' -ForegroundColor Red }
    if ($agent) { Write-Host ("  agent up (pid {0})" -f $agent.Id) -ForegroundColor Green }
    else { Write-Host '  agent did NOT start (see %APPDATA%\QuadVitals\agent-crash.log)' -ForegroundColor Red }
}

Write-Host ''
Write-Host 'Installed.' -ForegroundColor Green
Write-Host 'If it is missing: right-click the taskbar -> Toolbars -> check "QuadVitals"'
Write-Host '  (Windows asking whether the toolbar is compatible is normal; choose Yes)'
Write-Host ''
Write-Host "Settings : $env:APPDATA\QuadVitals\settings.json"
Write-Host "Install  : $InstallDir"
if ($driverRebootRequired) { exit 3010 }
