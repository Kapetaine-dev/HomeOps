#!/usr/bin/env bash
# Smoke test du lab (spec §18.4, étapes 4 et 5) à travers le reverse proxy : santé, en-têtes, initialisation, connexion.
# Prérequis : lab vierge lancé (docker compose -f deploy/compose.lab.yaml --profile app up -d --wait).
set -euo pipefail
cd "$(dirname "$0")/.."

base=https://localhost:8443
jar=$(mktemp)
trap 'rm -f "$jar"' EXIT

web() { curl -sk --max-time 10 -b "$jar" -c "$jar" "$@"; }
status() { web -o /dev/null -w '%{http_code}' "$@"; }
token() { web "$base$1" | sed -n 's/.*name="__RequestVerificationToken" type="hidden" value="\([^"]*\)".*/\1/p'; }
ready() {
    docker compose -f deploy/compose.lab.yaml exec -T web bash -c \
        'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.0\r\n\r\n" >&3 && head -n1 <&3' | cut -d' ' -f2
}
check() {
    if [ "$2" = "$3" ]; then echo "ok     $1"; else echo "ÉCHEC  $1 : attendu $3, obtenu $2"; exit 1; fi
}

for _ in $(seq 30); do [ "$(ready)" = 200 ] && break; sleep 1; done
check "readiness interne (base, schéma, worker)" "$(ready)" 200
check "santé fermée au proxy" "$(status "$base/health/ready")" 404
check "en-tête CSP" "$(web -o /dev/null -D - "$base/setup" | grep -ci '^content-security-policy: default-src')" 1

password=$(head -c 24 /dev/urandom | base64 | tr -d '/+=')
check "initialisation" "$(status --data-urlencode "Secret@deploy/secrets/bootstrap_secret" --data-urlencode "Login=Admin" \
    --data-urlencode "Password=$password" --data-urlencode "Confirmation=$password" \
    --data-urlencode "__RequestVerificationToken=$(token /setup)" "$base/setup")" 201
check "initialisation refermée" "$(status "$base/setup")" 404
check "connexion" "$(status --data-urlencode "Login=Admin" --data-urlencode "Password=$password" \
    --data-urlencode "__RequestVerificationToken=$(token /auth/login)" "$base/auth/login")" 302
check "page compte" "$(status "$base/profile")" 200
