<#
.SYNOPSIS
  Installa Lumivent: copia i file, registra il servizio Windows e l'avvio automatico dell'app.

.DESCRIPTION
  Va eseguito come amministratore dalla cartella del pacchetto estratto.
  - Copia i file in -InstallDir (predefinito: C:\Program Files\Lumivent).
  - Registra il servizio "Lumivent" (avvio automatico ritardato, riavvio in caso di errore).
  - Avvia l'app nell'area di notifica a ogni accesso (salvo -NoAppAutostart).
  - Solo se richiesto, disattiva i programmi in conflitto, ricordando com'erano:
      -DisableGccAutostart    Gigabyte Control Center non parte piu' all'accesso (attivita' "GCC")
      -DisableGccRgbModules   rinomina i moduli RGBMemory e RGBMotherboard di Gigabyte Control Center
      -DisableCorsairService  disattiva "Corsair Device Control Service"
    uninstall.ps1 rimette tutto com'era.
  La configurazione resta in %ProgramData%\Lumivent e non viene toccata.
  Lo script non usa funzioni .NET dirette, quindi funziona anche con Smart App Control attivo.

.EXAMPLE
  .\install.ps1 -WhatIf
  .\install.ps1 -DisableGccAutostart -DisableGccRgbModules -DisableCorsairService
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$Source = $PSScriptRoot,
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'Lumivent'),
    [switch]$DisableGccAutostart,
    [switch]$DisableGccRgbModules,
    [switch]$DisableCorsairService,
    [switch]$NoAppAutostart,
    [switch]$NoStart,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

$ServiceName  = 'Lumivent'
$RunKey       = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$DataDir      = Join-Path $env:ProgramData 'Lumivent'
$StatePath    = Join-Path $DataDir 'install-state.json'
$GccTask      = 'GCC'
$GccDir       = Join-Path $env:ProgramFiles 'GIGABYTE\Control Center'
$GccModules   = @('RGBMemory', 'RGBMotherboard')
$DisabledSuffix = '.lumivent-disabled'
$CorsairSvc   = 'CorsairDeviceControlService'

function Test-Admin { [bool]((whoami /groups) -match 'S-1-16-12288') }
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

# --- Controlli ---------------------------------------------------------------
$whatIf = [bool]$WhatIfPreference
$WhatIfPreference = $false   # da qui ogni modifica passa da Confirm-Step
if (-not $whatIf -and -not (Test-Admin)) { throw 'Esegui lo script come amministratore (o con -WhatIf per una prova).' }

$required = 'Lumivent.Service.exe', 'LumiventApp.exe', 'lumivent.exe'
foreach ($f in $required) {
    if (-not (Test-Path (Join-Path $Source $f))) { throw "File mancante nel pacchetto: $f (cartella $Source)" }
}
if (-not (Get-ChildItem (Join-Path $Source 'openrgb') -Recurse -Filter OpenRGB.exe -ErrorAction SilentlyContinue)) {
    Write-Warning 'OpenRGB non trovato nella sottocartella "openrgb": le luci non funzioneranno finche'' non lo aggiungi.'
}

$sac = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState
$sig = (Get-AuthenticodeSignature (Join-Path $Source 'Lumivent.Service.exe')).Status
if ($sac -eq 1 -and $sig -ne 'Valid') {
    $msg = 'Smart App Control e'' attivo e Lumivent.Service.exe non e'' firmato: Windows bloccherebbe il servizio. Usa un pacchetto firmato.'
    if ($Force) { Write-Warning $msg } else { throw "$msg (-Force per installare comunque)" }
}

$state = [ordered]@{ InstalledAt = (Get-Date).ToString('s'); InstallDir = $InstallDir }
if (Test-Path $StatePath) {
    # Reinstallazione: conserva lo stato originale registrato la prima volta.
    $old = Get-Content $StatePath -Raw | ConvertFrom-Json
    foreach ($p in $old.PSObject.Properties) { if ($p.Name -notin 'InstalledAt', 'InstallDir') { $state[$p.Name] = $p.Value } }
}

# --- Servizio esistente: fermarlo prima di copiare ---------------------------
$svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Stopped' -and (Confirm-Step $ServiceName 'Ferma il servizio (le ventole tornano al BIOS)')) {
    Stop-Service $ServiceName -Force
}
Get-Process LumiventApp -ErrorAction SilentlyContinue | ForEach-Object {
    if ((Confirm-Step "LumiventApp (pid $($_.Id))" 'Chiudi l''app per aggiornarla')) { Stop-Process -Id $_.Id -Force }
}

# --- Copia dei file -----------------------------------------------------------
$srcFull = (Resolve-Path $Source).Path.TrimEnd('\')
if ($srcFull -ne $InstallDir.TrimEnd('\')) {
    if ((Confirm-Step $InstallDir "Copia i file da $srcFull")) {
        Step "Copio i file in $InstallDir"
        New-Item -ItemType Directory -Force $InstallDir | Out-Null
        Copy-Item (Join-Path $srcFull '*') $InstallDir -Recurse -Force
    }
}

# --- Servizio Windows ---------------------------------------------------------
$bin = '"' + (Join-Path $InstallDir 'Lumivent.Service.exe') + '"'
if (-not $svc) {
    if ((Confirm-Step $ServiceName 'Registra il servizio Windows')) {
        Step 'Registro il servizio Lumivent'
        New-Service -Name $ServiceName -BinaryPathName $bin -DisplayName 'Lumivent' -StartupType Automatic `
            -Description 'Lumivent: luci RGB e ventole. Se si ferma, le ventole tornano al controllo del BIOS.' | Out-Null
    }
} elseif ((Confirm-Step $ServiceName 'Aggiorna il percorso del servizio')) {
    sc.exe config $ServiceName binPath= $bin | Out-Null
}
if ((Confirm-Step $ServiceName 'Avvio automatico ritardato e riavvio dopo un errore')) {
    sc.exe config $ServiceName start= delayed-auto | Out-Null
    sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/30000/none/0 | Out-Null
}

# --- Avvio automatico dell'app ------------------------------------------------
if (-not $NoAppAutostart -and (Confirm-Step 'Avvio automatico (tutti gli utenti)' 'Avvia l''app nell''area di notifica all''accesso')) {
    Set-ItemProperty $RunKey -Name 'Lumivent' -Value ('"' + (Join-Path $InstallDir 'LumiventApp.exe') + '" --tray')
}

# --- Programmi in conflitto (solo se richiesto) --------------------------------
if ($DisableGccAutostart -or $DisableGccRgbModules) {
    Get-Process GCC -ErrorAction SilentlyContinue | ForEach-Object {
        if ((Confirm-Step "GCC (pid $($_.Id))" 'Chiudi Gigabyte Control Center')) { Stop-Process -Id $_.Id -Force }
    }
}
if ($DisableGccAutostart) {
    $enabled = Get-TaskEnabled $GccTask
    if ($null -eq $enabled) { Write-Warning "Attivita' pianificata '$GccTask' non trovata: salto." }
    else {
        if ($null -eq $state['GccTaskWasEnabled']) { $state['GccTaskWasEnabled'] = $enabled }
        if ($enabled -and (Confirm-Step "attivita' $GccTask" 'Disattiva l''avvio di Gigabyte Control Center')) {
            Step 'Disattivo l''avvio automatico di Gigabyte Control Center'
            schtasks.exe /Change /TN $GccTask /DISABLE | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "schtasks non e' riuscito a disattivare l'attivita' $GccTask" }
        }
    }
}
if ($DisableGccRgbModules) {
    $renamed = @(); if ($state['GccModulesRenamed']) { $renamed = @($state['GccModulesRenamed']) }
    foreach ($m in $GccModules) {
        $path = Join-Path $GccDir $m
        if (Test-Path $path) {
            if ((Confirm-Step $path "Rinomina in $m$DisabledSuffix")) {
                Step "Disattivo il modulo $m di Gigabyte Control Center"
                Rename-Item $path ($m + $DisabledSuffix)
                if ($renamed -notcontains $m) { $renamed += $m }
            }
        } elseif (-not (Test-Path ($path + $DisabledSuffix))) {
            Write-Warning "Modulo $m non trovato in $GccDir : salto."
        }
    }
    $state['GccModulesRenamed'] = $renamed
}
if ($DisableCorsairService) {
    $c = Get-CimInstance Win32_Service -Filter "Name='$CorsairSvc'" -ErrorAction SilentlyContinue
    if (-not $c) { Write-Warning "Servizio $CorsairSvc non trovato: salto." }
    else {
        if ($null -eq $state['CorsairStartMode']) { $state['CorsairStartMode'] = $c.StartMode }
        if ((Confirm-Step $CorsairSvc 'Ferma e disattiva il servizio Corsair')) {
            Step 'Disattivo il servizio Corsair (iCUE non controllera'' piu'' la RAM)'
            if ($c.State -ne 'Stopped') { Stop-Service $CorsairSvc -Force }
            Set-Service $CorsairSvc -StartupType Disabled
        }
    }
}

# --- Stato per la disinstallazione e avvio -------------------------------------
if ((Confirm-Step $StatePath 'Salva lo stato per la disinstallazione')) {
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    $state | ConvertTo-Json | Set-Content $StatePath -Encoding UTF8
}
# In ProgramData ogni utente puo' creare file: la cartella della configurazione passa agli
# Amministratori (SYSTEM e Amministratori controllo completo, Utenti sola lettura).
if ((Confirm-Step $DataDir 'Proteggi la cartella della configurazione')) {
    icacls.exe $DataDir /setowner '*S-1-5-32-544' /T /C /Q | Out-Null
    icacls.exe $DataDir /reset /T /C /Q | Out-Null   # via i permessi aggiunti a mano: si eredita dalla cartella
    icacls.exe $DataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls non e' riuscito a proteggere $DataDir" }
}
if (-not $NoStart) {
    if ((Confirm-Step $ServiceName 'Avvia il servizio')) {
        Step 'Avvio il servizio'
        Start-Service $ServiceName
    }
    if (-not $NoAppAutostart -and (Confirm-Step 'LumiventApp' 'Apri l''app come utente normale')) {
        # explorer.exe avvia l'app senza i privilegi di amministratore di questo script.
        Start-Process explorer.exe -ArgumentList ('"' + (Join-Path $InstallDir 'LumiventApp.exe') + '"')
    }
}

Write-Host ''
if ($whatIf) { Write-Host 'Prova completata (-WhatIf): nessuna modifica eseguita.' -ForegroundColor Yellow }
else {
    Write-Host "Lumivent installato in $InstallDir" -ForegroundColor Green
    Write-Host 'Le ventole restano al BIOS finche'' non crei e attivi la configurazione (lumivent fan-config, calibrate, fan-enable).'
    Write-Host 'Per disinstallare: uninstall.ps1 nella stessa cartella.'
}
