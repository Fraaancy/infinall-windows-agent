# Assets

Metti qui `infinall-mark.png` (il logo ufficiale Infinall, sfondo trasparente, idealmente 256x256 o 512x512).

Se il file esiste, la build lo usa per:

- l'icona dell'EXE e della barra delle applicazioni (`infinall-mark.ico`, generata automaticamente);
- il logo in alto a sinistra nella finestra dell'app.

Se il file manca, `scripts/prepare-assets.ps1` prova a scaricarlo da app.infinall.ai e, in caso di errore, genera un marchio di riserva con lo stesso gradiente viola-arancio.
