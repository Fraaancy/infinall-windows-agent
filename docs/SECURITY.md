# Modello di sicurezza

L'agente permette a Infinall Chat di eseguire operazioni reali nel workspace del PC. La versione desktop richiesta usa esecuzione automatica, senza conferme manuali per ogni azione.

## Superficie esposta

| Porta | Contenuto | Esposta al tunnel |
|---|---|---|
| 4876 | `/mcp` e `/health` | Sì, solo questa |
| 4877 | Endpoint diagnostici locali | No, mai |

Un middleware blocca le API locali sulla porta MCP e blocca `/mcp` sulla porta locale. Gli endpoint non MCP accettano solo connessioni di loopback.

## Autenticazione

- Token Bearer obbligatorio su `/mcp`.
- Il server rifiuta richieste operative se il token è `CHANGE_ME` o più corto di 24 caratteri.
- Confronto a tempo costante per ridurre gli attacchi di timing.
- Il token è generato dall'app e salvato in `%LOCALAPPDATA%\InfinallWindowsAgent\desktop-settings.json`.

## Confini del filesystem

- Tutti i percorsi degli strumenti file sono relativi a `C:\InfinallWorkspace`.
- Percorsi assoluti e `..` fuori dal workspace vengono rifiutati.
- Il workspace non può essere la radice di un disco né contenere cartelle di sistema come `Windows`, `System32`, `AppData`, `ProgramData`, `.ssh` o `.aws`.

## Esecuzione automatica

- `write_file`, `delete_path`, `run_command`, `launch_process` e `open_path` non mostrano più richieste di approvazione.
- Sono accettati solo gli eseguibili presenti in `AllowedExecutables`.
- Gli argomenti passano tramite `ArgumentList`, senza una shell implicita.
- Comandi sincroni con timeout, output troncato e arresto dell'intero albero processi in caso di timeout.
- Nessuna elevazione amministrativa automatica per i comandi MCP.

Questa modalità è più comoda ma aumenta il rischio rispetto alla conferma manuale. Il token MCP non deve essere condiviso.

## Tunnel

- `cloudflared` viene avviato automaticamente dopo il server MCP.
- Se manca, l'app chiede una sola volta se installarlo tramite `winget`.
- Il tunnel espone soltanto la porta MCP 4876.
- I Quick Tunnel generano URL temporanei, quindi il connettore MCP può dover essere aggiornato dopo un riavvio.

## Distribuzione

Il pacchetto WinUI 3 e il server MCP vengono pubblicati self-contained. L'app integra soltanto `https://app.infinall.ai`, senza barra indirizzo né pulsante per aprire il sito nel browser. L'archivio prodotto da GitHub Actions non è firmato digitalmente, quindi SmartScreen può mostrare un avviso alla prima apertura.
