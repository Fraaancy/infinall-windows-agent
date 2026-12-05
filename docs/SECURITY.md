# Modello di sicurezza

L'agente da' a Infinall Chat la possibilita' di eseguire operazioni reali sul PC. Queste sono le regole applicate dal codice.

## Superficie esposta

| Porta | Contenuto | Esposta al tunnel |
|---|---|---|
| 4876 | `/mcp` e `/health` | Si, solo questa |
| 4877 | Pannello di controllo e API `/panel/*` | No, mai |

Un middleware blocca `/panel/*` sulla porta MCP e blocca `/mcp` sulla porta del pannello. Il pannello accetta solo connessioni di loopback.

## Autenticazione

- Token Bearer obbligatorio su `/mcp`.
- Il server rifiuta l'avvio operativo se il token e' `CHANGE_ME` o piu' corto di 24 caratteri.
- Confronto a tempo costante per ridurre gli attacchi di timing.
- Il token e' generato dall'app e salvato in `%LOCALAPPDATA%\InfinallWindowsAgent\desktop-settings.json`.

## Confini del filesystem

- Tutti i percorsi sono relativi al workspace e normalizzati con `Path.GetFullPath`.
- Percorsi assoluti e `..` fuori dal workspace vengono rifiutati.
- Il workspace non puo' essere la radice di un disco ne' contenere cartelle di sistema come `Windows`, `System32`, `AppData`, `ProgramData`, `.ssh`, `.aws`.

## Esecuzione di comandi

- Solo gli eseguibili in `AllowedExecutables`.
- Nessuna shell: gli argomenti passano da `ArgumentList`, quindi non c'e' interpretazione di `&&`, `|` o `>`.
- Timeout configurabile, output troncato e processo terminato con l'intero albero figli in caso di timeout.
- Nessuna elevazione: l'agente viene eseguito come utente normale.

## Approvazioni

Richiedono conferma dal pannello: `write_file`, `delete_path`, `run_command`, `launch_process`, `open_path`.

Non la richiedono: `agent_status`, `workspace_info`, `list_files`, `read_file`, `list_processes`, `stop_process`.

Senza risposta entro `ApprovalTimeoutSeconds` la richiesta viene rifiutata.

## Interruttore di emergenza

Il pulsante **Blocca tutto** rifiuta ogni richiesta in coda e blocca le successive finche' non lo sblocchi. **Termina processi** chiude tutto cio' che l'agente ha avviato.

## Distribuzione

Il pacchetto WinUI 3 e il server MCP vengono pubblicati self-contained. L'utente avvia `Infinall.WindowsAgent.Desktop.exe`, che avvia il server figlio con token e percorsi passati tramite variabili d'ambiente. L'archivio generato da GitHub Actions non e' ancora firmato digitalmente, quindi SmartScreen puo' mostrare un avviso.

## Cosa resta da fare

- Firma digitale dell'EXE e installer MSIX/MSI.
- Notifiche di sistema per le approvazioni.
- Persistenza del registro su file con rotazione.
- Tunnel con nome stabile invece di un URL temporaneo.
