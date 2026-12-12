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
    if (-not $lab) { throw "image absente : homeops-${name}:lab (construire le lab, profils app et ops : guide, 9, etape 3)" }
    $tagged = docker image ls --no-trunc -q "homeops-${name}:$Version"
    if ($tagged -and $tagged -ne $lab) { throw "version deja attribuee a une autre image : homeops-${name}:$Version" }
}
# Images essayees : celles du lab encore demarre apres lab-check.sh smoke et restore, jamais une construction plus recente.
foreach ($name in 'web', 'worker', 'connector') {
    $container = docker ps -q --filter label=com.docker.compose.project=homeops-lab --filter "label=com.docker.compose.service=$name"
    if (-not $container) { throw "lab arrete : figer les images du lab demarre et essaye (guide, 9, etape 3)" }
    if ((docker inspect -f '{{.Image}}' $container) -ne (docker image inspect -f '{{.Id}}' "homeops-${name}:lab")) {
        throw "le lab tourne sur une autre image que homeops-${name}:lab : le recreer et l'essayer de nouveau"
    }
}
foreach ($name in $names) {
    docker tag "homeops-${name}:lab" "homeops-${name}:$Version"
    if ($LASTEXITCODE -ne 0) { throw "etiquetage echoue : homeops-${name}:$Version" }
    "image figee : homeops-${name}:$Version"
}
