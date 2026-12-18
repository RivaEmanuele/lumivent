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

## Ventole (Fase 2)

Lumivent non tocca nessuna ventola finche' non la attivi tu, una alla volta, dopo averla calibrata.
La configurazione sta in `%ProgramData%\Lumivent\config.json`.

```powershell
lumivent fan-config        # rileva le ventole e crea la configurazione (tutte disattivate)
lumivent fans              # elenco numerato con giri attuali e stato della calibrazione
lumivent calibrate 5       # misura la ventola 5: 100 %, poi giu' fino all'arresto, poi ripartenza (1-2 minuti)
lumivent fan-enable 5      # da ora la ventola 5 segue la curva
lumivent fan-run --seconds 120   # prova in primo piano; Ctrl+C riporta tutto al BIOS
```

Protezioni sempre attive:

| Situazione | Cosa fa Lumivent |
|---|---|
| CPU o GPU oltre 90 °C | tutte le ventole gestite al 100 % subito; si torna alla curva sotto 82 °C |
| Sensore di temperatura assente o con valori assurdi | la ventola torna al BIOS finche' il sensore non risponde |
| Ventola ferma (meno di 150 RPM al 40 % o piu' per 10 s) | la ventola torna al BIOS e ci resta fino al riavvio |
| Il chip rifiuta un comando | la ventola torna al BIOS |
| Velocita' minima | mai sotto la soglia di ripartenza misurata + 5 % (minimo assoluto 15 %) |
| Chiusura di Lumivent, Ctrl+C, arresto del servizio | tutte le ventole tornano al BIOS |
| Calibrazione | si interrompe oltre 80 °C e riconsegna sempre la ventola al BIOS |

Curva predefinita (CPU): 30 °C → 25 %, 50 °C → 35 %, 65 °C → 55 %, 75 °C → 80 %, 85 °C → 100 %.
Le curve si modificano nel file di configurazione; valori pericolosi (curve che scendono,
ultimo punto sotto il 50 %, minimo sotto il 15 %) vengono rifiutati.
Le ventole della scheda video sono escluse per default (`fan-config --include-gpu` per includerle).

## App (Fase 3)

`LumiventApp.exe` mette un'icona vicino all'orologio e gira come utente normale, senza diritti di amministratore:
il lavoro sull'hardware lo fa il servizio Lumivent.

- **Finestra**: temperature di CPU e GPU, stato di ogni ventola (curva, velocita', giri, avvisi),
  colore delle luci su tutti i dispositivi o su uno solo, pulsante per ricaricare la configurazione.
- **Menu dell'icona**: apri, colori rapidi, ricarica configurazione, esci.
- **Notifiche** solo quando qualcosa cambia: temperatura critica, ventola ferma, sensore perso, servizio non raggiungibile.
- Chiudere la finestra la nasconde; `LumiventApp.exe --tray` parte direttamente nascosta.
- Uscire dall'app non ferma le ventole: il servizio continua a regolarle (o le lascia al BIOS).

App e servizio comunicano con una *named pipe* locale (`\\.\pipe\Lumivent`): accessibile agli utenti
del PC, negata dalla rete. Dall'app si possono cambiare i colori e far rileggere la configurazione,
ma la configurazione delle ventole resta modificabile solo dagli amministratori.

## Effetti e profili luci (Fase 4)

Il servizio esegue il **profilo luci attivo** su tutti i dispositivi (o solo su quelli indicati).
Finche' non scegli un profilo, Lumivent **non tocca le luci**.

| Effetto | Descrizione |
|---|---|
| `Static` | colore fisso |
| `Breathing` | il colore si accende e si spegne lentamente |
| `ColorCycle` | tutti i LED cambiano tinta insieme |
| `Rainbow` | arcobaleno che scorre lungo i LED |
| `Temperature` | dal colore freddo al colore caldo secondo la temperatura di CPU o GPU |
| `Off` | LED spenti |

Profili predefiniti: *Bianco*, *Respiro blu*, *Ciclo colori*, *Arcobaleno*, *Temperatura CPU*, *Spento*.
Si scelgono dall'app (finestra o menu dell'icona) o con:

```powershell
lumivent profiles                  # elenco
lumivent profile "Arcobaleno"      # attiva nel servizio (ricordato al riavvio)
lumivent profile --none            # Lumivent smette di gestire le luci
lumivent effect "Respiro blu" --seconds 20 --stop-conflicts   # prova senza servizio (amministratore)
```

I profili stanno nella sezione `Lighting` di `config.json` (colori `RRGGBB`, `PeriodSeconds`, `Brightness`,
`MinTemperature`/`MaxTemperature`, `Devices` con gli indici OpenRGB). Per non intasare lo SMBus della RAM
si inviano solo i fotogrammi cambiati, al massimo `FrameRate` volte al secondo (predefinito 15).
Un colore scelto a mano dall'app vale fino al prossimo cambio di profilo e non viene salvato.

## Firma del codice

Le release sono compilate da GitHub Actions e firmate tramite SignPath Foundation:
vedi [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Licenza

Codice di Lumivent: [MIT](LICENSE). Componenti di terze parti: vedi [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Lumivent non è affiliato a GIGABYTE, Corsair o ad altri produttori citati; i nomi sono usati solo per indicare la compatibilità.
