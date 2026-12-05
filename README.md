# Infinall Windows Agent

App **WinUI 3 per Windows 11** che integra Infinall Chat e permette alla chat, tramite MCP, di creare file, compilare progetti, leggere errori e avviare applicazioni nel workspace locale. Le operazioni sensibili richiedono conferma nel pannello dell'app.

## Scaricare l'app gia compilata

Non serve compilare nulla sul PC.

1. Apri la pagina **Actions** del repository.
2. Apri l'ultima esecuzione verde di **Build Windows EXE** sul branch `feature/desktop-control-center`.
3. In **Artifacts**, scarica `InfinallWindowsAgent-win-x64-exe`.
4. Estrai completamente lo ZIP, per esempio in `C:\InfinallWindowsAgent`.
5. Avvia `Infinall.WindowsAgent.Desktop.exe`.

> Non avviare l'EXE direttamente dentro lo ZIP e non separarlo dalla cartella `agent`. Il pacchetto e' self-contained: non richiede .NET 8 installato.

Link diretto alle Actions:

https://github.com/Fraaancy/infinall-windows-agent/actions

## Primo avvio

L'app genera automaticamente:

- un token MCP casuale;
- il workspace `C:\InfinallWorkspace`;
- la configurazione in `%LOCALAPPDATA%\InfinallWindowsAgent`;
- il server MCP locale sulle porte 4876 e 4877.

Per creare l'URL HTTPS serve `cloudflared`. Va installato una sola volta:

```powershell
winget install --id Cloudflare.cloudflared -e
```

Dopo l'installazione riapri l'app e:

1. premi **Avvia tunnel**;
2. attendi `Tunnel attivo`;
3. premi **Copia URL MCP**;
4. premi **Copia token**;
5. nelle impostazioni MCP di Infinall crea il connettore:
   - **Name:** `Windows 11 Agent`
   - **MCP server URL:** URL copiato, gia completo di `/mcp`
   - **Access token:** token copiato.

La selezione del modello resta quella di Infinall Chat dentro l'app.

## Interfaccia Windows 11

La shell desktop usa WinUI 3 e Windows App SDK, con:

- materiale Mica e controlli Fluent;
- Infinall Chat incorporato con WebView2;
- pannello locale per approvare o rifiutare azioni;
- stato dell'agente e del tunnel;
- copia rapida di URL MCP e token;
- arresto automatico dell'agente e del tunnel quando chiudi l'app.

## Architettura

```text
App WinUI 3
├─ Infinall.ai in WebView2
├─ pannello approvazioni locale
├─ server MCP locale avviato automaticamente
└─ cloudflared opzionale per URL HTTPS

Infinall Chat -> URL HTTPS -> agente locale:4876 -> C:\InfinallWorkspace
                                  pannello:4877, solo localhost
```

La porta 4876 espone solo `/mcp` e `/health`. Il pannello sulla 4877 non viene pubblicato dal tunnel.

## Strumenti MCP

| Tool | Cosa fa | Approvazione |
|---|---|---|
| `agent_status` | Stato, blocco, code e processi | No |
| `workspace_info` | Workspace ed eseguibili consentiti | No |
| `list_files` | Elenca file e cartelle | No |
| `read_file` | Legge un file di testo | No |
| `write_file` | Crea o sovrascrive un file | Si |
| `delete_path` | Elimina file o cartella | Si |
| `run_command` | Esegue un comando e restituisce i log | Si |
| `launch_process` | Avvia un processo senza attenderlo | Si |
| `open_path` | Apre file, exe o cartella sul desktop | Si |
| `list_processes` | Elenca processi avviati dall'agente | No |
| `stop_process` | Termina un processo dell'agente | No |

## Compilazione manuale

Serve Windows 11 con .NET 8 SDK:

```powershell
git clone https://github.com/Fraaancy/infinall-windows-agent.git
cd infinall-windows-agent
git checkout feature/desktop-control-center
.\scripts\publish-windows.ps1 -Runtime win-x64
```

Output:

```text
artifacts\InfinallWindowsAgent\Infinall.WindowsAgent.Desktop.exe
artifacts\InfinallWindowsAgent-win-x64.zip
```

## Sicurezza

Le regole complete sono in [docs/SECURITY.md](docs/SECURITY.md). In breve:

- token Bearer casuale;
- operazioni limitate al workspace;
- comandi limitati da allowlist e avviati senza shell;
- approvazione locale per scrittura, cancellazione, compilazione e avvio;
- pannello accessibile solo da localhost;
- nessuna elevazione amministrativa automatica.

## Limiti attuali

- il tunnel rapido crea un URL temporaneo, quindi dopo un nuovo tunnel va aggiornato il connettore MCP;
- `cloudflared` va installato separatamente una sola volta;
- il registro operativo si azzera quando l'agente viene chiuso;
- il pacchetto non e' ancora firmato: Windows SmartScreen puo' mostrare un avviso alla prima apertura.
