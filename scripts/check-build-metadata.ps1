# Build-output metadata gate.
#
# Why: file properties are what update checks, support tools and allow-listing read, and a binary
# compiled without SharedAssemblyInfo still runs. An empty Company/Product/Description/Copyright
# would only be noticed after release, so this gate reads the built artifacts and fails when any
# identity field is blank.
#
# Paths are relative to the repository root unless absolute. Missing files fail the gate: every
# caller that runs this has just built the artifacts, so a missing file means a skipped build.
#
#   powershell -File scripts\maintenance\check-build-metadata.ps1
#   powershell -File scripts\maintenance\check-build-metadata.ps1 -SelfTest
#
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
param(
    [string]$CorePath = 'build\out\core\QuadVitals.Core.dll',
    [string]$AgentPath = 'build\out\agent\QuadVitals.Agent.exe',
    [string]$SensorHostPath = 'build\out\sensorhost\QuadVitals.SensorHost.exe',
    [string]$UiPath = 'build\out\ui\QuadVitals.UI.dll',
    [string]$SettingsPath = 'build\out\ui\QuadVitals.Settings.exe',
    [string]$DeskBandPath = 'build\out\deskband\QuadVitalsDeskBand.dll',
    [switch]$SkipAgent,
    [switch]$SkipUi,
    [switch]$SkipNative,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Resolve-Input([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return '' }
    if ([IO.Path]::IsPathRooted($path)) { return $path }
    return (Join-Path $root $path)
}

function Get-Metadata([string]$path) {
    $full = Resolve-Input $path
    if ($full -eq '' -or -not (Test-Path -LiteralPath $full)) { return $null }
    return (Get-Item -LiteralPath $full).VersionInfo
}

# Returns a comma-separated list of blank identity fields. A missing file is handled by the caller,
# because "file not found" and "file has empty metadata" need different messages.
function Get-MissingFieldText($info) {
    $missing = @()
    if ([string]::IsNullOrWhiteSpace($info.CompanyName)) { $missing += 'Company' }
    if ([string]::IsNullOrWhiteSpace($info.ProductName)) { $missing += 'Product' }
    if ([string]::IsNullOrWhiteSpace($info.FileDescription)) { $missing += 'Description' }
    if ([string]::IsNullOrWhiteSpace($info.LegalCopyright)) { $missing += 'Copyright' }
    return ($missing -join ',')
}

if ($SelfTest) {
    $script:failed = 0
    function Assert-Case([string]$name, [bool]$ok) {
        if ($ok) {
            Write-Host ("  [PASS] " + $name) -ForegroundColor Green
        } else {
            Write-Host ("  [FAIL] " + $name) -ForegroundColor Red
            $script:failed++
        }
    }

    # A stock Windows binary carries a complete version resource: the positive case.
    $goodPath = Join-Path $PSHOME 'powershell.exe'
    $good = Get-Metadata $goodPath
    Assert-Case 'a complete version resource passes' (($null -ne $good) -and ((Get-MissingFieldText $good) -eq ''))

    # All four fields blank: the negative case the gate exists for.
    $empty = [pscustomobject]@{
        CompanyName     = ''
        ProductName     = ''
        FileDescription = ''
        LegalCopyright  = ''
    }
    Assert-Case 'four blank fields are reported' ((Get-MissingFieldText $empty) -eq 'Company,Product,Description,Copyright')

    # A text file has no version resource, so reading it end to end must report the same four.
    $tempDir = Join-Path $root 'build\tmp\metadata-selftest'
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    $tempFile = Join-Path $tempDir 'blank.txt'
    [IO.File]::WriteAllText($tempFile, 'not a binary')
    $textInfo = Get-Metadata $tempFile
    Assert-Case 'a non-binary file reports four fields' ((Get-MissingFieldText $textInfo) -eq 'Company,Product,Description,Copyright')
    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue

    $missingInfo = Get-Metadata (Join-Path $root 'build\tmp\metadata-selftest\no-such.dll')
    Assert-Case 'a missing file resolves to null' ($null -eq $missingInfo)

    if ($script:failed -gt 0) {
        Write-Host ("[check-build-metadata] SELF TEST FAILED: {0} case(s)" -f $script:failed) -ForegroundColor Red
        exit 1
    }
    Write-Host '[check-build-metadata] self test PASS (4 cases)' -ForegroundColor Green
    exit 0
}

if ($SkipAgent) { $AgentPath = ''; $SensorHostPath = '' }
if ($SkipUi) { $UiPath = ''; $SettingsPath = '' }
if ($SkipNative) { $DeskBandPath = '' }

$entries = @(
    @{ Label = 'Core'; Path = $CorePath },
    @{ Label = 'Agent'; Path = $AgentPath },
    @{ Label = 'SensorHost'; Path = $SensorHostPath },
    @{ Label = 'UI'; Path = $UiPath },
    @{ Label = 'Settings'; Path = $SettingsPath },
    @{ Label = 'DeskBand'; Path = $DeskBandPath }
)

$errors = 0
Write-Host '[check-build-metadata] reading built artifacts'
foreach ($entry in $entries) {
    if ([string]::IsNullOrWhiteSpace($entry.Path)) { continue }

    $info = Get-Metadata $entry.Path
    if ($null -eq $info) {
        Write-Host ("  [FAIL] {0}: file not found ({1})" -f $entry.Label, (Resolve-Input $entry.Path)) -ForegroundColor Red
        $errors++
        continue
    }

    $missing = Get-MissingFieldText $info
    if ($missing -ne '') {
        Write-Host ("  [FAIL] {0}: blank {1}" -f $entry.Label, $missing) -ForegroundColor Red
        $errors++
        continue
    }

    Write-Host ("  [ok]   {0}: {1} / {2}" -f $entry.Label, $info.CompanyName, $info.ProductName) -ForegroundColor Green
}

if ($errors -gt 0) {
    Write-Host ("[check-build-metadata] FAILED: {0} artifact(s)" -f $errors) -ForegroundColor Red
    exit 1
}
Write-Host '[check-build-metadata] PASS' -ForegroundColor Green
exit 0
