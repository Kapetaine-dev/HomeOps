# Fige les images du lab, telles qu'il les a construites et essayees, sous une version pour le reel (spec 18.4, REQ-DEP01) :
# homeops-<image>:<version>, sans reconstruction (une reconstruction, meme depuis le cache, change l'empreinte). Version par
# defaut : le commit courant, arbre de travail propre exige. Une version deja attribuee a d'autres images est refusee :
# chaque version reste celle d'un retour arriere. Compatible Windows PowerShell 5.1 et PowerShell 7.
param([string]$Version)
if (-not $Version) {
    if (git -C $PSScriptRoot status --porcelain) { throw "arbre de travail modifie : valider les changements, ou donner -Version" }
    $Version = git -C $PSScriptRoot rev-parse --short HEAD
}
if ($Version -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$') { throw "version invalide : $Version" }
$names = 'web', 'worker', 'connector', 'backup'
foreach ($name in $names) {
    $lab = docker image ls --no-trunc -q "homeops-${name}:lab"
    if (-not $lab) { throw "image absente : homeops-${name}:lab (construire et essayer le lab d'abord)" }
    $tagged = docker image ls --no-trunc -q "homeops-${name}:$Version"
    if ($tagged -and $tagged -ne $lab) { throw "version deja attribuee a une autre image : homeops-${name}:$Version" }
}
foreach ($name in $names) {
    docker tag "homeops-${name}:lab" "homeops-${name}:$Version"
    if ($LASTEXITCODE -ne 0) { throw "etiquetage echoue : homeops-${name}:$Version" }
    "image figee : homeops-${name}:$Version"
}
