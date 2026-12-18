# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## Cosa viene firmato

Solo i file prodotti da questo repository:

- `lumivent.exe`, `lumivent.dll` (strumento a riga di comando)
- `LumiventApp.exe`, `LumiventApp.dll` (app nell'area di notifica)
- `Lumivent.Service.exe`, `Lumivent.Service.dll` (servizio Windows)
- `Lumivent.Core.dll` (libreria comune)
- `install.ps1`, `uninstall.ps1` (script di installazione)

Le librerie di terze parti incluse nel pacchetto (vedi [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md))
e OpenRGB sono distribuiti **senza modifiche e senza ri-firma**; i file del runtime .NET sono già firmati da Microsoft.

Tutti i file firmati sono compilati da GitHub Actions a partire dal codice pubblico di questo repository
([workflow](.github/workflows/build.yml)). Nessun file compilato in locale viene firmato.

## Ruoli

| Ruolo | Persone |
|---|---|
| Committer e revisori | [@RivaEmanuele](https://github.com/RivaEmanuele) |
| Approvatori delle release | [@RivaEmanuele](https://github.com/RivaEmanuele) |

Tutti i membri usano l'autenticazione a più fattori su GitHub e su SignPath.

## Privacy

Lumivent non trasmette dati in rete. L'unica comunicazione di rete è locale (127.0.0.1)
fra Lumivent e il server OpenRGB sulla porta 6742.
