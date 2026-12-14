# Compile ToolHub et dépose la nouvelle version dans dist\update\.
# L'instance en cours la détecte et affiche le bandeau « Relancer maintenant ».
# Usage : .\tools\publish-update.ps1 "Ce qui a changé (affiché dans le bandeau)"
param([string]$Notes = "")

$ErrorActionPreference = "Stop"
$env:Path = [System.Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + $env:Path
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root "dist"
$update = Join-Path $dist "update"
$staging = Join-Path $env:TEMP "ToolHub-publish"

# Compilation hors du dossier surveillé, puis dépôt en une seule fois.
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root "src\ToolHub\ToolHub.csproj") -c Release -nologo -o $staging "-clp:ErrorsOnly;Summary"
if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué." }

New-Item -ItemType Directory -Force $update | Out-Null
if ($Notes) { Set-Content (Join-Path $update "notes.txt") $Notes -Encoding UTF8 }
else { Remove-Item (Join-Path $update "notes.txt") -ErrorAction SilentlyContinue }

if (-not (Test-Path (Join-Path $dist "ToolHub.exe"))) {
    # Première installation : pas d'instance à mettre à jour.
    Move-Item (Join-Path $staging "ToolHub.exe") (Join-Path $dist "ToolHub.exe") -Force
    Write-Host "ToolHub installé dans $dist"
} else {
    Move-Item (Join-Path $staging "ToolHub.exe") (Join-Path $update "ToolHub.exe") -Force
    Write-Host "Nouvelle version déposée dans $update : ToolHub affichera « Relancer maintenant »."
}
Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
