<#
.SYNOPSIS
  Synchronise le depot HomeOps entre PC via git : commit, pull --rebase, push de la branche courante.
.DESCRIPTION
  A lancer en arrivant (recuperer le travail de l'autre PC) et en partant
  (pousser le travail local). main est protege : sur main, le script ne fait
  que le mettre a jour ; le travail se fait sur une branche <lot>/<sujet>,
  livree par pull request (CLAUDE.md). Garde-fou : refuse de committer si un
  fichier Office est ouvert (fichier de verrou ~$...).
.PARAMETER Message
  Message de commit personnalise. Par defaut : "sync <date heure>".
.PARAMETER Force
  Ignore l'avertissement sur les fichiers Office ouverts.
.EXAMPLE
  .\homeops-sync.ps1
.EXAMPLE
  .\homeops-sync.ps1 -Message "Ajout schema reseau"
#>
param(
    [string]$Message = "sync $(Get-Date -Format 'yyyy-MM-dd HH:mm')",
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-Location -Path $PSScriptRoot

Write-Host "== HomeOps sync ==" -ForegroundColor Cyan

# 1. Garde-fou : fichiers Office ouverts (verrou ~$...)
$locks = Get-ChildItem -Path . -Recurse -Filter '~$*' -Force -ErrorAction SilentlyContinue
if ($locks -and -not $Force) {
    Write-Host "ATTENTION : fichiers Office ouverts detectes :" -ForegroundColor Yellow
    $locks | ForEach-Object { Write-Host "  - $($_.FullName)" -ForegroundColor Yellow }
    Write-Host "Ferme-les puis relance, ou force avec : .\homeops-sync.ps1 -Force" -ForegroundColor Yellow
    exit 1
}

$branch = git branch --show-current

# 2. Sur main (protege) : seulement le mettre a jour, sans jamais committer.
if ($branch -eq 'main') {
    if (git status --porcelain) {
        Write-Host "Modifications locales sur main : cree d'abord une branche, puis relance :" -ForegroundColor Yellow
        Write-Host "  git switch -c <lot>/<sujet>" -ForegroundColor Yellow
        exit 1
    }
    Write-Host "-> git pull --ff-only" -ForegroundColor DarkGray
    git pull --ff-only
    if ($LASTEXITCODE -ne 0) { Write-Host "Echec de la mise a jour de main." -ForegroundColor Red; exit 1 }
    Write-Host "main a jour. Pour travailler : git switch -c <lot>/<sujet>" -ForegroundColor Green
} else {
    # 3. Branche de travail : committer le travail local (checkpoint, regroupe a la fusion).
    git add -A
    git diff --cached --quiet
    if ($LASTEXITCODE -ne 0) {
        Write-Host "-> commit : $Message" -ForegroundColor DarkGray
        git commit -m $Message | Out-Null
    } else {
        Write-Host "Rien a committer en local." -ForegroundColor DarkGray
    }

    # 4. Rejouer sur la branche distante si elle existe deja, puis pousser (suivi cree au premier push).
    $upstream = & { $ErrorActionPreference = 'Continue'; git rev-parse --abbrev-ref '@{u}' 2>$null }
    if ($upstream) {
        Write-Host "-> git pull --rebase --autostash" -ForegroundColor DarkGray
        git pull --rebase --autostash
        if ($LASTEXITCODE -ne 0) {
            Write-Host "Conflit au rebase. Resous-le (git status), puis :" -ForegroundColor Red
            Write-Host "  git rebase --continue ; git push   (ou  git rebase --abort  pour annuler)" -ForegroundColor Red
            exit 1
        }
    }
    Write-Host "-> git push -u origin $branch" -ForegroundColor DarkGray
    git push -u origin HEAD
    if ($LASTEXITCODE -ne 0) { Write-Host "Echec du push." -ForegroundColor Red; exit 1 }
    Write-Host "Synchro terminee : $branch a jour sur origin." -ForegroundColor Green
}

# 5. Les deux PC doivent avoir le SDK fige par global.json (correctifs de la meme version acceptes).
$required = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
$current = if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    & { $ErrorActionPreference = 'Continue'; dotnet --version 2>$null }
}
if ($current -and $LASTEXITCODE -eq 0) {
    Write-Host "SDK .NET $current (global.json : $required)." -ForegroundColor DarkGray
} else {
    Write-Host "SDK .NET $required absent sur ce poste. Installer : winget install --id Microsoft.DotNet.SDK.10" -ForegroundColor Yellow
}
