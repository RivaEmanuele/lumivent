<#
.SYNOPSIS
  Pubblica Lumivent (autonomo, win-x64) e, con -Sign, firma tutti i file di Lumivent.

.DESCRIPTION
  - Compila e pubblica lumivent.exe in -Output.
  - Copia OpenRGB (senza modificarlo) nella sottocartella "openrgb".
  - Con -Sign: firma con signtool ogni .exe/.dll che non ha gia' una firma valida
    (i file del runtime .NET sono gia' firmati da Microsoft e vengono saltati;
    la cartella openrgb non viene toccata).
  - Il certificato e' cercato nell'archivio "Personale" dell'utente: con Certum SimplySign
    compare dopo aver effettuato l'accesso in SimplySign Desktop.

.EXAMPLE
  .\publish.ps1
  .\publish.ps1 -Sign
  .\publish.ps1 -Sign -Thumbprint 0123ABCD...
#>
param(
    [string]$Output = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Lumivent'),
    [string]$OpenRgbDir,
    [switch]$Sign,
    [string]$Thumbprint,
    [string]$TimestampUrl = 'http://time.certum.pl',
    [switch]$WhatIfSign
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'

function Find-SignTool {
    $kits = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if ($kits) { return $kits.FullName }
    $pkgRoot = Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools'
    $find = { Get-ChildItem $pkgRoot -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
              Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1 }
    $nu = & $find
    if (-not $nu) {
        # Scarica signtool dal pacchetto NuGet ufficiale Microsoft.Windows.SDK.BuildTools
        Write-Host 'signtool non trovato: lo scarico dal pacchetto NuGet Microsoft.Windows.SDK.BuildTools...'
        $tmp = Join-Path $env:TEMP 'lumivent-signtool'
        New-Item -ItemType Directory -Force $tmp | Out-Null
        Set-Content (Join-Path $tmp 'fetch.csproj') -Encoding utf8 -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Microsoft.Windows.SDK.BuildTools" Version="10.0.*" /></ItemGroup>
</Project>
'@
        & $dotnet restore (Join-Path $tmp 'fetch.csproj') -v q | Out-Null
        $nu = & $find
    }
    if ($nu) { return $nu.FullName }
    throw 'signtool.exe non trovato'
}

function Get-SigningCert {
    $certs = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.NotAfter -gt (Get-Date) -and $_.HasPrivateKey }
    if ($Thumbprint) { $certs = $certs | Where-Object Thumbprint -eq ($Thumbprint -replace '\s','').ToUpper() }
    else {
        $os = $certs | Where-Object Subject -match 'Open Source Developer'
        if ($os) { $certs = $os }
    }
    $certs = @($certs)
    if ($certs.Count -eq 0) { throw 'Nessun certificato di firma valido trovato in Cert:\CurrentUser\My (SimplySign Desktop e'' connesso?)' }
    if ($certs.Count -gt 1) { throw ("Piu' certificati trovati, specifica -Thumbprint:`n" + ($certs | ForEach-Object { "  $($_.Thumbprint)  $($_.Subject)" } | Out-String)) }
    return $certs[0]
}

# --- 1. Pubblicazione ---
Write-Host "Pubblico Lumivent in: $Output" -ForegroundColor Cyan
& $dotnet publish (Join-Path $root 'src\Lumivent.Cli\Lumivent.Cli.csproj') -c Release -o $Output -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallito' }
# L'app per ultima: alcune librerie condivise (es. System.CodeDom) hanno nell'app la versione piu' recente.
& $dotnet publish (Join-Path $root 'src\Lumivent.Service\Lumivent.Service.csproj') -c Release -o $Output -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (servizio) fallito' }
& $dotnet publish (Join-Path $root 'src\Lumivent.App\Lumivent.App.csproj') -c Release -o $Output -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (app) fallito' }
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md'), (Join-Path $root 'install.ps1'), (Join-Path $root 'uninstall.ps1') $Output -Force

# --- 2. OpenRGB (non modificato) ---
if (-not $OpenRgbDir) {
    $OpenRgbDir = Get-ChildItem (Join-Path $root '..\tools\openrgb') -Directory -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
if ($OpenRgbDir -and (Test-Path (Join-Path $OpenRgbDir 'OpenRGB.exe'))) {
    $dst = Join-Path $Output 'openrgb'
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $OpenRgbDir '*') $dst -Recurse -Force
    Write-Host "OpenRGB copiato da: $OpenRgbDir"
} else {
    Write-Warning 'OpenRGB non trovato: copia manualmente la cartella in <Output>\openrgb o usa -OpenRgbDir'
}

# --- 3. Firma ---
if ($Sign -or $WhatIfSign) {
    $files = Get-ChildItem $Output -Recurse -Include *.exe, *.dll |
             Where-Object { $_.FullName -notlike (Join-Path $Output 'openrgb\*') } |
             Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne 'Valid' }
    Write-Host ("File da firmare: {0}" -f $files.Count) -ForegroundColor Cyan
    $files | ForEach-Object { Write-Host ('  ' + $_.FullName.Substring($Output.Length + 1)) }
    if ($WhatIfSign) { Write-Host '(-WhatIfSign: nessuna firma eseguita)'; return }

    $signtool = Find-SignTool
    $cert = Get-SigningCert
    Write-Host "Certificato: $($cert.Subject)  [$($cert.Thumbprint)]"
    # signtool firma a gruppi per non superare la lunghezza massima della riga di comando
    $batch = 20
    for ($i = 0; $i -lt $files.Count; $i += $batch) {
        $chunk = $files[$i..([math]::Min($i + $batch, $files.Count) - 1)] | ForEach-Object { $_.FullName }
        & $signtool sign /sha1 $cert.Thumbprint /fd sha256 /tr $TimestampUrl /td sha256 /q $chunk
        if ($LASTEXITCODE -ne 0) { throw "signtool ha restituito l'errore $LASTEXITCODE" }
    }
    $bad = $files | Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne 'Valid' }
    if ($bad) { throw ("Firma non valida su: " + ($bad.Name -join ', ')) }
    Write-Host 'Tutti i file sono firmati correttamente.' -ForegroundColor Green
}
