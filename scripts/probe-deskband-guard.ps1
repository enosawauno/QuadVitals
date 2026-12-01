# Build and run the DeskBand guard probe.
#
#   powershell -File scripts\probe-deskband-guard.ps1
#   powershell -File scripts\probe-deskband-guard.ps1 -NoRun   # compile only
#
# The band's callbacks are function-try-blocks; this probe throws through the same pattern with the
# same compiler and checks the fault counter that disarms the timer. See probe-deskband-guard.cpp.
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
param([switch]$NoRun)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'native-toolchain.ps1')

if (-not (Test-Path -LiteralPath $cl))  { throw "cl.exe not found: $cl" }
if (-not (Test-Path -LiteralPath $inc)) { throw "Windows SDK headers not found: $inc" }

$outDir = Join-Path $root 'build\tmp'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$exe = Join-Path $outDir 'guard-probe.exe'
$src = Join-Path $root 'src\QuadVitals.DeskBand'

& $cl /nologo /EHsc /O2 /MT /GS /W3 /utf-8 /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /D_WIN32_WINNT=0x0601 `
  /I"$vc\include" `
  /I"$inc\ucrt" `
  /I"$inc\um" `
  /I"$inc\shared" `
  /I"$src" `
  /Fo:"$outDir\\" `
  /Fe:"$exe" `
  (Join-Path $PSScriptRoot 'probe-deskband-guard.cpp') `
  /link /LIBPATH:"$vc\lib\x64" /LIBPATH:"$umLib" /LIBPATH:"$ucrtLib" `
  user32.lib gdi32.lib advapi32.lib

if ($LASTEXITCODE -ne 0) { throw "cl.exe failed with $LASTEXITCODE" }
if ($NoRun) { return }

& $exe
exit $LASTEXITCODE
