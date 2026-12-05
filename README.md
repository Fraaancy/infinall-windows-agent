# Infinall Windows Agent

Server MCP locale per Windows 11 che consente a Infinall Chat di lavorare in un workspace controllato: leggere e scrivere file, compilare progetti e avviare processi consentiti.

> Stato: prototipo iniziale. Non esporre direttamente il server su Internet e non usare un token debole.

## Requisiti

- Windows 11
- .NET 8 SDK
- Un tunnel HTTPS autenticato compatibile con endpoint HTTP locale

## Avvio rapido

1. Clona il repository e passa al branch `develop`.
2. Crea `src/Infinall.WindowsAgent/appsettings.Local.json`:

```json
{
  "Agent": {
    "Workspace": "C:\\InfinallWorkspace",
    "AccessToken": "INSERISCI_UN_TOKEN_CASUALE_LUNGO"
  }
}
```

3. Avvia con:

```powershell
dotnet run --project .\src\Infinall.WindowsAgent -- --environment Local
```

4. Verifica `http://127.0.0.1:4876/health`.
5. Pubblica `/mcp` attraverso un tunnel HTTPS in uscita. Non aprire porte sul router.
6. In Infinall aggiungi il connettore:
   - Nome: `Windows 11 Agent`
   - URL: URL HTTPS del tunnel seguito da `/mcp`
   - Token: lo stesso valore di `AccessToken`

## Strumenti MCP iniziali

- `workspace_info`
- `list_files`
- `read_file`
- `write_file`
- `run_command`
- `launch_process`

Tutti i percorsi sono relativi a `C:\InfinallWorkspace`. I tentativi di uscita dal workspace vengono bloccati. I processi sono limitati dall'allowlist in configurazione e gli argomenti vengono passati senza shell, riducendo i rischi di injection.

## Limiti di questa versione

- Non dispone ancora di interfaccia WinUI per approvare localmente le operazioni.
- Non installa automaticamente il tunnel HTTPS.
- Il trasporto MCP va verificato con il formato esatto accettato dal connettore Infinall.
- `launch_process` può avviare soltanto eseguibili presenti nell'allowlist.

## Sicurezza

- Usa un token casuale di almeno 32 byte.
- Mantieni l'ascolto su `127.0.0.1`.
- Non aggiungere `cmd`, `explorer` o eseguibili arbitrari all'allowlist senza un sistema di approvazione locale.
- Revoca il token se l'URL o la configurazione vengono condivisi.
- Esegui l'agente senza privilegi amministrativi.
