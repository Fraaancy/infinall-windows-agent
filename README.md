# Infinall Windows Agent

App **WinUI 3 per Windows 11** che integra Infinall Chat e permette alla chat, tramite MCP, di creare file, compilare progetti, leggere errori e avviare applicazioni nel workspace locale.

## Scaricare l'app già compilata

1. Apri https://github.com/Fraaancy/infinall-windows-agent/actions
2. Apri l'ultima esecuzione verde di **Build Windows EXE** sul branch `feature/desktop-control-center`.
3. Scarica l'artifact `InfinallWindowsAgent-win-x64-exe`.
4. Estrai completamente lo ZIP, per esempio in `C:\InfinallWindowsAgent`.
5. Avvia `Infinall.WindowsAgent.Desktop.exe`.

Il pacchetto è self-contained: non richiede .NET 8 installato. Non avviare l'EXE dentro lo ZIP e non separarlo dalla cartella `agent`.

## Funzionamento automatico

All'apertura l'app:

- carica esclusivamente `https://app.infinall.ai`;
- avvia il server MCP locale;
- esegue automaticamente le operazioni MCP consentite nel workspace;
- avvia automaticamente Cloudflare Tunnel;
- se `cloudflared` manca, propone di installarlo con `winget`;
- chiude agente e tunnel quando esci dall'app.

La barra degli indirizzi e il comando **Apri nel browser** non sono presenti. La navigazione della WebView è limitata al dominio `app.infinall.ai`.

## Collegamento MCP

Quando lo stato diventa **Tunnel attivo**:

1. copia l'URL MCP dalla scheda Connessione MCP;
2. copia il token dall'icona a forma di chiave nella barra laterale;
3. configura in Infinall un server chiamato `Windows 11 Agent` con quell'URL e token.

I tunnel rapidi generano un URL temporaneo: se cambia, va aggiornato nella configurazione MCP.

## Sicurezza

La modalità richiesta esegue le operazioni senza conferma manuale, ma mantiene questi limiti:

- token Bearer casuale;
- accesso ai file limitato a `C:\InfinallWorkspace`;
- eseguibili limitati dalla allowlist;
- comandi avviati senza shell implicita;
- niente elevazione amministrativa automatica, eccetto la conferma Windows eventualmente richiesta durante l'installazione esplicita di `cloudflared`.

## Compilazione manuale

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
