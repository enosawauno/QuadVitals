# Build QuadVitals.SensorHost (elevated sensor host) against QuadVitals.Core.
# Roslyn csc only: no .NET SDK is required.
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
param([switch]$SkipCore, [string]$OutDir = '')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csc = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "Roslyn csc not found: $csc" }

if (-not $SkipCore) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build-core.ps1') -NoRun | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "core build failed" }
    "core rebuilt"
}

$coreDll = Join-Path $root 'build\out\core\QuadVitals.Core.dll'
if (-not (Test-Path -LiteralPath $coreDll)) { throw "missing $coreDll" }

$outDir = if ($OutDir) { if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir } } else { Join-Path $root 'build\out\sensorhost' }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$exe = Join-Path $outDir 'QuadVitals.SensorHost.exe'
# The diagnostics writer is shared with the agent: both processes leave their breadcrumbs in the
# same agent-temp.log, which is what the feedback bundle and the troubleshooting steps point at.
$sources = @()
$sources += @(Get-ChildItem -Path (Join-Path $root 'src\QuadVitals.SensorHost') -Filter '*.cs' | ForEach-Object { $_.FullName })
$sources += (Join-Path $root 'src\QuadVitals.Agent\TemperatureLog.cs')

$icon = Join-Path $root 'assets\icon\app.ico'
$iconArg = if (Test-Path -LiteralPath $icon) { '/win32icon:' + $icon } else { $null }

& $csc /nologo /target:winexe /langversion:7.3 /codepage:65001 /platform:x64 /optimize+ /debug- `
    /out:"$exe" `
    /r:"$coreDll" `
    /r:System.Core.dll `
    $iconArg `
    $sources `
    (Join-Path $root 'src\SharedAssemblyInfo.cs')
if ($LASTEXITCODE -ne 0) { throw "sensor host build failed ($LASTEXITCODE)" }

"sensor host -> $exe"

# The host loads LHM by reflection, so the runtime DLLs must sit next to it. Copy them from the
# agent output when it has them; otherwise leave the folder complete-but-degraded.
. (Join-Path $PSScriptRoot 'sensor-runtime.ps1')
$libDir = if ($env:QUADVITALS_LIB) { $env:QUADVITALS_LIB } else { Join-Path $root 'lib' }
$sensorFiles = @(Get-SensorRuntimeFiles $libDir)
foreach ($file in $sensorFiles) { Copy-Item -LiteralPath $file.FullName -Destination $outDir -Force }
$coreCopy = Join-Path $outDir 'QuadVitals.Core.dll'
Copy-Item -LiteralPath $coreDll -Destination $coreCopy -Force

foreach ($doc in @('LICENSE', 'LICENSE.zh.md', 'THIRD-PARTY-NOTICES.txt')) {
    $src = Join-Path $root $doc
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $outDir $doc) -Force }
}
