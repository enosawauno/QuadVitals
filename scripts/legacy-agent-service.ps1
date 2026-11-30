# Removes the driver service that older builds registered for the agent.
#
# Why: the WinRing0-based chain created "R0<exe name>" as a kernel service. PawnIO replaced that
# chain, so after an upgrade the registration is dead weight: the service manager keeps trying to
# start it and fills the event log with failures. The install and uninstall scripts call this
# before copying or deleting files.
#
# Exact names only. A wildcard could delete an unrelated driver that shares the prefix, so the
# list stays short and only shipped names belong in it. The image path is checked before deletion
# for the same reason: a service with the same name but a foreign binary is reported, not removed.
#
# ASCII only: PS 5.1 misreads BOM-less UTF-8 as GBK.
$LegacyAgentServiceNames = @('R0QuadVitals_Agent')

function Remove-LegacyAgentServices {
    foreach ($name in $LegacyAgentServiceNames) {
        try {
            $key = 'HKLM:\SYSTEM\CurrentControlSet\Services\' + $name
            if (-not (Test-Path -LiteralPath $key)) { continue }

            $image = (Get-ItemProperty -LiteralPath $key -Name ImagePath -ErrorAction SilentlyContinue).ImagePath
            if ($image -and ($image -notmatch 'QuadVitals')) {
                Write-Host "  skipped legacy service ${name}: image path is not a QuadVitals driver" -ForegroundColor Yellow
                continue
            }

            Write-Host "  legacy driver service present: $name"
            & sc.exe stop $name *> $null
            Start-Sleep -Milliseconds 500

            $removed = $false
            for ($attempt = 1; $attempt -le 2; $attempt++) {
                & sc.exe delete $name *> $null
                $code = $LASTEXITCODE
                if ($code -eq 0) {
                    $removed = $true
                    break
                }
                # 1072: the service is marked for deletion and disappears after the next restart.
                if ($code -eq 1072) {
                    Write-Host "  legacy driver service $name is queued for removal at the next restart"
                    $removed = $true
                    break
                }
                if ($attempt -lt 2) { Start-Sleep -Milliseconds 700 }
            }

            if ($removed) {
                Write-Host "  removed legacy driver service $name"
            } else {
                Write-Host "  legacy driver service $name is still registered (run as administrator, or reboot)" -ForegroundColor Yellow
            }
        } catch {
            Write-Host "  legacy driver service $name check failed: $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
}
