# Componenti di terze parti

| Componente | Uso in Lumivent | Licenza | Sorgente |
|---|---|---|---|
| OpenRGB | Programma separato, avviato come server; Lumivent comunica via socket locale (nessun collegamento al codice). Distribuito accanto a Lumivent senza modifiche. | GPL-2.0 | https://codeberg.org/OpenRGB/OpenRGB |
| OpenRGB.NET | Libreria client SDK (NuGet) | MIT | https://github.com/diogotr7/OpenRGB.NET |
| LibreHardwareMonitorLib | Libreria sensori e ventole (NuGet) | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| PawnIO | Driver di sistema, installato separatamente dall'utente (non distribuito con Lumivent) | vedi sito | https://pawnio.eu |
| .NET runtime | Incluso nella pubblicazione autonoma | MIT | https://github.com/dotnet/runtime |

Quando OpenRGB viene distribuito insieme a Lumivent, il pacchetto include il testo della licenza GPL-2.0
di OpenRGB e il link al relativo codice sorgente.

> Da verificare prima della prima release pubblica: licenze esatte delle versioni incluse
> (file LICENSE nei pacchetti NuGet e nella cartella di OpenRGB).
