#!/usr/bin/env bash
# Contrôles du lab à travers le reverse proxy (spec §18.4 et §19.2), compte Admin / SMOKE_PASSWORD (aléatoire par défaut) :
#   smoke    lab vierge lancé : santé, en-têtes, initialisation, connexion, sonde TCP exécutée par le worker, courriel de
#            test reçu par le relais de capture.
#   restore  lab initialisé par smoke avec le même SMOKE_PASSWORD : sauvegarde, perte totale des volumes, restauration,
#            puis clés, sessions, trace d'audit, initialisation toujours fermée et connexion du compte (prépare REC29).
set -euo pipefail
cd "$(dirname "$0")/.."

# MSYS_NO_PATHCONV : sous Git Bash, les chemins des conteneurs passent tels quels à docker.
compose() { MSYS_NO_PATHCONV=1 docker compose -f deploy/compose.lab.yaml --profile app "$@"; }
base=https://localhost:8443
password=${SMOKE_PASSWORD:-$(head -c 24 /dev/urandom | base64 | tr -d '/+=')}
jar=$(mktemp)
trap 'rm -f "$jar"' EXIT

check() {
    if [ "$2" = "$3" ]; then echo "ok     $1"; else echo "ÉCHEC  $1 : attendu $3, obtenu $2"; exit 1; fi
}
web() { curl -sk --max-time 10 -b "$jar" -c "$jar" "$@"; }
status() { web -o /dev/null -w '%{http_code}' "$@"; }
token() { web "$base$1" | sed -n '/__RequestVerificationToken/{s/.*value="\([^"]*\)".*/\1/p;q}'; } # premier jeton de la page
ready() {
    compose exec -T web bash -c \
        'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.0\r\n\r\n" >&3 && head -n1 <&3' | cut -d' ' -f2
}
keys() { compose exec -T web ls /var/lib/homeops/keys; }
sql() { compose exec -T db psql -U postgres -d homeops -tAc "$1"; }

health() {
    for _ in $(seq 30); do [ "$(ready)" = 200 ] && break; sleep 1; done
    check "readiness interne (base, schéma, worker)" "$(ready)" 200
    check "santé fermée au proxy" "$(status "$base/health/ready")" 404
    check "en-tête CSP" "$(web -o /dev/null -D - "$base/setup" | grep -ci '^content-security-policy: default-src')" 1
}
access() {
    check "initialisation fermée" "$(status "$base/setup")" 404
    check "connexion" "$(status --data-urlencode "Login=Admin" --data-urlencode "Password=$password" \
        --data-urlencode "__RequestVerificationToken=$(token /auth/login)" "$base/auth/login")" 302
    check "page compte" "$(status "$base/profile")" 200
}

case "${1:-}" in
smoke)
    health
    check "initialisation" "$(status --data-urlencode "Secret@deploy/secrets/bootstrap_secret" --data-urlencode "Login=Admin" \
        --data-urlencode "Password=$password" --data-urlencode "Confirmation=$password" \
        --data-urlencode "__RequestVerificationToken=$(token /setup)" "$base/setup")" 201
    access
    service=$(web -o /dev/null -w '%{redirect_url}' --data-urlencode "Name=Proxy" --data-urlencode "Address=https://localhost" \
        --data-urlencode "__RequestVerificationToken=$(token /services/new)" "$base/services" | sed 's#.*/##')
    check "sonde ajoutée" "$(status --data-urlencode "Name=TCP 443" --data-urlencode "Type=Tcp" --data-urlencode "Target=172.30.90.10" \
        --data-urlencode "Port=443" --data-urlencode "__RequestVerificationToken=$(token "/services/$service/probes/new")" \
        "$base/services/$service/probes")" 302
    for _ in $(seq 30); do [ -n "$(sql 'SELECT 1 FROM probe_result LIMIT 1')" ] && break; sleep 1; done
    check "sonde exécutée par le worker" "$(sql 'SELECT outcome FROM probe_result LIMIT 1')" PASS
    version=$(web "$base/settings" | sed -n 's/.*name="Version" value="\([0-9]*\)".*/\1/p' | head -1)
    check "destinataire enregistré" "$(status --data-urlencode "NotificationEmail=admin@lab.homeops.test" --data-urlencode "Timezone=Europe/Paris" \
        --data-urlencode "DefaultIntervalSeconds=60" --data-urlencode "DefaultTimeoutSeconds=5" --data-urlencode "DefaultFailThreshold=3" \
        --data-urlencode "DefaultSuccessThreshold=2" --data-urlencode "TlsWarningDays=30" --data-urlencode "Version=$version" \
        --data-urlencode "__RequestVerificationToken=$(token /settings)" "$base/settings")" 302
    check "courriel de test demandé" "$(web -o /dev/null -w '%{redirect_url}' --data-urlencode "__RequestVerificationToken=$(token /settings)" \
        "$base/settings/email-test")" "$base/settings?notice=test-queued"
    # SENT n'est écrit qu'après l'accusé du relais : le message est alors déjà capturé.
    for _ in $(seq 30); do [ "$(sql "SELECT state FROM notification_outbox WHERE type = 'TEST'")" = SENT ] && break; sleep 1; done
    check "courriel marqué envoyé" "$(sql "SELECT state FROM notification_outbox WHERE type = 'TEST'")" SENT
    check "courriel reçu une fois par le relais" \
        "$(curl -s --max-time 5 http://127.0.0.1:58025/api/v1/messages | grep -o 'TEST : courriel de test' | wc -l | tr -d ' ')" 1
    ;;
restore)
    : "${SMOKE_PASSWORD:?à exporter, le même que pour smoke}"
    keys_before=$(keys)
    archive=$(compose run --rm backup backup | sed -n 's/^Sauvegarde : //p')
    check "sauvegarde chiffrée" "${archive:+créée}" créée
    started=$(date +%s)
    compose down -v
    compose up -d --wait db
    compose run --rm -v ./deploy/secrets/backup_identity:/identity:ro backup restore "$archive"
    check "sessions révoquées" "$(sql 'SELECT count(*) FROM auth_session WHERE revoked_at IS NULL')" 0
    check "restauration tracée" "$(sql 'SELECT correlation_id FROM audit_event ORDER BY occurred_at DESC LIMIT 1')" "$archive"
    compose up -d --wait
    echo "Durée de restauration : $(( $(date +%s) - started )) s"
    check "clés Data Protection restaurées" "$(keys)" "$keys_before"
    health
    access
    ;;
*)
    echo "usage : deploy/lab-check.sh smoke | restore" >&2
    exit 2
    ;;
esac
