# Lumivent

Controllo unificato di **illuminazione RGB** e **ventole** per Windows, indipendente dal produttore.
Nasce per sostituire i software dei produttori (es. GIGABYTE Control Center) quando più programmi
si contendono lo stesso hardware (SMBus) e causano conflitti fra marche diverse (es. RAM Corsair su scheda Gigabyte).

> Stato: **in sviluppo (Fase 1)** — strumento a riga di comando per rilevamento dispositivi e lettura sensori.

## Come funziona

| Componente | Ruolo |
|---|---|
| `Lumivent.Core` | Libreria: gestione server OpenRGB, client SDK, lettura sensori, gestione conflitti |
| `Lumivent.Cli` (`lumivent.exe`) | Strumento di test: `status`, `sensors`, `devices`, `color`, `test` |
| `Lumivent.Service` | Servizio Windows (in sviluppo): luci e curve ventole sempre attive |

- **Luci**: tramite [OpenRGB](https://openrgb.org) in modalità server (SDK, porta locale 6742).
- **Sensori e ventole**: tramite [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) e il driver [PawnIO](https://pawnio.eu).

## Requisiti

- Windows 10/11 x64
- Driver **PawnIO** installato (accesso a SMBus e chip Super I/O)
- Esecuzione come **amministratore**

## Hardware verificato

| Componente | Stato |
|---|---|
| GIGABYTE B850 AORUS ELITE WIFI7 — RGB Fusion 2 (ITE 5711, USB) | ✅ rilevato |
| Corsair Vengeance RGB DDR5 | ✅ rilevato (con GCC / Corsair service fermi) |
| ITE IT8696E — 6 canali ventola | ✅ lettura e scrittura PWM verificate |

## Compilazione

```powershell
dotnet build Lumivent.sln -c Release
.\publish.ps1                      # pubblica in Desktop\Lumivent (senza firma)
.\publish.ps1 -Sign                # pubblica e firma tutti gli eseguibili e le DLL
```

## Uso (Fase 1)

```powershell
lumivent test --stop-conflicts --report risultati.txt
lumivent color FF0000 --stop-conflicts
```

`--stop-conflicts` ferma temporaneamente GIGABYTE Control Center e Corsair Device Control Service
e li riavvia sempre alla fine.

## Firma del codice

Le release sono compilate da GitHub Actions e firmate tramite SignPath Foundation:
vedi [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Licenza

Codice di Lumivent: [MIT](LICENSE). Componenti di terze parti: vedi [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Lumivent non è affiliato a GIGABYTE, Corsair o ad altri produttori citati; i nomi sono usati solo per indicare la compatibilità.
