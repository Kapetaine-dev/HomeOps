#!/usr/bin/env bash
# Contrôles du lab à travers le reverse proxy (spec §18.4 et §19.2), compte Admin / SMOKE_PASSWORD (aléatoire par défaut) :
#   smoke    lab vierge lancé : santé, en-têtes, PWA, autorité du lab et certificat par nom et par adresse IP,
#            initialisation, connexion, sonde TCP exécutée par le worker, courriel de test reçu par le relais de capture ;
#            connecteur Docker : liste, conteneurs de HomeOps refusés, identité mTLS, routes, association depuis le Web vérifiée par le worker, arrêt et démarrage confirmés depuis le Web puis
#            exécutés par le worker, protection conservée, levée du verrou d'une issue rendue indéterminée en base (simulée)
#            par la procédure locale, worker arrêté, saisie incomplète refusée sans démarrer de worker ; redémarrage de la
#            cible exécuté une seule fois et journal conservé (REC17 à REC20) ; prise simulée (REC21, REC22, simulées faute
#            de prise réelle) : mode simulé affiché, mot de passe refusé puis prise testée hors historique et enregistrée,
#            référence puis delta du compteur, JSON incomplet écarté, lecture seule en Digest (aucune commande) ; kiosque
#            activé par son secret : synthèse réduite avec l'énergie simulée, sans adresse, administration fermée (REC04) ;
#            corps de plus de 64 Kio refusé ; aucun secret du déploiement dans les journaux, la configuration des conteneurs ni
#            les images (REC28) ;
#            accès distant simulé, conteneur tailscale arrêté : Funnel absent, santé fermée, écoute réservée au réseau
#            vpn, adresse et protocole du client crus du seul conteneur tailscale, dernière adresse seule (REC25).
#   restore  lab initialisé par smoke avec le même SMOKE_PASSWORD : commande et courriel en attente (worker figé puis tué),
#            sauvegarde avec le journal du connecteur, restaurations refusées application connectée et journal présent,
#            perte totale de l'hôte (conteneurs et volumes de HomeOps et du connecteur ; la cible reste), restauration de la
#            base puis du journal, puis clés, sessions, trace d'audit, initialisation toujours fermée, connexion, prise relue
#            avec le mot de passe restauré, opération ancienne relue dans le journal restauré ; mode de récupération : rien
#            d'envoyé ni de nouvelle commande, puis rapprochement et levée par la procédure locale, commande close sans envoi
#            (journal d'origine reconnu, non recréé), cible jamais redémarrée ; RPO et RTO affichés (REC29).
#   migration lab sain après restore, même SMOKE_PASSWORD (REC31) : schéma plus récent que les images (version précédente
#            relancée après une migration) : readiness en échec, worker inactif, commande refusée, puis rétabli avec le
#            schéma attendu ; migration en échec (dernière migration rejouée sur une base qui la porte déjà) : Web et
#            worker non relancés, base intacte, puis version précédente relancée ; historique remis si un contrôle échoue.
set -euo pipefail
cd "$(dirname "$0")/.."
unset HOMEOPS_LAB_ADDRESS # contrôles par la boucle locale : proxy recréé sans l'adresse du réseau local (guide, §2)

# MSYS_NO_PATHCONV : sous Git Bash, les chemins des conteneurs passent tels quels à docker.
compose() { MSYS_NO_PATHCONV=1 docker compose -f deploy/compose.lab.yaml --profile app "$@"; }
base=https://localhost:8443
project=${COMPOSE_PROJECT_NAME:-homeops-lab} # un autre nom isole un essai local du lab habituel
[ "$project" != homeops ] || { echo "projet homeops réservé au réel (guide, §9)" >&2; exit 1; }
password=${SMOKE_PASSWORD:-$(head -c 24 /dev/urandom | base64 | tr -d '/+=')}
jar=$(mktemp) kiosk_jar=$(mktemp) ca=$(mktemp) values=$(mktemp) dump=$(mktemp) box=
trap 'rm -f "$jar" "$kiosk_jar" "$ca" "$values" "$dump"; [ -z "$box" ] || docker rm "$box" > /dev/null' EXIT

check() {
    if [ "$2" = "$3" ]; then echo "ok     $1"; else echo "ÉCHEC  $1 : attendu $3, obtenu $2"; exit 1; fi
}
web() { curl -sk --max-time 10 -b "$jar" -c "$jar" "$@"; }
status() { web -o /dev/null -w '%{http_code}' "$@"; }
token() { "${2:-web}" "$base$1" | sed -n '/__RequestVerificationToken/{s/.*value="\([^"]*\)".*/\1/p;q}'; } # premier jeton de la page
kiosk() { curl -sk --max-time 10 -b "$kiosk_jar" -c "$kiosk_jar" "$@"; } # navigateur du kiosque, distinct de l'administrateur
ready() {
    compose exec -T web bash -c \
        'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.0\r\n\r\n" >&3 && head -n1 <&3' | cut -d' ' -f2
}
keys() { compose exec -T web ls /var/lib/homeops/keys; }
sql() { compose exec -T db psql -U postgres -d homeops -tAc "$1"; }
container() { docker inspect -f '{{.Id}}' "$(compose ps -q "$1")"; }
started() { docker inspect -f '{{.State.StartedAt}}' "$1"; }
# Appels du connecteur depuis le réseau de pilotage, avec le certificat du worker : chemin, puis options de curl.
connector() { compose run --rm -T connector-check "${@:2}" "https://connector:8443$1"; }
connector_status() { connector "$1" -o /dev/null -w '%{http_code}' "${@:2}"; }
field() { grep -o "\"$1\":\"[A-Za-z_]*\"" | cut -d'"' -f4; }
uuid() { od -An -tx1 -N16 /dev/urandom | tr -d ' \n' | sed -E 's/(.{8})(.{4})(.{4})(.{4})(.{12})/\1-\2-\3-\4-\5/'; }
# Commande confirmée depuis le Web sur le service $service (liaison en révision 1) : action, clé, protection éventuelle.
intervene() { status --data-urlencode "action=$1" --data-urlencode "associationRevision=1" --data-urlencode "key=$2" \
    --data-urlencode "confirmed=true" --data-urlencode "durationMinutes=60" ${3:+--data-urlencode "protection=$3"} \
    --data-urlencode "__RequestVerificationToken=$(token "/services/$service")" "$base/services/$service/interventions"; }
# Procédures de l'exploitant, dans l'image du worker (seul client du connecteur), entrée éventuelle sur stdin.
operator() { compose run --rm --no-deps -T worker "$@"; }
mails() { curl -s --max-time 5 http://127.0.0.1:58025/api/v1/messages | grep -o 'TEST : courriel de test' | wc -l | tr -d ' '; }
# Prise simulée (spec §17) : pilotage des scénarios, publié sur la seule boucle locale de l'hôte.
pm1() { curl -sf --max-time 5 "http://127.0.0.1:58081/lab/$1" "${@:2}"; }
pm1_state() { pm1 state -X PUT -H 'Content-Type: application/json' -d "$1"; }
# Valeur SQL attendue d'ici 90 s, plus d'un cycle de relevé (60 s).
await() { for _ in $(seq 90); do [ "$(sql "$1")" = "$2" ] && break; sleep 1; done; sql "$1"; }

health() {
    for _ in $(seq 30); do [ "$(ready)" = 200 ] && break; sleep 1; done
    check "readiness interne (base, schéma, worker)" "$(ready)" 200
    check "santé fermée au proxy" "$(status "$base/health/ready")" 404
    check "en-tête CSP" "$(web -o /dev/null -D - "$base/setup" | grep -ci '^content-security-policy: default-src')" 1
    # PWA (REQ-U04) : servie par le proxy, sans session.
    check "PWA : manifeste, service worker et page hors ligne" "$(for p in manifest.webmanifest sw.js offline.html; do
        curl -sk --max-time 10 -o /dev/null -w '%{http_code} %{content_type};' "$base/$p"; done)" \
        "200 application/manifest+json;200 text/javascript;200 text/html;"
    # Appareils du réseau local (guide, §2) : autorité servie, puis certificat approuvé par elle, par le nom et par
    # l'adresse IP (sans SNI, comme un téléphone qui joint le poste par son adresse). --ssl-no-revoke : Schannel (Windows)
    # exige une liste de révocation que l'autorité locale ne publie pas ; sans effet ailleurs.
    check "autorité du lab servie" "$(curl -sk --max-time 10 -o "$ca" -w '%{http_code} %{content_type}' "$base/lab-ca.crt")" \
        "200 application/x-x509-ca-cert"
    check "autorité servie identique à celle du proxy" \
        "$(compose exec -T proxy cat /data/caddy/pki/authorities/local/root.crt | cmp -s - "$ca" && echo oui)" oui
    check "certificat approuvé par l'autorité : nom, puis adresse IP" "$(for h in localhost 127.0.0.1; do
        curl -s --ssl-no-revoke --max-time 10 --cacert "$ca" -o /dev/null -w '%{http_code};' "https://$h:8443/manifest.webmanifest"
    done)" "200;200;"
}
# Accès distant (guide, §8) : le proxy reçoit le conteneur tailscale en HTTP sur le réseau vpn. Simulé à son adresse
# (vpn-check), conteneur arrêté, puis à une autre (vpn-intruder). L'adresse du client se lit au limiteur des connexions,
# 10 par minute et par adresse : 21 essais en moins d'une minute tiennent dans au plus deux fenêtres, dont l'une en compte
# au moins 11. La chaîne de deux adresses simule un relais qui ajouterait au lieu de remplacer : seule la dernière compte.
remote() {
    local host=homeops-lab.exemple.ts.net
    if [ -n "$(docker ps -q --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.service=tailscale)" ]; then
        echo "ÉCHEC  accès distant : conteneur tailscale démarré, à arrêter (docker compose stop tailscale)"; exit 1
    fi
    vpn() { compose run --rm -T "$@"; }
    logins() { # service, puis X-Forwarded-For de l'essai n (format printf) : limité ou libre
        local args=() codes i
        for i in $(seq 21); do
            # shellcheck disable=SC2059
            args+=(--next -s -m 10 -o /dev/null -w '%{http_code} ' -X POST -H "Host: $host"
                -H "X-Forwarded-For: $(printf "$2" "$i")" http://proxy:8080/auth/login)
        done
        codes=$(vpn "$1" "${args[@]:1}")
        [[ $codes == *429* ]] && echo limité || echo libre
    }
    hsts() { vpn "$1" -s -m 10 -o /dev/null -D - -H "Host: $host" -H 'X-Forwarded-Proto: https' http://proxy:8080/auth/login |
        grep -ci '^strict-transport-security' || true; }
    check "accès distant : Funnel absent de la configuration" "$(grep -c AllowFunnel deploy/proxy/tailscale-serve.json || true)" 0
    check "accès distant : santé fermée" "$(vpn vpn-check -s -m 10 -o /dev/null -w '%{http_code}' http://proxy:8080/health/ready)" 404
    check "accès distant : écoute fermée aux autres réseaux"         "$(compose exec -T target curl -s -m 5 -o /dev/null -w '%{http_code}' http://proxy:8080/ || echo " $?")" "000 7"
    check "accès distant : adresse du client crue du conteneur tailscale" "$(logins vpn-check '100.64.1.%d')" libre
    check "accès distant : limite par client maintenue" "$(logins vpn-check 100.64.2.1)" limité
    check "accès distant : seule l'adresse ajoutée par le conteneur tailscale compte" "$(logins vpn-check '100.64.4.%d, 100.64.4.1')" limité
    check "accès distant : adresse forgée ignorée hors du conteneur tailscale" "$(logins vpn-intruder '100.64.3.%d')" limité
    check "accès distant : protocole cru du seul conteneur tailscale" "$(hsts vpn-check) $(hsts vpn-intruder)" "1 0"
}
# Secrets du déploiement et mots de passe du contrôle recherchés partout où ils n'ont rien à faire (REQ-SEC03), sans jamais
# être affichés : lignes trouvées comptées seulement. Le témoin prouve que la recherche les trouve ; une source vide ou
# illisible arrête le contrôle. Écartées, les lignes de moins de 16 caractères : fins de clés PEM.
leaks() {
    local image files images ids
    # ts_authkey n'existe qu'avec l'accès distant, heartbeat_url n'est rempli qu'avec un observateur.
    mapfile -t files < <(find deploy/secrets -type f -size +0 \( -name '*_password' -o -name '*_secret' -o -name '*_key' \
        -o -name ts_authkey -o -name backup_identity -o -name heartbeat_url \))
    { grep -hv -e '^-----' "${files[@]}"; printf '%s\n' "$password" "$plug_password"; } \
        | tr -d '\r' | awk 'length >= 16' > "$values"
    search() { grep -aFcf "$values" || true; }
    absent() { # libellé, puis commande dont la sortie ne doit porter aucun secret
        "${@:2}" > "$dump"
        [ -s "$dump" ] || { echo "ÉCHEC  $1 : rien à contrôler"; exit 1; }
        check "$1" "$(search < "$dump")" 0
    }
    check "secrets : témoin trouvé dans le fichier monté" "$(compose exec -T db cat /run/secrets/db_admin_password | search)" 1
    absent "secrets : absents des journaux" compose logs --no-color
    mapfile -t ids < <(compose ps -aq)
    absent "secrets : absents de la configuration des conteneurs" docker inspect "${ids[@]}"
    mapfile -t images < <(compose --profile ops config --images | tr -d '\r' | grep '^homeops-' | sort -u)
    check "secrets : images de HomeOps" "${images[*]}" \
        "homeops-backup:lab homeops-connector:lab homeops-pm1-sim:lab homeops-web:lab homeops-worker:lab"
    for image in "${images[@]}"; do
        box=$(docker create "$image")
        absent "secrets : absents de l'image $image" docker export "$box"
        absent "secrets : absents de l'historique de $image" docker history --no-trunc "$image"
        docker rm "$box" > /dev/null
        box=
    done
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
    remote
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
    check "courriel reçu une fois par le relais" "$(mails)" 1

    # Prise simulée (REC21, simulée) : protégée par mot de passe, testée puis enregistrée depuis le Web, chaque fois lue par
    # le worker ; le test n'entre pas dans l'historique. Relevés contrôlés en fin de smoke, après plusieurs cycles.
    plug_password=$(head -c 18 /dev/urandom | base64 | tr -d '/+=')
    pm1_state "{\"password\":\"$plug_password\",\"power\":120}"
    page=$(web "$base/settings")
    check "énergie : aucune prise, mode simulé affiché" \
        "$(grep -c 'aucune : suivi non configuré' <<< "$page") $(grep -c 'badge-busy">simulé<' <<< "$page")" "1 1"
    energy() { status --data-urlencode "Energy.Revision=0" --data-urlencode "Energy.Enabled=true" \
        --data-urlencode "Energy.Address=172.30.90.20" --data-urlencode "Energy.Password=$1" --data-urlencode "Energy.Tariff=0,25" \
        --data-urlencode "Energy.MaxPowerW=3680" --data-urlencode "__RequestVerificationToken=$(token /settings)" "$base/settings/energy${2:-}"; }
    check "énergie : mauvais mot de passe refusé par la prise" "$(energy "faux-$plug_password" /test)" 422
    check "énergie : prise testée" "$(energy "$plug_password" /test)" 200
    check "énergie : tests exécutés par le worker, hors historique" \
        "$(sql "SELECT string_agg(coalesce(result_code, device_identity), ' ' ORDER BY requested_at) FROM energy_check") $(sql 'SELECT count(*) FROM energy_source')" \
        "AUTH_FAILED shellypmminig3-84fce63957f0 0"
    check "énergie : prise enregistrée" "$(energy "$plug_password")" 302
    check "énergie : source simulée active" "$(sql "SELECT kind || ' ' || device_identity FROM energy_source WHERE enabled")" \
        "SIMULATED shellypmminig3-84fce63957f0"

    # La liste est fournie au déploiement : la cible et, pour prouver l'exclusion, le Web (étiquette HomeOps).
    target=$(container target)
    printf '%s\n%s\n' "$target" "$(container web)" > deploy/secrets/connector_allowlist
    compose up -d --wait --force-recreate --no-deps connector
    # Matrice de compatibilité (spec §14.4) : version du moteur et version d'API utilisée, lues sur la santé.
    echo "info   connecteur : $(compose exec -T connector bash -c \
        'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.0\r\n\r\n" >&3 && tail -n1 <&3')"
    # Sans certificat client, le connecteur coupe la connexion après la négociation : code 56 de curl, distinct d'un
    # nom inconnu (6), d'un refus de connexion (7) ou d'un certificat serveur refusé (60).
    check "connecteur : certificat client exigé" "$(compose run --rm -T --entrypoint curl connector-check -s -o /dev/null \
        --cacert /run/secrets/connector_cert "https://connector:8443/v1/containers/$target/state"; echo $?)" 56
    check "connecteur : état de la cible" "$(connector "/v1/containers/$target/state" | field state)" running
    check "connecteur : conteneur hors liste refusé" "$(connector "/v1/containers/$(container db)/state" | field code)" CONTAINER_NOT_ALLOWED
    check "connecteur : conteneur de HomeOps refusé" "$(connector "/v1/containers/$(container web)/state" | field code)" CONTAINER_PROTECTED
    check "connecteur : route non permise" "$(connector_status "/v1/containers/$target/exec" -X POST)" 404
    # Association depuis le Web (REC17) : chaque identifiant est vérifié par le worker auprès du connecteur.
    associate() { status --data-urlencode "containerId=$1" --data-urlencode "associationRevision=0" \
        --data-urlencode "__RequestVerificationToken=$(token "/services/$service")" "$base/services/$service/docker"; }
    check "association : conteneur hors liste refusé" "$(associate "$(container db)")" 422
    check "association : conteneur de HomeOps refusé" "$(associate "$(container web)")" 422
    check "association : refus vérifiés par le worker" \
        "$(sql "SELECT string_agg(result_code, ' ' ORDER BY result_code) FROM container_check")" "CONTAINER_NOT_ALLOWED CONTAINER_PROTECTED"
    check "association : cible associée" "$(associate "$target")" 302
    check "association : état de la cible relevé" "$(sql 'SELECT last_state FROM docker_association WHERE inactive_at IS NULL')" running
    # Commandes confirmées depuis le Web (REC18, REC19) : protection persistée avec la mise en file, envoi par le worker.
    succeeded() {
        for _ in $(seq 30); do [ "$(sql "SELECT count(*) FROM intervention WHERE state = 'SUCCEEDED'")" = "$1" ] && break; sleep 1; done
        sql "SELECT string_agg(action || ' ' || state, ', ' ORDER BY requested_at) FROM intervention"
    }
    key=$(uuid)
    check "intervention : arrêt sans protection refusé" "$(intervene Stop "$key")" 422
    check "intervention : arrêt confirmé mis en file" "$(intervene Stop "$key" Suspended)" 302
    check "intervention : protection enregistrée avec la commande" "$(sql "SELECT mode FROM service WHERE id = '$service'")" SUSPENDED
    check "intervention : double envoi reconnu" "$(intervene Stop "$key" Suspended)" 302
    check "intervention : arrêt exécuté une fois par le worker" "$(succeeded 1)" "STOP SUCCEEDED"
    check "intervention : cible arrêtée" "$(docker inspect -f '{{.State.Status}}' "$target")" exited
    check "intervention : démarrage confirmé" "$(intervene Start "$(uuid)")" 302
    check "intervention : démarrage exécuté" "$(succeeded 2)" "STOP SUCCEEDED, START SUCCEEDED"
    check "intervention : cible relancée, protection conservée" \
        "$(docker inspect -f '{{.State.Status}}' "$target") $(sql "SELECT mode FROM service WHERE id = '$service'")" "running SUSPENDED"
    # Levée contrôlée d'un verrou (REC20, spec §10.2) : issue du démarrage rendue indéterminée en base (simulé), worker arrêté
    # proprement, journal du connecteur relu par la procédure locale, opérateur et motif enregistrés, historique conservé.
    last=$(sql "SELECT id FROM intervention WHERE action = 'START'")
    sql "UPDATE intervention SET state = 'UNKNOWN', completed_at = NULL, result_code = 'RESULT_UNVERIFIED' WHERE id = '$last'" > /dev/null
    check "verrou : commande refusée tant que l'issue est indéterminée" "$(intervene Restart "$(uuid)")" 409
    compose stop worker
    # Saisie incomplète : usage, jamais un worker complet qui reprendrait les commandes pendant la levée.
    usage=$(timeout 60 docker compose -f deploy/compose.lab.yaml --profile app run --rm --no-deps -T worker release-intervention 2>&1) \
        && code=0 || code=$?
    check "verrou : référence manquante refusée, worker non démarré" "$code $(grep -c '^usage : ' <<< "$usage")" "2 1"
    release=$(printf 'Smoke\nissue relue dans le journal du connecteur\n' | operator release-intervention "$last") || true
    check "verrou : journal du connecteur relu" "$(grep -o 'Journal du connecteur : SUCCEEDED' <<< "$release")" "Journal du connecteur : SUCCEEDED"
    check "verrou : levée enregistrée, historique indéterminé" \
        "$(sql "SELECT state || ' ' || verified_by || ' ' || (lock_released_at IS NOT NULL) FROM intervention WHERE id = '$last'")" "UNKNOWN Smoke true"
    compose start worker
    for _ in $(seq 30); do [ "$(ready)" = 200 ] && break; sleep 1; done
    check "verrou : commande de nouveau acceptée" "$(intervene Restart "$(uuid)")" 302
    check "verrou : redémarrage exécuté" "$(succeeded 2)" "STOP SUCCEEDED, START UNKNOWN, RESTART SUCCEEDED"
    before=$(started "$target")
    operation=$(uuid)
    restart() { connector /v1/operations -H 'Content-Type: application/json' \
        -d "{\"operationId\":\"$operation\",\"containerId\":\"$target\",\"action\":\"restart\",\"requestHash\":\"$1\"}"; }
    check "connecteur : redémarrage journalisé puis exécuté" "$(restart "$(printf %064d 1)" | field state)" SUCCEEDED
    after=$(started "$target")
    check "cible redémarrée" "$([ "$after" != "$before" ] && echo oui)" oui
    check "connecteur : opération rejouée depuis le journal" "$(restart "$(printf %064d 1)" | field state)" SUCCEEDED
    check "cible non redémarrée une seconde fois" "$(started "$target")" "$after"
    check "connecteur : même clé, autre contenu" "$(restart "$(printf %064d 2)" | field code)" IDEMPOTENCY_CONFLICT
    compose up -d --wait --force-recreate --no-deps connector
    check "connecteur : journal conservé au redémarrage" "$(connector "/v1/operations/$operation" | field state)" SUCCEEDED

    # Relevés de la prise simulée (REC22, simulée) : référence puis delta à 120 W ; JSON incomplet écarté, puis intervalle valide
    # qui l'enjambe à la reprise (aucun delta ne part du relevé écarté).
    check "énergie : référence puis delta du compteur" \
        "$(await "SELECT count(*) > 0 FROM energy_interval WHERE delta_wh > 0 AND quality = 'VALID'" t) $(sql 'SELECT reason FROM energy_epoch')" \
        "t FIRST_REFERENCE"
    pm1_state '{"mode":"MissingFields"}'
    check "énergie : JSON incomplet écarté" "$(await "SELECT count(*) > 0 FROM energy_reading WHERE error_code = 'INCOMPLETE'" t)" t
    pm1_state '{"mode":"Normal"}'
    check "énergie : reprise par-dessus le relevé écarté" "$(await "SELECT count(*) > 0 FROM energy_interval i
        JOIN energy_reading s ON s.id = i.start_reading_id JOIN energy_reading e ON e.id = i.end_reading_id
        JOIN energy_reading x ON x.error_code = 'INCOMPLETE' AND x.observed_at > s.observed_at AND x.observed_at < e.observed_at
        WHERE i.quality = 'VALID' AND i.delta_wh > 0" t)" t
    # Lecture seule (REQ-E10) : deux méthodes RPC en GET, mot de passe présenté en Digest seulement, jamais en Basic.
    requests=$(pm1 requests)
    check "énergie : aucune commande reçue par la prise" "$(grep -o '"method":"[A-Z]*","path":"[^"?]*' <<< "$requests" \
        | sed 's/"method":"\([A-Z]*\)","path":"/\1 /' | sort -u | paste -sd,)" "GET /rpc/PM1.GetStatus,GET /rpc/Shelly.GetDeviceInfo"
    check "énergie : authentification Digest seulement" "$(grep -o '"authorization":"[A-Za-z]*"' <<< "$requests" | sort -u | cut -d'"' -f4)" Digest
    # Consultation (REC21, REC23, simulées) : carte, détail et API à travers le proxy, données simulées signalées.
    check "énergie : carte de la vue d'ensemble" "$(web "$base/" | grep -o 'href="/energy"' | head -1)" 'href="/energy"'
    check "énergie : détail, données simulées signalées" "$(web "$base/energy" | grep -o 'Données simulées' | head -1)" "Données simulées"
    api=$(web "$base/api/energy")
    check "énergie : API, source simulée et énergie mesurée" \
        "$(grep -o '"simulated":[a-z]*' <<< "$api") $(grep -cE '"energy":\{"kwh":[0-9.]+' <<< "$api")" '"simulated":true 1'
    # Kiosque (REC04 ; REC23, simulée) : session distincte, synthèse réduite calculée par le serveur, adresse du service absente.
    kiosk_token=$(token /kiosk/activate kiosk)
    check "kiosque : activation par son secret" "$(kiosk -o /dev/null -w '%{http_code}' \
        --data-urlencode "KioskSecret@deploy/secrets/kiosk_secret" --data-urlencode "__RequestVerificationToken=$kiosk_token" \
        "$base/kiosk/activate")" 302
    check "kiosque : API, service et énergie simulée" "$(kiosk "$base/api/kiosk" | grep -o '"name":"Proxy"\|"simulated":true' | paste -sd' ')" \
        '"name":"Proxy" "simulated":true'
    fragment=$(kiosk "$base/kiosk/summary")
    check "kiosque : synthèse réduite, sans adresse ni lien d'administration" "$(grep -o 'Données simulées' <<< "$fragment" | head -1) \
$(grep -cE 'localhost|href="/(services|energy|settings)' <<< "$fragment" || true)" "Données simulées 0"
    check "kiosque : administration fermée" "$(kiosk -o /dev/null -w '%{redirect_url}' "$base/summary")" \
        "$base/auth/login?returnUrl=%2Fsummary"
    # Corps lu sur stdin : trop long pour une ligne de commande Windows.
    theme() { { printf 'padding='; head -c "$1" /dev/zero | tr '\0' a; } | status --data-binary @- --data-urlencode "theme=Dark" \
        --data-urlencode "__RequestVerificationToken=$(token /settings < /dev/null)" "$base/settings/theme"; }
    check "formulaire accepté, puis refusé au-delà de 64 Kio" "$(theme 1000) $(theme 70000)" "302 400"
    leaks
    ;;
restore)
    : "${SMOKE_PASSWORD:?à exporter, le même que pour smoke}"
    keys_before=$(keys)
    service=$(sql 'SELECT id FROM service LIMIT 1')
    target=$(container target)
    target_started=$(started "$target")
    access
    # En attente dans la sauvegarde (REC29) : worker figé, heartbeat encore récent ; commande confirmée et courriel de test
    # demandés depuis le Web, après l'espacement d'une minute entre deux courriels de test.
    compose pause worker
    sleep "$(sql "SELECT ceil(greatest(0, 61 - extract(epoch FROM now() - max(created_at)))) FROM notification_outbox WHERE type = 'TEST'")"
    check "commande en file lors de la sauvegarde" "$(intervene Restart "$(uuid)")" 302
    check "courriel en attente lors de la sauvegarde" "$(web -o /dev/null -w '%{redirect_url}' \
        --data-urlencode "__RequestVerificationToken=$(token /settings)" "$base/settings/email-test")" "$base/settings?notice=test-queued"
    archive=$(compose run --rm backup backup | sed -n 's/^Sauvegarde : //p')
    check "sauvegarde chiffrée" "${archive:+créée}" créée
    identity=(-v ./deploy/secrets/backup_identity:/identity:ro)
    refused=$(compose run --rm "${identity[@]}" backup restore "$archive" 2>&1) || true
    check "restauration refusée, application connectée" "$(grep -o 'Web ou worker encore connecté' <<< "$refused")" "Web ou worker encore connecté"
    refused=$(compose run --rm "${identity[@]}" backup restore-journal "$archive" 2>&1) || true
    check "journal du connecteur : restauration refusée, journal présent" "$(grep -o 'Journal du connecteur présent' <<< "$refused")" \
        "Journal du connecteur présent"
    # Opération exécutée par le worker pendant smoke : son identifiant est celui de l'intervention.
    executed=$(sql "SELECT id FROM intervention WHERE action = 'RESTART' AND state = 'SUCCEEDED' ORDER BY requested_at DESC LIMIT 1")
    # Perte totale de l'hôte : worker tué figé (rien ne part), conteneurs et volumes de HomeOps et du connecteur supprimés ;
    # seule la cible reste, qui ne doit jamais être relancée.
    started=$(date +%s)
    compose kill worker
    compose rm -fsv web worker proxy db mail migrate connector
    docker volume rm "${project}_db-data" "${project}_web-keys" "${project}_proxy-data" "${project}_connector-data" > /dev/null
    compose up -d --wait db
    compose run --rm "${identity[@]}" backup restore "$archive"
    restored_at=$(sql 'SELECT now()')
    echo "RPO mesuré : $(sql "SELECT ceil(extract(epoch FROM to_timestamp($started) - max(observed_at))) FROM probe_result") s de résultats perdus" \
        "(dernier résultat sauvegardé, puis perte) ; en réel, au plus l'intervalle des sauvegardes"
    journal=$(compose run --rm "${identity[@]}" backup restore-journal "$archive")
    check "journal du connecteur restauré depuis l'archive" "$(grep -o 'connector_journal=present' <<< "$journal")" connector_journal=present
    check "sessions révoquées" "$(sql 'SELECT count(*) FROM auth_session WHERE revoked_at IS NULL')" 0
    check "restauration tracée" "$(sql 'SELECT correlation_id FROM audit_event ORDER BY occurred_at DESC LIMIT 1')" "$archive"
    compose up -d --wait
    echo "Durée de restauration : $(( $(date +%s) - started )) s"
    check "clés Data Protection restaurées" "$(keys)" "$keys_before"
    check "journal restauré : opération ancienne relue" "$(connector "/v1/operations/$executed" | field state)" SUCCEEDED
    health
    access
    # Mot de passe de la prise restauré avec les clés Data Protection : le worker relit la prise simulée.
    check "énergie : prise relue avec le mot de passe restauré" "$(await "SELECT string_agg(quality || coalesce(' ' || error_code, ''), ',')
        FROM (SELECT * FROM energy_reading WHERE observed_at > '$restored_at' ORDER BY observed_at LIMIT 1) r" VALID)" VALID
    # Mode de récupération (REQ-OPS04) : plus d'un cycle du dispatcher (1 s) et de l'outbox (5 s), rien n'est parti.
    sleep 6
    pending="SELECT state || coalesce(' ' || result_code, '') FROM intervention ORDER BY requested_at DESC LIMIT 1"
    check "récupération : commande restaurée non envoyée" "$(sql "$pending")" QUEUED
    check "récupération : courriel restauré non envoyé" "$(sql "SELECT state FROM notification_outbox ORDER BY created_at DESC LIMIT 1") $(mails)" "PENDING 0"
    check "récupération : nouvelle commande refusée" "$(intervene Start "$(uuid)")" 503
    reconciled=$(printf 'Smoke\n' | operator end-recovery) || true
    echo "$reconciled" | sed 's/^/info   /'
    # Journal recréé, la commande deviendrait UNKNOWN JOURNAL_RESET : le journal restauré garde sa date d'origine.
    check "rapprochement : commande restaurée close sans envoi" "$(sql "$pending")" "FAILED RESTORED_NOT_SENT"
    echo "RTO : service rétabli et rapproché moins de $(( $(date +%s) - started )) s après la perte (attentes des contrôles comprises)"
    check "rapprochement : mode levé et tracé" \
        "$(sql "SELECT count(*) FROM instance_settings WHERE recovery_since IS NULL") $(sql "SELECT actor_id FROM audit_event WHERE action = 'recovery.end'")" "1 Smoke"
    # Courriels réactivés : le courriel restauré repasse par les règles de l'outbox (contexte revérifié, abandon à 15 min).
    for _ in $(seq 15); do [ "$(mails)" = 1 ] && break; sleep 1; done
    check "levée : courriel restauré revérifié puis envoyé" "$(mails)" 1
    check "rapprochement : cible jamais redémarrée" "$(started "$target")" "$target_started"
    ;;
migration)
    : "${SMOKE_PASSWORD:?à exporter, le même que pour smoke}"
    history='migrations."__EFMigrationsHistory"'
    future=99991231235959_Future
    last=$(sql "SELECT max(migration_id) FROM $history WHERE migration_id <> '$future'")
    product=$(sql "SELECT product_version FROM $history WHERE migration_id = '$last'")
    # Contrôle en échec : historique remis tel qu'avant et pile relancée, le lab reste utilisable.
    repair() {
        sql "DELETE FROM $history WHERE migration_id = '$future';
            INSERT INTO $history VALUES ('$last', '$product') ON CONFLICT DO NOTHING" > /dev/null
        compose up -d --wait > /dev/null 2>&1
    }
    trap 'rc=$?; rm -f "$jar" "$kiosk_jar" "$ca"; [ $rc = 0 ] || repair' EXIT
    service=$(sql 'SELECT id FROM service LIMIT 1')
    access
    # Retour à la version précédente après une migration (REQ-DEP02, REQ-DEP04) : migrate ne connaît pas la migration plus
    # récente et n'y touche pas, le Web et le worker relancés la refusent.
    sql "INSERT INTO $history VALUES ('$future', '$product')" > /dev/null
    compose up -d --wait --force-recreate migrate web worker
    check "schéma plus récent : migrate sans effet" "$(sql "SELECT count(*) FROM $history WHERE migration_id > '$last'")" 1
    check "schéma plus récent : readiness en échec" "$(ready)" 503
    check "schéma plus récent : cause journalisée par le Web" "$(compose logs web | grep -c 'Schéma de base incompatible avec cette version.' | sed 's/^[1-9][0-9]*$/oui/')" oui
    worker_refuses() { logs=$(compose logs worker); grep -q 'aucun traitement (REQ-DEP02)' <<< "$logs" &&
        grep -q 'Interventions : schéma de base incompatible' <<< "$logs" && echo oui; }
    for _ in $(seq 30); do [ "$(worker_refuses)" = oui ] && break; sleep 1; done
    check "schéma plus récent : heartbeat et interventions suspendus" "$(worker_refuses) $(sql 'SELECT status FROM worker_heartbeat')" "oui STOPPING"
    check "schéma plus récent : commande refusée" "$(intervene Start "$(uuid)")" 503
    check "schéma plus récent : aucune commande en file" "$(sql "SELECT count(*) FROM intervention WHERE state = 'QUEUED'")" 0
    # Schéma de nouveau attendu (en réel : restauration de la sauvegarde d'avant la mise à jour, guide §6 et §9).
    sql "DELETE FROM $history WHERE migration_id = '$future'" > /dev/null
    for _ in $(seq 60); do [ "$(ready)" = 200 ] && compose logs worker | grep -q 'Interventions rétabli' && break; sleep 1; done
    check "schéma attendu : readiness et interventions rétablies" \
        "$(ready) $(compose logs worker | grep -q 'Interventions rétabli' && echo oui)" "200 oui"

    # Migration en échec (REQ-DEP04), comme une mise à jour : la dernière migration, rejouée, échoue sur la table qu'elle
    # crée (42P07) après avoir supprimé une contrainte ; les migrations en attente tiennent dans une seule transaction
    # (EF Core 9 et plus), la suppression est annulée. La preuve suppose qu'une instruction réussisse avant l'échec.
    dump() { compose exec -T db pg_dump -U postgres -s --restrict-key=homeops homeops | md5sum; }
    schema=$(dump)
    sql "DELETE FROM $history WHERE migration_id = '$last'" > /dev/null
    compose up -d --force-recreate migrate web worker > /dev/null 2>&1 || true
    check "migration en échec : migrate en erreur sur la table déjà présente" "$(docker inspect -f '{{.State.ExitCode}}' \
        "$(compose ps -aq migrate)") $(compose logs migrate | grep -c '42P07: relation .* already exists' | sed 's/^[1-9][0-9]*$/oui/')" "1 oui"
    check "migration en échec : Web et worker non relancés" "$(compose ps -q --status running web worker | wc -l | tr -d ' ')" 0
    check "migration en échec : schéma intact" "$(dump)" "$schema"
    check "migration en échec : migration non inscrite" "$(sql "SELECT count(*) FROM $history WHERE migration_id = '$last'")" 0
    # Retour à l'état d'avant (en réel : la version précédente, sur la base restée intacte).
    sql "INSERT INTO $history VALUES ('$last', '$product')" > /dev/null
    compose up -d --wait
    health
    access
    ;;
*)
    echo "usage : deploy/lab-check.sh smoke | restore | migration" >&2
    exit 2
    ;;
esac
