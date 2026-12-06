# Infinall Windows Agent

App **WinUI 3 per Windows 11** che integra Infinall Chat (`app.infinall.ai`) e permette alla chat, tramite MCP, di creare file, compilare progetti, leggere errori e avviare applicazioni sul PC.

## Scaricare l'app già compilata

1. Apri https://github.com/Fraaancy/infinall-windows-agent/actions
2. Apri l'ultima esecuzione verde di **Build Windows EXE** sul branch `main`.
3. Scarica l'artifact `InfinallWindowsAgent-win-x64-exe`.
4. Estrai **completamente** lo ZIP in una cartella fissa, per esempio `C:\InfinallWindowsAgent`.
5. Avvia `Infinall.WindowsAgent.Desktop.exe`.

Il pacchetto è self-contained: non richiede .NET 8 installato. Non avviare l'EXE dentro lo ZIP e non separarlo dalla cartella `agent`.

## Configurazione iniziale: ngrok (una sola volta)

All'avvio, se è la prima volta, l'app guida in tre passi:

1. **Crea un account gratuito** su [ngrok.com](https://ngrok.com).
2. **Copia l'Authtoken** dalla [dashboard ngrok](https://dashboard.ngrok.com/get-started/your-authtoken).
3. **Copia il tuo dominio statico** dalla [sezione Domains](https://dashboard.ngrok.com/domains), tipo `abc-def-123.ngrok-free.app`.

L'app salva tutto in `%LOCALAPPDATA%\InfinallWindowsAgent\desktop-settings.json` e non lo chiede più. Se ngrok non è installato, l'app propone di installarlo con `winget`.

## Funzionamento automatico

A ogni apertura l'app:

- carica esclusivamente `https://app.infinall.ai`;
- avvia il server MCP locale sulla porta 4876 (chiudendo eventuali copie rimaste aperte);
- apre il tunnel ngrok con il **dominio fisso**;
- esegue le operazioni MCP automaticamente, senza richieste di conferma;
- chiude agente e tunnel quando esci.

L'app **non** si avvia con Windows.

## Collegamento MCP in Infinall

Nel pulsante **Connessione MCP** (in basso nella barra laterale) trovi:

- **URL MCP**: `https://TUO-DOMINIO.ngrok-free.app/mcp`
- **Chiave di accesso**

In Infinall aggiungi un server MCP con nome `Windows 11 Agent`, quell'URL e quella chiave. URL e chiave non cambiano mai, nemmeno dopo lo spegnimento del PC.

## Se qualcosa non parte

Apri **Connessione MCP**: la finestra mostra lo stato dell'agente, quello del tunnel e l'ultimo errore. Da lì puoi:

- **Riprova connessione**: riavvia agente e tunnel;
- **Configura ngrok**: reinserisci authtoken e dominio;
- **Apri registro**: apre `%LOCALAPPDATA%\InfinallWindowsAgent\desktop.log` con tutti i dettagli.

Cause tipiche:

| Messaggio | Cosa fare |
|---|---|
| non trovo la cartella `agent` | Estrai tutto lo ZIP, non solo l'exe |
| porta 4876 occupata | Chiudi il programma che la usa o riavvia il PC |
| ERR_NGROK_108 / altra sessione | Chiudi le altre sessioni ngrok o riavvia il PC |
| authtoken non valido | Connessione MCP → Configura ngrok |
| dominio non riservato | Copia il dominio esatto da dashboard.ngrok.com/domains |

## Sicurezza

- Chiave Bearer casuale, generata una volta e salvata in locale.
- Accesso a tutto il file system con i permessi dell'utente Windows (niente elevazione amministrativa).
- Protezione contro la cancellazione della radice di un disco o dell'intera cartella utente.
- Comandi avviati senza shell implicita.
- Il pannello diagnostico (porta 4877) non è esposto dal tunnel.

## Compilazione manuale

```powershell
git clone https://github.com/Fraaancy/infinall-windows-agent.git
cd infinall-windows-agent
.\scripts\publish-windows.ps1 -Runtime win-x64
```

Output:

```
artifacts\InfinallWindowsAgent\Infinall.WindowsAgent.Desktop.exe
artifacts\InfinallWindowsAgent-win-x64.zip
```

## Automazione desktop e velocità

L'agente espone anche strumenti MCP per:

- acquisire screenshot di tutti i monitor, con posizione del cursore e finestra attiva;
- muovere e fare clic con mouse, scorrere, digitare testo e premere combinazioni di tasti;
- eseguire uno script PowerShell completo con `run_script`;
- raggruppare più operazioni in una sola chiamata con `batch`.

`batch` e `run_script` riducono i passaggi tra Infinall e il PC. Mouse, tastiera e screenshot funzionano solo nella sessione Windows interattiva, con PC acceso e sbloccato.

Il tunnel viene controllato automaticamente: durante brevi interruzioni lo stato resta **Connessione in corso** e diventa errore solo dopo tre controlli falliti. Se necessario, l'app riavvia solo ngrok senza interrompere l'agente e i processi avviati.
