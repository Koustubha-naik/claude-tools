# Copies the plugin and the theme into an Obsidian vault. Notes and settings are not touched.
# Usage: powershell -ExecutionPolicy Bypass -File install.ps1 "C:\path\to\your\vault"
param([Parameter(Mandatory)][string]$Vault)
$ErrorActionPreference = 'Stop'

$settings = Join-Path $Vault '.obsidian'
if (-not (Test-Path -LiteralPath $settings)) {
  Write-Host "No Obsidian vault found at: $Vault" -ForegroundColor Red
  Write-Host 'Give the folder that holds your notes, and open it in Obsidian once before installing.'
  exit 1
}

$copies = @(
  @{ From = 'plugin\minimal-wysiwyg'; To = 'plugins\minimal-wysiwyg' }
  @{ From = 'theme\Black Minimal'; To = 'themes\Black Minimal' }
)
foreach ($copy in $copies) {
  $target = Join-Path $settings $copy.To
  New-Item -ItemType Directory -Path $target -Force | Out-Null
  Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $copy.From) -File | Copy-Item -Destination $target -Force
}

Write-Host 'Installed. Now restart Obsidian and follow "Turn it on" in the README.' -ForegroundColor Green
