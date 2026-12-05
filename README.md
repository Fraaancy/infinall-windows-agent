# Infinall Windows Agent

Server MCP locale per Windows 11 che permette a Infinall Chat di lavorare davvero sul PC: creare progetti, compilarli, leggere gli errori, avviare processi e aprire l'app sul desktop, sempre dentro un workspace controllato e con approvazione dell'utente.

> Stato: prototipo funzionante. Il pannello di controllo e' una pagina locale servita dall'agente; l'app WinUI con WebView2 e' il passo successivo.

## Architettura

```text
Infinall Chat  ->  URL HTTPS del tunnel  ->  agente locale (porta 4876)  ->  workspace, compilatori, processi
                                            pannello di controllo (porta 4877, solo locale)
```

La porta 4876 espone solo `/mcp` e `/health`. Il pannello sulla 4877 non viene mai pubblicato dal tunnel.

## Requisiti

- Windows 11
- .NET 8 SDK
- `cloudflared` per il tunnel: `winget install --id Cloudflare.cloudflared`

## Installazione in quattro passi

```powershell
git clone https://github.com/Fraaancy/infinall-windows-agent.git
cd infinall-windows-agent
git checkout feature/desktop-control-center

.\scripts\setup.ps1          # crea workspace, token e appsettings.Local.json
.\scripts\run-agent.ps1      # avvia l'agente e apre il pannello
.\scripts\start-tunnel.ps1   # pubblica solo la porta MCP via HTTPS
```

Poi, in Infinall, aggiungi il connettore MCP:

- **Name:** `Windows 11 Agent`
- **MCP server URL:** l'URL del tunnel seguito da `/mcp`
- **Access token:** il token stampato da `setup.ps1`

## Verifica rapida

```powershell
# L'agente risponde
Invoke-RestMethod http://127.0.0.1:4876/health

# Il token funziona ed elenca gli strumenti
$token = (Get-Content .\src\Infinall.WindowsAgent\appsettings.Local.json -Raw | ConvertFrom-Json).Agent.AccessToken
Invoke-RestMethod -Uri http://127.0.0.1:4876/mcp -Method Post `
  -Headers @{ Authorization = "Bearer $token" } `
  -ContentType 'application/json' `
  -Body '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
```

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
| `launch_process` | Avvia senza attendere, per i dev server | Si |
| `open_path` | Apre file, exe o cartella sul desktop | Si |
| `list_processes` | Processi avviati dall'agente | No |
| `stop_process` | Termina un processo dell'agente | No |

## Pannello di controllo

Su `http://127.0.0.1:4877/` trovi approvazioni in attesa con il dettaglio del comando, processi attivi con arresto singolo, registro delle ultime operazioni, pulsante **Blocca tutto** e **Termina processi**.

## Esempio d'uso

1. In chat: "crea una console app in C# nel workspace, compilala e aprila".
2. L'agente chiede conferma per ogni scrittura e per ogni comando.
3. Approvi dal pannello; `dotnet build` viene eseguito e i log tornano in chat.
4. Approvi `open_path` e l'app si apre sul tuo desktop.

## Sicurezza

Regole complete in [docs/SECURITY.md](docs/SECURITY.md). In breve: token casuale, workspace isolato, allowlist di eseguibili, nessuna shell, nessuna elevazione, approvazione per ogni scrittura o esecuzione, interruttore di blocco immediato.

## Limiti attuali

- Interfaccia web locale, non ancora app WinUI con WebView2.
- Il tunnel rapido genera un URL temporaneo: dopo un riavvio va aggiornato in Infinall.
- Il registro vive in memoria e si azzera al riavvio.
- `run_command` accetta solo gli eseguibili dell'allowlist.
