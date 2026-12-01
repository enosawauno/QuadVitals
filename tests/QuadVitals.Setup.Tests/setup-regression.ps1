# Behaviour regression suite for the installer / uninstaller wizard.
#
# Why this file exists: every rule below was broken at least once, and the only check back then was a
# throwaway --preview screenshot under build\tmp - which nothing ever ran. So each rule is now one
# assertion against the real WPF code (the same methods the buttons call), and scripts\verify.ps1 runs
# it on every pre-push. Delete or weaken an assertion only together with the rule it protects.
#
# ASCII only, on purpose: PS 5.1 reads a BOM-less UTF-8 file as GBK, and a misread multi-byte comment can
# even swallow the next line. UI strings are therefore built from code points (see the $S_ table).
#
#   powershell -File tests\QuadVitals.Setup.Tests\setup-regression.ps1 -SetupDir build\tmp\setup-check
param(
    [string]$SetupDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $SetupDir) {
    # Default to this checkout's output folder, so the suite needs no machine-specific path.
    $SetupDir = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'build\tmp\setup-check'
}
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName WindowsBase

$asm = [Reflection.Assembly]::LoadFrom((Join-Path $SetupDir 'QuadVitals.Setup.dll'))
$windowType = $asm.GetType('QuadVitals.Setup.SetupWindow')
$coreType = $asm.GetType('QuadVitals.Setup.InstallerCore')
$flags = [Reflection.BindingFlags]'NonPublic,Instance'

$fail = 0
$pass = 0
function Check([string]$what, [bool]$ok, [string]$detail) {
    if ($ok) { $script:pass++; "  PASS  $what $detail" } else { $script:fail++; "  FAIL  $what $detail" }
}

# UI text without literals.
function Str([int[]]$codes) { return (-join ($codes | ForEach-Object { [char]$_ })) }
$S_ADMIN_GRANT      = Str 0x7BA1,0x7406,0x5458,0x6388,0x6743                     # admin authorisation
$S_WILL_CLOSE       = Str 0x4F1A,0x5148,0x5173,0x95ED                            # "will close first"
$S_DOWNLOADED       = Str 0x7F51,0x7EDC,0x4E0B,0x8F7D                            # "downloaded from the web"
$S_RUN_AS_ADMIN     = Str 0x4EE5,0x7BA1,0x7406,0x5458,0x6743,0x9650,0x8FD0,0x884C  # run as administrator
$S_KEEP_SETTINGS    = Str 0x4FDD,0x7559,0x6211,0x7684,0x8BBE,0x7F6E              # keep my settings
$S_START_AFTER      = Str 0x5B89,0x88C5,0x5B8C,0x6210,0x540E,0x7ACB,0x5373,0x542F,0x52A8
$S_DESKTOP_LNK      = Str 0x5728,0x684C,0x9762,0x521B,0x5EFA,0x5FEB,0x6377,0x65B9,0x5F0F
$S_NO_ADMIN_PICKED  = Str 0x672A,0x52FE,0x9009,0x7BA1,0x7406,0x5458,0x6743,0x9650  # "admin was not ticked"
$S_CANCELLED_INSTALL   = Str 0x5DF2,0x53D6,0x6D88,0x5B89,0x88C5                  # install cancelled
$S_CANCELLED_UNINSTALL = Str 0x5DF2,0x53D6,0x6D88,0x5378,0x8F7D                  # uninstall cancelled
$S_TASKMGR          = Str 0x6253,0x5F00,0x4EFB,0x52A1,0x7BA1,0x7406,0x5668       # open task manager
$S_DONE             = Str 0x5B8C,0x6210                                          # done
$S_OPEN_DASHBOARD   = Str 0x6253,0x5F00,0x4EEA,0x8868,0x76D8                     # open dashboard
$S_REINSTALL        = Str 0x91CD,0x65B0,0x5B89,0x88C5                            # reinstall
$S_REUNINSTALL      = Str 0x91CD,0x65B0,0x5378,0x8F7D                            # re-uninstall
$S_BAND_RELOADED    = Str 0x5DF2,0x968F,0x8D44,0x6E90,0x7BA1,0x7406,0x5668       # "band reloaded"
$S_TAGLINE          = Str 0x4EFB,0x52A1,0x680F,0x5E38,0x9A7B,0x663E,0x793A       # the old install tagline
$S_UNINSTALL_LINE   = Str 0x5C06,0x4ECE,0x8FD9,0x53F0,0x7535,0x8111,0x79FB,0x9664  # "removes from this PC"

function New-Win([bool]$uninstall) {
    $ctor = $windowType.GetConstructor([type[]]@([string], [bool], [string]))
    return $ctor.Invoke(@('0.9.0', $uninstall, $null))
}
function Host($win) { return $windowType.GetField('_host', [Reflection.BindingFlags]'NonPublic,Instance').GetValue($win) }
function Core($win) { return $windowType.GetField('_core', [Reflection.BindingFlags]'NonPublic,Instance').GetValue($win) }

function Walk($root) {
    $items = New-Object System.Collections.ArrayList
    $stack = New-Object System.Collections.Stack
    $stack.Push($root)
    while ($stack.Count -gt 0) {
        $node = $stack.Pop()
        if ($node -ne $null) { [void]$items.Add($node) }
        $count = 0
        try { $count = [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($node) } catch { $count = 0 }
        for ($i = 0; $i -lt $count; $i++) {
            $stack.Push([System.Windows.Media.VisualTreeHelper]::GetChild($node, $i))
        }
    }
    return $items
}

function Texts($root) {
    $out = New-Object System.Collections.ArrayList
    foreach ($node in (Walk $root)) {
        if ($node -is [System.Windows.Controls.TextBlock]) { [void]$out.Add([string]$node.Text) }
        elseif ($node -is [System.Windows.Controls.ContentControl] -and $node.Content -is [string]) {
            [void]$out.Add([string]$node.Content)
        }
    }
    return $out
}

function CheckBoxes($root) { return @(Walk $root | Where-Object { $_.GetType().Name -like '*CheckBox*' }) }
function Buttons($root) { return @(Walk $root | Where-Object { $_ -is [System.Windows.Controls.Button] }) }

function Find-Button($root, [string]$label) {
    foreach ($button in (Buttons $root)) {
        if ($button.Content -is [string] -and $button.Content -eq $label) { return $button }
    }
    return $null
}

function Has-Text($root, [string]$needle) {
    foreach ($text in (Texts $root)) {
        if ($text -ne $null -and $text.Contains($needle)) { return $true }
    }
    return $false
}

function Pump([int]$ms) {
    $frame = New-Object System.Windows.Threading.DispatcherFrame
    $timer = New-Object System.Windows.Threading.DispatcherTimer
    $timer.Interval = [TimeSpan]::FromMilliseconds($ms)
    $handler = { $timer.Stop(); $frame.Continue = $false }
    $timer.Add_Tick($handler)
    $timer.Start()
    [System.Windows.Threading.Dispatcher]::PushFrame($frame)
    $timer.Remove_Tick($handler)
}

function Close-Fired($win, [scriptblock]$action) {
    $script:closed = $false
    $handler = { param($s, $e) $script:closed = $true }
    $win.Add_Closing($handler)
    & $action
    $closed = $script:closed
    $win.Remove_Closing($handler)
    return $closed
}

function Click($button) {
    $button.RaiseEvent((New-Object System.Windows.RoutedEventArgs([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent)))
}

# ---- welcome page: no prose, no admin option -------------------------------------------------

$win = New-Win $false
$host1 = Host $win
$boxes = CheckBoxes $host1
Check 'install: two check boxes' ($boxes.Count -eq 2) "(got $($boxes.Count))"
Check 'install: start-after-install box' (($boxes | Where-Object { ([string]$_.Content).Contains($S_START_AFTER) }).Count -eq 1) ''
Check 'install: desktop-shortcut box' (($boxes | Where-Object { ([string]$_.Content).Contains($S_DESKTOP_LNK) }).Count -eq 1) ''
Check 'install: no admin check box' (($boxes | Where-Object { ([string]$_.Content).Contains($S_RUN_AS_ADMIN) }).Count -eq 0) ''
Check 'install: no admin-authorisation line' (-not (Has-Text $host1 $S_ADMIN_GRANT)) ''
Check 'install: no will-close line' (-not (Has-Text $host1 $S_WILL_CLOSE)) ''
Check 'install: no download/SmartScreen line' (-not (Has-Text $host1 $S_DOWNLOADED)) ''
Check 'install: no tagline under the heading' (-not (Has-Text $host1 $S_TAGLINE)) ''

$win2 = New-Win $true
$host2 = Host $win2
$boxes2 = CheckBoxes $host2
Check 'uninstall: one check box' ($boxes2.Count -eq 1) "(got $($boxes2.Count))"
Check 'uninstall: keep-settings box' (($boxes2 | Where-Object { ([string]$_.Content).Contains($S_KEEP_SETTINGS) }).Count -eq 1) ''
Check 'uninstall: no admin-authorisation line' (-not (Has-Text $host2 $S_ADMIN_GRANT)) ''
Check 'uninstall: keeps its removal line' (Has-Text $host2 $S_UNINSTALL_LINE) ''

# ---- finish page: both exits close the window ------------------------------------------------

$showResult = $windowType.GetMethod('ShowResult', [Reflection.BindingFlags]'NonPublic,Instance')
[string]$emptyDir = Join-Path $env:TEMP 'qv-suite-no-install'
[string]$installDirArg = $emptyDir

$win3 = New-Win $false
$showResult.Invoke($win3, [object[]]@($installDirArg)) | Out-Null
$host3 = Host $win3
Check 'finish: no "admin was not picked" warning' (-not (Has-Text $host3 $S_NO_ADMIN_PICKED)) ''
Check 'finish: no task-manager button' ((Find-Button $host3 $S_TASKMGR) -eq $null) ''

$done = Find-Button $host3 $S_DONE
Check 'finish: done button exists' ($done -ne $null) ''
Check 'finish: done closes the window' (Close-Fired $win3 { Click $done }) ''

$win4 = New-Win $false
$showResult.Invoke($win4, [object[]]@($installDirArg)) | Out-Null
$host4 = Host $win4
$dashboard = Find-Button $host4 $S_OPEN_DASHBOARD
Check 'finish: dashboard button exists' ($dashboard -ne $null) ''
Check 'finish: dashboard closes the window' (Close-Fired $win4 { Click $dashboard }) ''

# ---- finish page: the band hint follows what the install actually achieved ---------------------
$rebootWindow = New-Win $false
$windowType.GetField('_rebootRequired', $flags).SetValue($rebootWindow, $true)
$showResult.Invoke($rebootWindow, [object[]]@($installDirArg)) | Out-Null
$rebootText = @(Walk (Host $rebootWindow) | Where-Object { $_ -is [System.Windows.Controls.TextBlock] -and $_.Text.Contains('Windows') })
Check 'finish: a pending sensor driver restart is explained' ($rebootText.Count -gt 0) ''
Check 'finish: no dashboard is offered before the driver restart' ((Find-Button (Host $rebootWindow) $S_OPEN_DASHBOARD) -eq $null) ''
$resultType = $asm.GetType('QuadVitals.Setup.InstallResult')
$successResult = $resultType.GetMethod('Success').Invoke($null, [object[]]@($null))
Check 'silent install: successful work returns zero' ($successResult.ExitCode -eq 0) ''
$successResult.RebootRequired = $true
Check 'silent install: a pending Windows restart returns 3010' ($successResult.ExitCode -eq 3010) ''
$failedResult = $resultType.GetMethod('Failure').Invoke($null, [object[]]@('fixture'))
Check 'silent install: failed work returns an error' ($failedResult.ExitCode -eq 1) ''

$bandField = $windowType.GetField('_bandRestored', [Reflection.BindingFlags]'NonPublic,Instance')
Check 'finish: the band hint has a switch' ($bandField -ne $null) ''

$winBand = New-Win $false
$bandField.SetValue($winBand, $true)
$showResult.Invoke($winBand, [object[]]@($installDirArg)) | Out-Null
Check 'finish: a reloaded band is reported' (Has-Text (Host $winBand) $S_BAND_RELOADED) ''

$winNoBand = New-Win $false
$bandField.SetValue($winNoBand, $false)
$showResult.Invoke($winNoBand, [object[]]@($installDirArg)) | Out-Null
Check 'finish: a missing band keeps the manual step' (-not (Has-Text (Host $winNoBand) $S_BAND_RELOADED)) ''

$winUnBand = New-Win $true
$bandField.SetValue($winUnBand, $true)
$showResult.Invoke($winUnBand, [object[]]@($installDirArg)) | Out-Null
Check 'uninstall finish never talks about reloading the band' (-not (Has-Text (Host $winUnBand) $S_BAND_RELOADED)) ''

$resultType = $asm.GetType('QuadVitals.Setup.InstallResult')
$successResult = $resultType.GetMethod('Success', [Reflection.BindingFlags]'Public,Static').Invoke($null, @('C:\x\QuadVitals-Setup.exe'))
Check 'install result: shell restart and band both default to not done' ((-not $successResult.ShellRestarted) -and (-not $successResult.BandRestored)) ''

$bandProbe = $coreType.GetMethod('BandWindowPresent', [Reflection.BindingFlags]'Public,NonPublic,Static')
Check 'the band window probe exists' ($bandProbe -ne $null) ''
Check 'the band window probe answers without throwing' ($bandProbe -ne $null -and $bandProbe.Invoke($null, $null) -is [bool]) ''

# ---- failure page: wording per flow, task manager only when the stop step failed -------------

$core = Core (New-Win $true)
$feed = $coreType.GetMethod('FeedPreviewLine', [Reflection.BindingFlags]'NonPublic,Instance')
$describe = $coreType.GetMethod('DescribeFailure', [Reflection.BindingFlags]'NonPublic,Instance')
Check 'core: no stop-failure before any marker' (-not $core.StopFailed) ''
$feed.Invoke($core, @('QV-STOP-FAILED: QuadVitals.Agent (pid 4212)')) | Out-Null
Check 'core: stop-failure marker detected' ($core.StopFailed) ''
$textUninstall = [string]$describe.Invoke($core, @(1, $true))
Check 'core: uninstall failure names the process' ($textUninstall.Contains('QuadVitals.Agent (pid 4212)')) $textUninstall
Check 'core: uninstall failure says re-uninstall' ($textUninstall.Contains($S_REUNINSTALL)) ''
Check 'core: uninstall failure does not say reinstall' (-not $textUninstall.Contains($S_REINSTALL)) ''

$win5 = New-Win $false
$showFailure = $windowType.GetMethod('ShowFailure', [Reflection.BindingFlags]'NonPublic,Instance')
$feed5 = $coreType.GetMethod('FeedPreviewLine', [Reflection.BindingFlags]'NonPublic,Instance')
$feed5.Invoke((Core $win5), @('QV-STOP-FAILED: QuadVitals.Agent (pid 4212)')) | Out-Null
$showFailure.Invoke($win5, [object[]]@([string]'x', [bool]$true)) | Out-Null
$host5 = Host $win5
Check 'failure: task-manager button when stop failed' ((Find-Button $host5 $S_TASKMGR) -ne $null) ''
Check 'failure: retry button present' ((Find-Button $host5 $S_REINSTALL) -ne $null) ''

# ---- cancel page: message per flow, and the window closes itself -----------------------------

$win6 = New-Win $false
$cancel = $windowType.GetMethod('CancelWork', [Reflection.BindingFlags]'NonPublic,Instance')
$host6 = Host $win6
$script:closing = $false
$handler6 = { param($s, $e) $script:closing = $true }
$win6.Add_Closing($handler6)
$cancel.Invoke($win6, @()) | Out-Null
Check 'cancel: says install was cancelled' (Has-Text $host6 $S_CANCELLED_INSTALL) ''
Check 'cancel: exit code 0' ($win6.ExitCode -eq 0) ''
Pump 2000
Check 'cancel: window closes by itself' ($script:closing) ''
$win6.Remove_Closing($handler6)

$win7 = New-Win $true
$cancel.Invoke($win7, @()) | Out-Null
Check 'cancel: says uninstall was cancelled' (Has-Text (Host $win7) $S_CANCELLED_UNINSTALL) ''

# ---- the removed layers must stay removed ----------------------------------------------------

foreach ($name in @('ShowCloseFailedPage', 'BeginWork', 'ShowPreflightPage', 'WillRunElevated', 'ConfirmCloseAndStart')) {
    Check "structure: $name is gone" ($windowType.GetMethod($name, [Reflection.BindingFlags]'NonPublic,Instance') -eq $null) ''
}
foreach ($field in @('_createTask', '_logonTaskChosen', '_internetMarked')) {
    Check "structure: $field is gone" ($windowType.GetField($field, [Reflection.BindingFlags]'NonPublic,Instance') -eq $null) ''
}

# ---- install folder guard ---------------------------------------------------------------------
# The folder is user input, gets spliced into an elevated command line and is deleted recursively on
# uninstall, so the validator has to refuse roots, system folders and folders that contain one.
$validate = $coreType.GetMethod('ValidateInstallDir', [Reflection.BindingFlags]'Public,Static')
$isInstall = $coreType.GetMethod('IsInstallFolder', [Reflection.BindingFlags]'Public,Static')
Check 'the install folder validator exists' (($null -ne $validate) -and ($null -ne $isInstall)) ''

function Try-Dir([string]$path) {
    $args = New-Object 'object[]' 2
    $args[0] = $path
    $args[1] = $null
    $result = $validate.Invoke($null, $args)
    return [pscustomobject]@{ Path = $result; Error = [string]$args[1] }
}

Check 'an empty folder is refused' ((Try-Dir '').Path -eq $null) ''
Check 'a drive root is refused' ((Try-Dir ($env:SystemDrive + '\')).Path -eq $null) ''
Check 'a folder inside Windows is refused' ((Try-Dir (Join-Path $env:SystemRoot 'QuadVitals')).Path -eq $null) ''
Check 'the Program Files root is refused' ((Try-Dir $env:ProgramFiles).Path -eq $null) ''
Check 'a folder inside Program Files is accepted' ((Try-Dir (Join-Path $env:ProgramFiles 'QuadVitals')).Path -ne $null) ''
Check 'a folder under LocalApplicationData is refused' ((Try-Dir (Join-Path $env:LOCALAPPDATA 'QuadVitals')).Path -eq $null) ''
Check 'a folder under the temp folder is refused' ((Try-Dir (Join-Path $env:TEMP 'QuadVitals')).Path -eq $null) ''
Check 'the user profile itself is refused' ((Try-Dir $env:USERPROFILE).Path -eq $null) ''
Check 'a folder that contains the user profile is refused' ((Try-Dir (Split-Path -Parent $env:USERPROFILE)).Path -eq $null) ''
Check 'a path with a quote is refused' ((Try-Dir ('D:\Apps\Quad' + [char]0x22 + 'Vitals')).Path -eq $null) ''
$good = Try-Dir (Join-Path $env:ProgramFiles 'QuadVitals')
Check 'the default install folder is accepted' ($good.Path -ne $null) "error=$($good.Error)"
Check 'the accepted folder is normalised without a trailing separator' ((Try-Dir ((Join-Path $env:ProgramFiles 'QuadVitals') + '\')).Path -notmatch '\\$') ''
$custom = Try-Dir ($env:SystemDrive + '\Apps\QuadVitals\')
Check 'a custom folder is accepted and trimmed' (($custom.Path -ne $null) -and (-not $custom.Path.EndsWith('\'))) "path=$($custom.Path)"

# The folder also has to look like this product's: a valid path alone must not be deleted recursively.
$probeDir = Join-Path $env:TEMP ('qv-guard-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $probeDir -Force | Out-Null
try {
    Check 'an empty folder is not an install folder' ($isInstall.Invoke($null, [object[]]@([string]$probeDir)) -eq $false) ''
    New-Item -ItemType File -Path (Join-Path $probeDir 'QuadVitals.UI.dll') -Force | Out-Null
    Check 'a folder with the product files counts as an install folder' ($isInstall.Invoke($null, [object[]]@([string]$probeDir)) -eq $true) ''
}
finally {
    Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue
}

# ---- uninstall cleanup -------------------------------------------------------------
# The reported residue: the installed uninstaller, the UI DLL and the taskbar DLL survived an
# uninstall. The folder copy hands the job to a temp copy, the shell restart releases the band
# DLL, and anything still locked is queued for the next boot.
$isInstalledCopy = $coreType.GetMethod('IsInstalledCopy', [Reflection.BindingFlags]'Public,Static')
Check 'the installed uninstaller is recognised by its folder' ([bool]$isInstalledCopy.Invoke($null, [object[]]@([string](Join-Path $probeDir 'QuadVitals-Uninstall.exe'), [string]$probeDir))) ''
Check 'a downloaded setup is not the installed copy' (-not [bool]$isInstalledCopy.Invoke($null, [object[]]@([string](Join-Path $env:TEMP 'QuadVitals-Setup-1.1.1.exe'), [string]$probeDir))) ''

$isRelocated = $coreType.GetMethod('IsRelocatedCopy', [Reflection.BindingFlags]'NonPublic,Static')
$relocatedRoot = Join-Path $env:ProgramData 'QuadVitals\temp'
$relocatedDir = Join-Path $relocatedRoot ('QuadVitals-Uninstall-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
Check 'the relocated copy is recognised as the handoff' ([bool]$isRelocated.Invoke($null, [object[]]@([string](Join-Path $relocatedDir 'QuadVitals-Uninstall.exe')))) ''
Check 'an install-folder copy is not the relocated copy' (-not [bool]$isRelocated.Invoke($null, [object[]]@([string](Join-Path $probeDir 'QuadVitals-Uninstall.exe')))) ''
Check 'a temp-folder copy is no longer the handoff' (-not [bool]$isRelocated.Invoke($null, [object[]]@([string](Join-Path (Join-Path $env:TEMP 'QuadVitals-Uninstall-0123456789abcdef') 'QuadVitals-Uninstall.exe')))) ''

# The handoff itself: copy, start, wait, and return the child's exit code. cmd.exe stands in for
# the uninstaller, so the check never touches the real installation.
$tempBefore = @(Get-ChildItem -LiteralPath $relocatedRoot -Directory -Filter 'QuadVitals-Uninstall-*' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
try {
    $relaunch = $coreType.GetMethod('RelaunchFromTemp', [Reflection.BindingFlags]'Public,Static')
    $handoffArgs = [object[]]@([string](Join-Path $env:SystemRoot 'System32\cmd.exe'), [string[]]@(), [bool]$true, 0)
    $handed = $relaunch.Invoke($null, $handoffArgs)
    $tempAfter = @(Get-ChildItem -LiteralPath $relocatedRoot -Directory -Filter 'QuadVitals-Uninstall-*' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    $created = @($tempAfter | Where-Object { $tempBefore -notcontains $_ })
    Check 'the handoff copies the uninstaller into its own ProgramData folder' ([bool]$handed -and ($created.Count -eq 1)) "created=$($created.Count)"
    Check 'the relocated copy keeps the uninstaller name' (($created.Count -eq 1) -and (Test-Path -LiteralPath (Join-Path $created[0] 'QuadVitals-Uninstall.exe'))) ''
}
finally {
    $tempAfter = @(Get-ChildItem -LiteralPath $relocatedRoot -Directory -Filter 'QuadVitals-Uninstall-*' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    foreach ($dir in @($tempAfter | Where-Object { $tempBefore -notcontains $_ })) {
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$installedDir = $coreType.GetProperty('InstalledDir', [Reflection.BindingFlags]'Public,Static').GetValue($null, $null)
Check 'the uninstall target falls back to a real folder' (($installedDir -ne $null) -and ($installedDir.Length -gt 2)) "dir=$installedDir"

$uninstallProbe = Join-Path $env:TEMP ('qv-uninstall-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $uninstallProbe -Force | Out-Null
try {
    foreach ($name in 'QuadVitals.Agent.exe', 'QuadVitals.UI.dll', 'QuadVitalsDeskBand.dll', 'QuadVitals-Uninstall.exe') {
        New-Item -ItemType File -Path (Join-Path $uninstallProbe $name) -Force | Out-Null
    }
    $core = [Activator]::CreateInstance($coreType, @('0.9.0'))
    $deleteLeftovers = $coreType.GetMethod('TryDeleteLeftovers', $flags)
    $deleteLeftovers.Invoke($core, [object[]]@([string]$uninstallProbe)) | Out-Null
    Check 'the cleanup removes a folder the uninstaller is not running from' (-not (Test-Path -LiteralPath $uninstallProbe)) ''
}
finally {
    Remove-Item -LiteralPath $uninstallProbe -Recurse -Force -ErrorAction SilentlyContinue
}

# A removal that hit a locked band DLL leaves only runtime DLLs behind. The folder no longer matches
# the exe markers, and refusing it left a copy of the product in Program Files after an uninstall.
$bandOnly = Join-Path $env:TEMP ('qv-bandonly-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $bandOnly -Force | Out-Null
foreach ($name in 'QuadVitalsDeskBand.dll', 'System.Memory.dll', 'THIRD-PARTY-NOTICES.txt') {
    New-Item -ItemType File -Path (Join-Path $bandOnly $name) -Force | Out-Null
}
try {
    $deleteLeftovers.Invoke($core, [object[]]@([string]$bandOnly)) | Out-Null
    Check 'band-only leftovers are cleaned up too' ((-not (Test-Path -LiteralPath $bandOnly)) -or (@(Get-ChildItem -LiteralPath $bandOnly -File -ErrorAction SilentlyContinue).Count -eq 0)) ''
}
finally {
    Remove-Item -LiteralPath $bandOnly -Recurse -Force -ErrorAction SilentlyContinue
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$programSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'src\QuadVitals.Setup\Program.cs')
$coreSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'src\QuadVitals.Setup\InstallerCore.cs')
$cleanupSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'src\QuadVitals.Setup\InstallerCore.Cleanup.cs')
$progressSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'src\QuadVitals.Setup\SetupWindow.Progress.cs')
$uninstallSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\uninstall.ps1')
$installSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\install.ps1')
$installTaskSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\install-agent-task.ps1')
$agentLauncherSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'src\QuadVitals.Settings\AgentLauncher.cs')
$legacySource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\legacy-agent-service.ps1')
$makeReleaseSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\make-release.ps1')
$buildInstallerSource = Get-Content -Encoding UTF8 -Raw (Join-Path $repoRoot 'scripts\build-installer.ps1')
Check 'the installed uninstaller hands off to a temp copy' ($programSource.Contains('RelaunchFromTemp')) ''
Check 'the handed-off copy cannot hand off again' ($programSource.Contains('--relocated')) ''
Check 'the uninstaller restarts the shell before deleting' ($coreSource.Contains('RestartShellForUninstall')) ''
Check 'a silent uninstall schedules the empty install folder for cleanup' ($cleanupSource.Contains('QuadVitalsCleanup')) ''
Check 'the empty folder cleanup is a RunOnce entry' ($cleanupSource.Contains('RunOnce')) ''
# The command itself is behaviour, not a comment: build it and read it.
$staticFlags = [Reflection.BindingFlags]'NonPublic,Static'
$buildCleanup = $coreType.GetMethod('BuildEmptyInstallDirCleanupCommand', $staticFlags)
Check 'the cleanup command can be built without a registry' ($buildCleanup -ne $null) ''
$cleanupCommand = [string]$buildCleanup.Invoke($null, [object[]]@('C:\Program Files\QuadVitals\'))
Check 'the cleanup command only fires when the agent exe is absent' ($cleanupCommand.Contains('if not exist "C:\Program Files\QuadVitals\QuadVitals.Agent.exe"')) $cleanupCommand
Check 'the cleanup command removes the folder with rmdir' ($cleanupCommand.Contains('rmdir /s /q "C:\Program Files\QuadVitals"')) $cleanupCommand
Check 'the cleanup command drops the trailing separator' (-not $cleanupCommand.Contains('QuadVitals\"')) $cleanupCommand
Check 'no install folder means no cleanup command' ($null -eq $buildCleanup.Invoke($null, [object[]]@(''))) ''
$cleanupCallSites = ([regex]::Matches(($coreSource + $cleanupSource), 'ScheduleEmptyInstallDirCleanup\(')).Count
Check 'the cleanup is scheduled from exactly one place' ($cleanupCallSites -eq 2) "definition+call=$cleanupCallSites"
# Run the same command the sign-in will run, on throwaway folders: the guard is the part that must
# hold when a reinstall beats the next sign-in.
function Invoke-CleanupCommand([string]$command) {
    & cmd.exe /c ($command.Substring($command.IndexOf('/c ') + 3)) | Out-Null
}
$guardRoot = Join-Path $env:TEMP ('qv-runonce-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$emptyRoot = Join-Path $env:TEMP ('qv-runonce-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    New-Item -ItemType Directory -Path $guardRoot -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $guardRoot 'QuadVitals.Agent.exe') -Value 'x'
    Invoke-CleanupCommand ([string]$buildCleanup.Invoke($null, [object[]]@([string]$guardRoot)))
    Check 'the cleanup command leaves a reinstalled folder alone' (Test-Path -LiteralPath (Join-Path $guardRoot 'QuadVitals.Agent.exe')) ''

    New-Item -ItemType Directory -Path $emptyRoot -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $emptyRoot 'leftover.log') -Value 'x'
    Invoke-CleanupCommand ([string]$buildCleanup.Invoke($null, [object[]]@([string]$emptyRoot)))
    Check 'the cleanup command deletes a folder that has no agent exe' (-not (Test-Path -LiteralPath $emptyRoot)) ''
} finally {
    Remove-Item -LiteralPath $guardRoot, $emptyRoot -Recurse -Force -ErrorAction SilentlyContinue
}

# The uninstaller cannot delete the ProgramData copy it runs from, and the script's reboot scheduling
# left PendingFileRenameOperations empty (measured), so a sign-in cleanup covers it. Run it against a
# throwaway root: the real one holds the live updates folder.
$buildRelocated = $coreType.GetMethod('BuildRelocatedCleanupCommand', $staticFlags, $null,
    [Type[]]@([string], [string]), $null)
Check 'the relocated-copy cleanup can be built' ($buildRelocated -ne $null) ''
$fakeRoot = Join-Path $env:TEMP ('qv-pd-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$quitDir = Join-Path $env:TEMP ('qv-quit-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    New-Item -ItemType Directory -Path (Join-Path $fakeRoot 'temp\QuadVitals-Uninstall-aaaa1111') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $fakeRoot 'temp\QuadVitals-Uninstall-aaaa1111\QuadVitals-Uninstall.exe') -Value 'x'
    $relocatedCommand = [string]$buildRelocated.Invoke($null, [object[]]@([string]$quitDir, [string]$fakeRoot))
    Check 'the relocated-copy cleanup is guarded by the agent exe' ($relocatedCommand.Contains('if not exist')) $relocatedCommand
    Invoke-CleanupCommand $relocatedCommand
    Check 'the relocated-copy cleanup removes the whole ProgramData tree' (-not (Test-Path -LiteralPath $fakeRoot)) ''

    New-Item -ItemType Directory -Path (Join-Path $fakeRoot 'temp\QuadVitals-Uninstall-bbbb2222') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $fakeRoot 'temp\QuadVitals-Uninstall-bbbb2222\QuadVitals-Uninstall.exe') -Value 'x'
    New-Item -ItemType Directory -Path $quitDir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $quitDir 'QuadVitals.Agent.exe') -Value 'x'
    Invoke-CleanupCommand ([string]$buildRelocated.Invoke($null, [object[]]@([string]$quitDir, [string]$fakeRoot)))
    Check 'a reinstall keeps the copy tree' (Test-Path -LiteralPath $fakeRoot) ''
} finally {
    Remove-Item -LiteralPath $fakeRoot, $quitDir -Recurse -Force -ErrorAction SilentlyContinue
}
Check 'a locked leftover is queued for the next restart' ($uninstallSource.Contains('Schedule-DeleteAtReboot')) ''
Check 'a custom install folder is the uninstall target' ($progressSource.Contains('InstallerCore.InstalledDir')) ''
# The wizard cannot write to Program Files, so the installed uninstaller copy has to come from the
# elevated script; otherwise 应用和功能 points at the file the user downloaded and may delete.
Check 'the install script is told which exe started the install' ($installSource.Contains('[string]$SetupExe')) ''
Check 'the elevated script places the installed uninstaller' ($installSource.Contains("'QuadVitals-Uninstall.exe'")) ''
Check 'the wizard passes its own path to the install script' ($coreSource.Contains(' -SetupExe \"')) ''
Check 'the wizard prefers the copy the script placed over its own path' ($coreSource.Contains('File.Exists(target)')) ''
Check 'the upgrade removes the old driver service' ($installSource.Contains('Remove-LegacyAgentServices')) ''
Check 'the uninstaller removes the old driver service' ($uninstallSource.Contains('Remove-LegacyAgentServices')) ''
Check 'the cleanup targets an exact service name and checks the image path' (($legacySource.Contains('R0QuadVitals_Agent')) -and ($legacySource.Contains('ImagePath')) -and ($legacySource.Contains('QuadVitals'))) ''
Check 'the installer payload carries the cleanup script' (($makeReleaseSource.Contains('legacy-agent-service.ps1')) -and ($buildInstallerSource.Contains('legacy-agent-service.ps1'))) ''
Check 'the logon task honours the battery preference' (($installTaskSource.Contains('MonitorOnBattery')) -and ($installTaskSource.Contains('DisallowStartIfOnBatteries')) -and ($installTaskSource.Contains('StopIfGoingOnBatteries'))) ''
Check 'the installer passes the battery preference' (($installSource.Contains('monitorOnBattery')) -and ($installSource.Contains('-MonitorOnBattery'))) ''
Check 'the dashboard repair path rebuilds the task with the preference' (($agentLauncherSource.Contains('MonitorOnBattery')) -and ($agentLauncherSource.Contains('Register-ScheduledTask'))) ''
Check 'the installer carries the sensor host' ($installSource.Contains('QuadVitals.SensorHost.exe')) ''
Check 'the logon task points at the sensor host' (($installSource.Contains("'QuadVitals Sensor'")) -and ($installTaskSource.Contains('QuadVitals.SensorHost.exe'))) ''
Check 'the agent autostarts without a task' (($installSource.Contains('CurrentVersion\Run')) -and ($installSource.Contains("'QuadVitals Agent'"))) ''
Check 'the setup recognises the renamed task' ($coreSource.Contains('QuadVitals Sensor')) ''
Check 'the dashboard starts the sensor host' ($agentLauncherSource.Contains('QuadVitals.SensorHost.exe')) ''
Check 'the logon task has a logon trigger' (($installTaskSource.Contains('New-ScheduledTaskTrigger -AtLogOn')) -and ($installTaskSource.Contains('-Trigger $trigger'))) ''
Check 'the repair path also writes the logon trigger' (($agentLauncherSource.Contains('New-ScheduledTaskTrigger -AtLogOn')) -and ($agentLauncherSource.Contains('-Trigger $trigger'))) ''
Check 'restarting the sensor leaves the agent running' (-not $agentLauncherSource.Contains('AgentControl.RequestQuit')) ''

$win.Close()
$win2.Close()
$win5.Close()
$win7.Close()

Write-Host ''
Write-Host ("setup-regression: {0} passed, {1} failed" -f $pass, $fail)

# The assertion floor is recorded here so a suite cannot quietly lose a case: numbers may go up,
# never down.
$countFile = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'build\tmp\assertion-count-setup.txt'
$countDir = Split-Path -Parent $countFile
if (-not (Test-Path -LiteralPath $countDir)) { New-Item -ItemType Directory -Path $countDir -Force | Out-Null }
[IO.File]::WriteAllText($countFile, [string]$pass)

exit $fail
