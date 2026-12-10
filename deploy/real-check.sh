#!/usr/bin/env bash
# Contrôles d'un projet réel vierge (spec §18.3, §18.4), démarré à côté du lab sans accès distant (aucune clé Tailscale),
# en CI ou en essai, jamais sur le réel en service : services du réel seuls, mêmes images que le lab (REQ-DEP01), aucun
# paramètre du lab, redémarrage automatique, réseaux et volumes propres, base jamais publiée, proxy sur la seule boucle
# locale (9443), initialisation ouverte, santé fermée aux navigateurs, sauvegarde chiffrée dans HOMEOPS_BACKUP_DIR ; lab
# toujours sain. Prérequis : images figées (tag-release.ps1), secrets du réel (new-secrets.ps1 -Real, clé publique de
# sauvegarde), paramètres dans l'environnement ou deploy/real/.env.
set -euo pipefail
cd "$(dirname "$0")/.."

# MSYS_NO_PATHCONV : sous Git Bash, les chemins des conteneurs passent tels quels à docker.
compose() { MSYS_NO_PATHCONV=1 docker compose -f deploy/real/compose.yaml "$@"; }
lab() { docker compose -f deploy/compose.lab.yaml --profile app "$@"; }
project=${COMPOSE_PROJECT_NAME:-homeops}
version=$(compose config --images | sed -n 's/^homeops-web://p' | head -n1)

check() {
    if [ "$2" = "$3" ]; then echo "ok     $1"; else echo "ÉCHEC  $1 : attendu $3, obtenu $2"; exit 1; fi
}
image_id() { docker image inspect -f '{{.Id}}' "$1"; }
container() { compose ps -q "$1"; }
env_of() { docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' "$(container "$1")"; }

compose up -d --wait db migrate web worker connector proxy

check "services du réel seuls" "$(compose --profile ops config --services | sort | tr '\n' ' ')" \
    "backup connector db migrate proxy tailscale web worker "
for name in web worker connector backup; do
    check "image $name : celle du lab" "$(image_id "homeops-$name:$version")" "$(image_id "homeops-$name:lab")"
done
for name in web worker connector; do
    check "conteneur $name : image figée" "$(docker inspect -f '{{.Image}}' "$(container "$name")")" "$(image_id "homeops-$name:lab")"
done
lab_images=$(lab --profile ops --profile vpn config --images | sort -u)
for image in $(compose --profile ops config --images | grep -v '^homeops-'); do
    check "image $image : celle du lab" "$(grep -cxF "$image" <<<"$lab_images")" 1
done

for name in web worker; do
    check "$name : environnement réel" "$(env_of "$name" | grep -cx 'HomeOps__Environment=real')" 1
    check "$name : ni simulation ni relais sans TLS" "$(env_of "$name" | grep -c 'Energy__Simulated\|Smtp__Mode=None' || true)" 0
done
for name in db web worker connector proxy; do
    c=$(container "$name")
    check "$name : redémarrage automatique" "$(docker inspect -f '{{.HostConfig.RestartPolicy.Name}}' "$c")" unless-stopped
    check "$name : volumes du projet" "$(docker inspect -f '{{range .Mounts}}{{if eq .Type "volume"}}{{println .Name}}{{end}}{{end}}' "$c" \
        | grep -vc "^${project}_\|^$" || true)" 0
    check "$name : réseaux du projet" "$(docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{println $k}}{{end}}' "$c" \
        | grep -vc "^${project}_\|^$" || true)" 0
done
check "base jamais publiée" "$(docker port "$(container db)" | wc -l | tr -d ' ')" 0
check "proxy sur la seule boucle locale" "$(docker port "$(container proxy)")" "443/tcp -> 127.0.0.1:9443"

check "Web prêt" "$(compose exec -T web bash -c \
    'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.0\r\n\r\n" >&3 && head -n1 <&3' | cut -d' ' -f2)" 200
check "installation vierge : initialisation" \
    "$(curl -sk --max-time 10 -o /dev/null -w '%{http_code} %{redirect_url}' https://localhost:9443/)" "302 https://localhost:9443/setup"
check "santé fermée aux navigateurs" "$(curl -sk --max-time 10 -o /dev/null -w '%{http_code}' https://localhost:9443/health/ready)" 404

archive=$(compose --profile ops run --rm backup backup | sed -n 's/^Sauvegarde : //p')
check "sauvegarde chiffrée dans HOMEOPS_BACKUP_DIR" \
    "$(compose --profile ops run --rm --no-deps --entrypoint sh backup -c "test -s '/backups/$archive' && echo oui")" oui

check "lab toujours sain" "$(docker inspect -f '{{.State.Health.Status}}' "$(lab ps -q web)")" healthy
