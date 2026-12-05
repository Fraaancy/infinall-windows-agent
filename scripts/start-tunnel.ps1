<#
.SYNOPSIS
  Pubblica la sola porta MCP con un tunnel HTTPS in uscita, senza aprire porte sul router.
.DESCRIPTION
  Usa cloudflared. Installalo con: winget install --id Cloudflare.cloudflared
  Il pannello di controllo resta sulla porta privata e non viene esposto.
#>
[CmdletBinding()]
param(
    [int]$McpPort = 4876
)

$ErrorActionPreference = "Stop"

if (-not (Get-Command cloudflared -ErrorAction SilentlyContinue)) {
    Write-Host "cloudflared non trovato. Installalo con:" -ForegroundColor Yellow
    Write-Host "  winget install --id Cloudflare.cloudflared"
    exit 1
}

try {
    $health = Invoke-RestMethod -Uri "http://127.0.0.1:$McpPort/health" -TimeoutSec 3
    Write-Host "Agente raggiungibile: $($health.service)" -ForegroundColor Green
}
catch {
    Write-Host "L'agente non risponde su http://127.0.0.1:$McpPort. Avvialo prima con .\scripts\run-agent.ps1" -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "Copia l'URL https che compare qui sotto e aggiungi /mcp alla fine." -ForegroundColor Cyan
Write-Host "Esempio: https://qualcosa.trycloudflare.com/mcp" -ForegroundColor DarkGray
Write-Host ""

cloudflared tunnel --url "http://127.0.0.1:$McpPort"
