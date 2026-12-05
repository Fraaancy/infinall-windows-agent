# Infinall Windows Agent

App **WinUI 3 per Windows 11** che integra Infinall Chat e permette alla chat, tramite MCP, di creare file, compilare progetti, leggere errori e avviare applicazioni nel workspace locale.

## Scaricare l'app già compilata

1. Apri https://github.com/Fraaancy/infinall-windows-agent/actions
2. Apri l'ultima esecuzione verde di **Build Windows EXE** sul branch `feature/desktop-control-center`.
3. Scarica l'artifact `InfinallWindowsAgent-win-x64-exe`.
4. Estrai completamente lo ZIP, per esempio in `C:\InfinallWindowsAgent`.
5. Avvia `Infinall.WindowsAgent.Desktop.exe`.

Il pacchetto è self-contained: non richiede .NET 8 installato. Non avviare l'EXE dentro lo ZIP e non separarlo dalla cartella `agent`.

## Configurazione iniziale — ngrok (una sola volta)

All'avvio, se è la prima volta, l'app guida in tre passi:

1. **Crea un account gratuito** su [ngrok.com](https://ngrok.com) (basta email o Google/GitHub).
2. **Copia l'Authtoken** dalla [Dashboard ngrok](https://dashboard.ngrok.com/get-started/your-authtoken).
3. **Copia il tuo dominio statico** dalla [sezione Domains](https://dashboard.ngrok.com/domains). Ogni account gratuito ha già un dominio assegnato, tipo `abc-def-123.ngrok-free.app`.

L'app salva le credenziali in locale, le usa automaticamente a ogni riavvio e non le chiede mai più.

Se ngrok non è installato, l'app propone di installarlo con `winget` automaticamente.

## Funzionamento automatico

Dopo la configurazione iniziale, a ogni apertura l'app:

- carica esclusivamente `https://app.infinall.ai`;
- avvia il server MCP locale;
- esegue automaticamente le operazioni MCP nel workspace;
- si connette al tunnel ngrok con il **dominio fisso** (non cambia mai);
- chiude agente e tunnel quando esci dall'app.

## Collegamento MCP in Infinall

Dopo la configurazione iniziale, una volta per sempre:

1. L'URL MCP è sempre `https://TUO-DOMINIO.ngrok-free.app/mcp`.
2. Copia il token dall'icona chiave nella barra laterale.
3. In Infinall aggiungi un server MCP con nome `Windows 11 Agent`, quell'URL e quel token.

URL e token non cambiano mai: non è necessario aggiornarli.

## Sicurezza

- Token Bearer casuale, generato una volta e salvato in locale.
- Accesso ai file limitato a `C:\InfinallWorkspace`.
- Eseguibili limitati dalla allowlist.
- Comandi avviati senza shell implicita.
- Nessuna elevazione amministrativa automatica.

## Compilazione manuale

```powershell
git clone https://github.com/Fraaancy/infinall-windows-agent.git
cd infinall-windows-agent
git checkout feature/desktop-control-center
.\scripts\publish-windows.ps1 -Runtime win-x64
```

Output:

```
artifacts\InfinallWindowsAgent\Infinall.WindowsAgent.Desktop.exe
artifacts\InfinallWindowsAgent-win-x64.zip
```
