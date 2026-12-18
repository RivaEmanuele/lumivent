<#
.SYNOPSIS
  Disinstalla Lumivent e rimette com'erano i programmi disattivati da install.ps1.

.DESCRIPTION
  Va eseguito come amministratore.
  - Ferma il servizio (le ventole tornano al BIOS) e lo rimuove.
  - Toglie l'avvio automatico dell'app e chiude l'app.
  - Riattiva l'avvio di Gigabyte Control Center, i suoi moduli RGB e il servizio Corsair,
    se erano stati disattivati da install.ps1 (vedi %ProgramData%\Lumivent\install-state.json).
  - Cancella la cartella di installazione.
  - La configurazione in %ProgramData%\Lumivent resta, salvo -RemoveConfig.

.EXAMPLE
  .\uninstall.ps1 -WhatIf
  .\uninstall.ps1 -RemoveConfig
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$InstallDir,
    [switch]$RemoveConfig,
    [switch]$KeepConflictsDisabled
)
$ErrorActionPreference = 'Stop'

$ServiceName = 'Lumivent'
$RunKey      = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$DataDir     = Join-Path $env:ProgramData 'Lumivent'
$StatePath   = Join-Path $DataDir 'install-state.json'
$GccTask     = 'GCC'
$GccDir      = Join-Path $env:ProgramFiles 'GIGABYTE\Control Center'
$DisabledSuffix = '.lumivent-disabled'
$CorsairSvc  = 'CorsairDeviceControlService'

function Step([string]$text) { Write-Host "-> $text" -ForegroundColor Cyan }
# schtasks.exe al posto del modulo ScheduledTasks: funziona anche in Constrained Language Mode.
# Restituisce $null se l'attivita' non esiste, altrimenti $true/$false (attiva/disattivata).
function Get-TaskEnabled([string]$name) {
    $xml = (schtasks.exe /Query /TN $name /XML 2>$null) -join "`n"
    if ($LASTEXITCODE -ne 0 -or -not $xml) { return $null }
    return -not ($xml -match '(?s)<Settings>.*?<Enabled>false</Enabled>.*?</Settings>')
}
# Al posto di $PSCmdlet.ShouldProcess, che non e' disponibile in Constrained Language Mode
# (la modalita' con cui Windows esegue gli script non firmati quando Smart App Control e' attivo).
function Confirm-Step([string]$target, [string]$action) {
    if ($script:whatIf) { Write-Host "WhatIf: $action -> $target" -ForegroundColor Yellow; return $false }
    return $true
}
$whatIf = [bool]$WhatIfPreference
$WhatIfPreference = $false   # da qui ogni modifica passa da Confirm-Step
if (-not $whatIf -and -not ((whoami /groups) -match 'S-1-16-12288')) { throw 'Esegui lo script come amministratore (o con -WhatIf per una prova).' }

$state = $null
if (Test-Path $StatePath) { $state = Get-Content $StatePath -Raw | ConvertFrom-Json }
if (-not $InstallDir) { $InstallDir = if ($state -and $state.InstallDir) { $state.InstallDir } else { Join-Path $env:ProgramFiles 'Lumivent' } }

# --- Servizio -----------------------------------------------------------------
$svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne 'Stopped' -and (Confirm-Step $ServiceName 'Ferma il servizio (le ventole tornano al BIOS)')) {
        Step 'Fermo il servizio: le ventole tornano al BIOS'
        Stop-Service $ServiceName -Force
    }
    if ((Confirm-Step $ServiceName 'Rimuovi il servizio')) {
        sc.exe delete $ServiceName | Out-Null
    }
}

# --- App ----------------------------------------------------------------------
if ((Get-ItemProperty $RunKey -ErrorAction SilentlyContinue).Lumivent -and (Confirm-Step 'Avvio automatico' 'Togli l''avvio automatico dell''app')) {
    Remove-ItemProperty $RunKey -Name 'Lumivent'
}
Get-Process LumiventApp, lumivent -ErrorAction SilentlyContinue | ForEach-Object {
    if ((Confirm-Step "$($_.ProcessName) (pid $($_.Id))" 'Chiudi')) { Stop-Process -Id $_.Id -Force }
}

# --- Programmi disattivati da install.ps1 --------------------------------------
if ($state -and -not $KeepConflictsDisabled) {
    foreach ($m in @($state.GccModulesRenamed)) {
        if (-not $m) { continue }
        $off = Join-Path $GccDir ($m + $DisabledSuffix)
        if ((Test-Path $off) -and -not (Test-Path (Join-Path $GccDir $m)) -and (Confirm-Step $off "Rinomina in $m")) {
            Step "Riattivo il modulo $m di Gigabyte Control Center"
            Rename-Item $off $m
        }
    }
    if ($state.GccTaskWasEnabled -eq $true -and (Get-TaskEnabled $GccTask) -eq $false -and
        (Confirm-Step "attivita' $GccTask" 'Riattiva l''avvio di Gigabyte Control Center')) {
        Step 'Riattivo l''avvio automatico di Gigabyte Control Center'
        schtasks.exe /Change /TN $GccTask /ENABLE | Out-Null
    }
    if ($state.CorsairStartMode -and (Get-Service $CorsairSvc -ErrorAction SilentlyContinue)) {
        $mode = switch ($state.CorsairStartMode) { 'Auto' { 'Automatic' } 'Disabled' { 'Disabled' } default { 'Manual' } }
        if ((Confirm-Step $CorsairSvc "Ripristina l'avvio '$mode'")) {
            Step "Ripristino il servizio Corsair ($mode)"
            Set-Service $CorsairSvc -StartupType $mode
        }
    }
}

# --- File ---------------------------------------------------------------------
if ((Test-Path (Join-Path $InstallDir 'Lumivent.Service.exe')) -and (Confirm-Step $InstallDir 'Cancella la cartella di installazione')) {
    Step "Cancello $InstallDir"
    if ((Get-Location).Path -like "$InstallDir*") { Set-Location $env:SystemRoot }
    Remove-Item $InstallDir -Recurse -Force
}
if ($RemoveConfig) {
    if ((Test-Path $DataDir) -and (Confirm-Step $DataDir 'Cancella configurazione e curve delle ventole')) { Remove-Item $DataDir -Recurse -Force }
} elseif ((Test-Path $StatePath) -and -not $KeepConflictsDisabled -and (Confirm-Step $StatePath 'Cancella lo stato di installazione')) {
    Remove-Item $StatePath -Force
}

Write-Host ''
if ($whatIf) { Write-Host 'Prova completata (-WhatIf): nessuna modifica eseguita.' -ForegroundColor Yellow }
else {
    Write-Host 'Lumivent disinstallato.' -ForegroundColor Green
    if (-not $RemoveConfig) { Write-Host "La configurazione resta in $DataDir (-RemoveConfig per cancellarla)." }
    Write-Host 'Se avevi disattivato i programmi Gigabyte o Corsair, riavvia il PC per farli ripartire.'
}
