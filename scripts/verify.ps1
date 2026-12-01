# Full local check: Core assertions + UI/Agent compile + behaviour suites + native build check + DPI probe.
# Runtime agent tests are opt-in because they stop an already-running tray agent.
# ASCII-only: PowerShell 5.1 misreads BOM-less UTF-8 as GBK.
param(
    [switch]$Runtime,
    [int]$SoakSeconds = 0,
    [switch]$SkipUi,
    [switch]$SkipAgent,
    [switch]$SkipNative,
    [switch]$SkipProbe,
    [string]$ReleaseVersion = '',
    [switch]$ReleaseLocalOnly,
    [switch]$Timings
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$failed = 0
$stepTimes = New-Object System.Collections.Generic.List[object]
$totalWatch = [Diagnostics.Stopwatch]::StartNew()
$gateBandName = 'QuadVitalsDeskBandGateCheck'

function Invoke-Step([string]$title, [string]$script, [string[]]$arguments) {
    Write-Host ''
    Write-Host "== $title" -ForegroundColor Cyan
    # Out-Host: the caller discards this function's return value, and a child process's stdout would
    # otherwise be captured into it - the step would run with its whole log thrown away.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root $script) @arguments | Out-Host
    $watch.Stop()
    $seconds = [math]::Round($watch.Elapsed.TotalSeconds, 1)
    $script:stepTimes.Add([pscustomobject]@{ Step = $title; Seconds = $seconds })
    if ($Timings) { Write-Host ("[verify] {0,6:N1}s  {1}" -f $seconds, $title) -ForegroundColor DarkGray }
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[verify] FAILED: $title (exit $LASTEXITCODE)" -ForegroundColor Red
        $script:failed++
        return $false
    }
    return $true
}

Push-Location $root
try {
    [void](Invoke-Step 'Core build + assertions' 'scripts\build-core.ps1' @())

    if (-not $SkipUi) {
        [void](Invoke-Step 'UI/Settings compile (temp output)' 'scripts\build-ui.ps1' @('-NoRun', '-SkipCore', '-OutDir', 'build\tmp\ui-check'))
        # Behaviour tests: drag / delete / edit-mode rules of the element list. Reuses the build above.
        [void](Invoke-Step 'UI behaviour regression (drag/delete/edit mode)' 'scripts\test-ui-regression.ps1' @('-Reuse', '-OutDir', 'build\tmp\ui-check'))
        # Setup wizard: welcome page copy, finish-page exits, cancel, failure wording. Compiles the
        # installer sources as a DLL and drives the same methods the buttons call.
        [void](Invoke-Step 'Setup wizard behaviour regression' 'scripts\test-setup-regression.ps1' @())
    } else {
        Write-Host '[verify] UI compile skipped (-SkipUi)' -ForegroundColor Yellow
    }

    if (-not $SkipAgent) {
        [void](Invoke-Step 'Agent compile (temp output)' 'scripts\build-agent.ps1' @('-SkipCore', '-OutDir', 'build\tmp\agent-check'))
        [void](Invoke-Step 'Sensor host compile (temp output)' 'scripts\build-sensorhost.ps1' @('-SkipCore', '-OutDir', 'build\tmp\sensorhost-check'))
        [void](Invoke-Step 'Temperature startup recovery regression' 'scripts\test-temperature-recovery.ps1' @())
        [void](Invoke-Step 'Sensor dependency regression' 'scripts\test-sensor-runtime.ps1' @())
    } else {
        Write-Host '[verify] Agent compile skipped (-SkipAgent)' -ForegroundColor Yellow
    }

    if (-not $SkipNative) {
        [void](Invoke-Step 'native DeskBand compile check' 'scripts\build-deskband.ps1' @('-Name', $gateBandName))
        [void](Invoke-Step 'DeskBand guard probe (fault counter + boundary)' 'scripts\probe-deskband-guard.ps1' @())
    } else {
        Write-Host '[verify] native compile skipped (-SkipNative)' -ForegroundColor Yellow
    }

    # Release identity: every shipped binary must carry Company/Product/Description/Copyright.
    $metadataArgs = @('-CorePath', 'build\out\core\QuadVitals.Core.dll')
    if ($SkipAgent) {
        $metadataArgs += '-SkipAgent'
    } else {
        $metadataArgs += @('-AgentPath', 'build\tmp\agent-check\QuadVitals.Agent.exe')
        $metadataArgs += @('-SensorHostPath', 'build\tmp\sensorhost-check\QuadVitals.SensorHost.exe')
    }
    if ($SkipUi) {
        $metadataArgs += '-SkipUi'
    } else {
        $metadataArgs += @('-UiPath', 'build\tmp\ui-check\QuadVitals.UI.dll')
        $metadataArgs += @('-SettingsPath', 'build\tmp\ui-check\QuadVitals.Settings.exe')
    }
    if ($SkipNative) {
        $metadataArgs += '-SkipNative'
    } else {
        $metadataArgs += @('-DeskBandPath', ("build\out\deskband\{0}.dll" -f $gateBandName))
    }
    [void](Invoke-Step 'build metadata (Company/Product/Description/Copyright)' 'scripts\check-build-metadata.ps1' $metadataArgs)

    if (-not $SkipProbe) {
        [void](Invoke-Step 'off-screen DPI render probe' 'scripts\probe-deskband-render.ps1' @())
    } else {
        Write-Host '[verify] render probe skipped (-SkipProbe)' -ForegroundColor Yellow
    }

    [void](Invoke-Step 'install location gate (elevated binaries in Program Files)' 'scripts\maintenance\check-install-location.ps1' @())


    if ($Runtime) {
        Write-Host '[verify] runtime tests stop/restart the tray agent' -ForegroundColor Yellow
        [void](Invoke-Step 'Agent lifecycle + settings reload' 'scripts\test-all.ps1' @('-SkipSoak'))
    }

    if ($SoakSeconds -gt 0) {
        Write-Host "[verify] soak will run for $SoakSeconds s" -ForegroundColor Yellow
        [void](Invoke-Step 'stability soak' 'scripts\soak-test.ps1' @('-Seconds', "$SoakSeconds"))
    }

    if ($ReleaseVersion) {
        $releaseArgs = @('-Version', $ReleaseVersion)
        if ($ReleaseLocalOnly) { $releaseArgs += '-LocalOnly' }
        [void](Invoke-Step 'release completeness' 'scripts\maintenance\check-release-complete.ps1' $releaseArgs)
    }
}
finally {
    Pop-Location
    $gateFiles = Join-Path $root ("build\out\deskband\{0}.*" -f $gateBandName)
    Remove-Item -Path $gateFiles -Force -ErrorAction SilentlyContinue
}

Write-Host ''
$totalWatch.Stop()
# 每步耗时按大到小排，顺序就是“想提速先动谁”。
foreach ($entry in ($stepTimes | Sort-Object Seconds -Descending)) {
    Write-Host ("  {0,6:N1}s  {1}" -f $entry.Seconds, $entry.Step) -ForegroundColor DarkGray
}
Write-Host ("  {0,6:N1}s  total" -f $totalWatch.Elapsed.TotalSeconds) -ForegroundColor DarkGray

if ($failed -gt 0) {
    Write-Host "[verify] FAILED: $failed step(s)" -ForegroundColor Red
    exit 1
}
Write-Host '[verify] PASS' -ForegroundColor Green
exit 0
