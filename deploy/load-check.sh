#!/usr/bin/env bash
# Jeu de charge (REC33, spec §17.1) sur un lab isolé, projet homeops-load, profil de 2 vCPU (compose.load.yaml) :
#   base de 30 jours : 20 services de 3 sondes à 60 s (le maximum), créés par le Web, puis 30 jours de résultats, de pannes
#   avec leurs incidents et courriels, de connexions et de relevés d'énergie insérés avant eux ;
#   charge : deux sessions administrateur et un kiosque relisent la synthèse en boucle (requête, puis pause), après 2 min
#   d'échauffement ;
#   repos : collecte seule. Objectifs : REQ-PERF01 (synthèse p95 < 500 ms côté serveur, pendant la charge), REQ-PERF02
#   (retard p95 de lancement des contrôles < 5 s, cibles à latence contrôlée) et REQ-PERF04 (Web, worker, connecteur et
#   base sous 2 Gio et sous 25 % des 2 vCPU au repos) ; REC34 : stockage et coût de collecte (REQ-ECO03), puis
#   deploy/eco-check.mjs sur cette base, avec Node.
# Usage : deploy/load-check.sh [minutes de charge, 10] [minutes de repos, 30] [pause des clients en s, 1 ; actualisation nominale : 15]
# Lab habituel descendu sans -v (mêmes ports et sous-réseaux, données gardées), images construites (compose --profile app
# build). Projet supprimé à la fin, volumes compris ; relevés gardés dans le dossier affiché.
set -euo pipefail
cd "$(dirname "$0")/.."
load=${1:-10} rest=${2:-30} period=${3:-1} warmup=2
compose() { MSYS_NO_PATHCONV=1 docker compose -p homeops-load -f deploy/compose.lab.yaml -f deploy/compose.load.yaml --profile app "$@"; }
if [ -n "$(docker network ls -q --filter label=com.docker.compose.project=homeops-lab)" ]; then
    echo "lab habituel présent, à descendre sans -v (données gardées) : docker compose -p homeops-lab down" >&2; exit 1
fi
base=https://localhost:8443
out=$(mktemp -d)
password=$(head -c 24 /dev/urandom | base64 | tr -d '/+=')
admin1=$out/admin1.jar admin2=$out/admin2.jar kiosk=$out/kiosk.jar
trap 'kill $(jobs -p) 2> /dev/null || true; compose down -v --remove-orphans > /dev/null 2>&1; echo "relevés : $out"' EXIT

web() { curl -sk --compressed --max-time 10 -b "$1" -c "$1" "${@:2}"; } # session (fichier de cookies), puis options de curl
token() { web "$1" "$base$2" | sed -n '/__RequestVerificationToken/{s/.*value="\([^"]*\)".*/\1/p;q}'; }
send() { # session, page du formulaire, adresse d'envoi, format de sortie (code HTTP si vide), puis champs
    local format='%{http_code}'; [ -z "$4" ] || format=$4
    web "$1" -o /dev/null -w "$format" --data-urlencode "__RequestVerificationToken=$(token "$1" "$2")" "${@:5}" "$base$3"
}
sql() { compose exec -T db psql -U postgres -d homeops -v ON_ERROR_STOP=1 -tA "$@"; }
check() { if [ "$2" = "$3" ]; then echo "ok     $1"; else echo "ÉCHEC  $1 : attendu $3, obtenu $2"; exit 1; fi; }
pm1() { curl -sf --max-time 5 -X PUT -H 'Content-Type: application/json' -d "$1" http://127.0.0.1:58081/lab/state; }
utc() { date -u +%Y-%m-%dT%H:%M:%SZ; }
# Centiles d'une série lue sur l'entrée : effectif, médiane, p95 et maximum.
centiles() { sort -n | awk '{v[NR] = $1} END { if (!NR) { print "0 - - -"; exit }
    i = int(NR * .95); if (i < NR * .95) i++; printf "%d %s %s %s\n", NR, v[int((NR + 1) / 2)], v[i], v[NR] }'; }

compose up -d --wait
echo "info   moteur : $(docker info --format '{{.ServerVersion}}, {{.NCPU}} processeurs, {{.MemTotal}} octets, {{.OperatingSystem}}')"
echo "info   processeur : $(compose exec -T db sh -c "grep -m1 'model name' /proc/cpuinfo | cut -d: -f2" | sed 's/^ *//')"
echo "info   PostgreSQL $(sql -c 'SHOW server_version'), commit $(git rev-parse --short HEAD), profil : processeurs $(docker inspect -f \
    '{{.HostConfig.CpusetCpus}}' "$(compose ps -q web)") pour db, web, worker, connector, proxy"

# Initialisation, deux sessions administrateur, réglages et prise simulée enregistrée, comme le smoke test.
check "initialisation" "$(send "$admin1" /setup /setup '' --data-urlencode "Secret@deploy/secrets/bootstrap_secret" \
    --data-urlencode "Login=Admin" --data-urlencode "Password=$password" --data-urlencode "Confirmation=$password")" 201
for jar in "$admin1" "$admin2"; do
    check "connexion" "$(send "$jar" /auth/login /auth/login '' --data-urlencode "Login=Admin" --data-urlencode "Password=$password")" 302
done
version=$(web "$admin1" "$base/settings" | sed -n 's/.*name="Version" value="\([0-9]*\)".*/\1/p' | head -1)
check "réglages" "$(send "$admin1" /settings /settings '' --data-urlencode "NotificationEmail=admin@lab.homeops.test" \
    --data-urlencode "Timezone=Europe/Paris" --data-urlencode "DefaultIntervalSeconds=60" --data-urlencode "DefaultTimeoutSeconds=5" \
    --data-urlencode "DefaultFailThreshold=3" --data-urlencode "DefaultSuccessThreshold=2" --data-urlencode "TlsWarningDays=30" \
    --data-urlencode "Version=$version")" 302
plug_password=$(head -c 18 /dev/urandom | base64 | tr -d '/+=')
pm1 "{\"password\":\"$plug_password\",\"power\":120,\"total\":100000}" # compteur assez haut pour 30 jours de relevés antérieurs
energy() { send "$admin1" /settings "/settings/energy$1" '' --data-urlencode "Energy.Revision=0" --data-urlencode "Energy.Enabled=true" \
    --data-urlencode "Energy.Address=172.30.90.20" --data-urlencode "Energy.Password=$plug_password" --data-urlencode "Energy.Tariff=0,25" \
    --data-urlencode "Energy.MaxPowerW=3680"; }
check "énergie : prise testée" "$(energy /test)" 200
check "énergie : prise enregistrée" "$(energy '')" 302
check "kiosque activé" "$(send "$kiosk" /kiosk/activate /kiosk/activate '' --data-urlencode "KioskSecret@deploy/secrets/kiosk_secret")" 302

# 20 services, 3 sondes chacun, à 60 s et 5 s de délai, sur la prise simulée : TCP, HTTP de 10 à 200 ms, HTTP de 250 ms à
# 4,5 s ; les deux dernières dépassent le délai (6 s) et ouvrent un incident.
t0=$(sql -c 'SELECT now()')
probe() { # service, nom, type, cible, puis champs du formulaire
    local code; code=$(send "$admin1" "/services/$1/probes/new" "/services/$1/probes" '' --data-urlencode "Name=$2" --data-urlencode "Type=$3" \
        --data-urlencode "Target=$4" --data-urlencode "IntervalSeconds=60" --data-urlencode "TimeoutSeconds=5" "${@:5}")
    [ "$code" = 302 ] || { echo "ÉCHEC  sonde $2 : $code"; exit 1; }
}
for i in $(seq 20); do
    service=$(send "$admin1" /services/new /services '%{redirect_url}' --data-urlencode "Name=Service $i" \
        --data-urlencode "Address=http://172.30.90.20" | sed 's#.*/##')
    slow=$(( i <= 18 ? i * 250 : 6000 ))
    probe "$service" "TCP $i" Tcp 172.30.90.20 --data-urlencode "Port=80"
    probe "$service" "HTTP $i rapide" Http "http://172.30.90.20/delay/$(( i * 10 ))" --data-urlencode "ExpectedStatus=200"
    probe "$service" "HTTP $i lente" Http "http://172.30.90.20/delay/$slow" --data-urlencode "ExpectedStatus=200"
done
check "60 sondes actives" "$(sql -c 'SELECT count(*) FROM probe WHERE retired_at IS NULL')" 60
for _ in $(seq 120); do [ "$(sql -c "SELECT count(*) FROM energy_reading WHERE quality = 'VALID'")" -gt 0 ] && break; sleep 1; done
check "énergie : premier relevé" "$(sql -c "SELECT count(*) > 0 FROM energy_reading WHERE quality = 'VALID'")" t

# 30 jours avant la création des sondes : un résultat par minute et par sonde, à la latence de sa cible (plafonnée à 4 s), une
# panne de 10 min par semaine et par sonde (délai dépassé) avec son incident résolu et ses deux courriels envoyés, trois
# connexions par jour, un relevé d'énergie par minute à 120 W (2 Wh) et ses intervalles, dans l'époque du premier relevé réel.
sql -v t0="$t0" > /dev/null <<'SQL'
BEGIN;
CREATE TEMP TABLE seed_probe AS
SELECT p.id, p.revision, p.target, p.port, p.type, s.mode_revision, p.timeout_seconds * 1000 AS timeout_ms,
       row_number() OVER (ORDER BY p.id) AS k, least(coalesce(substring(p.target FROM '/delay/([0-9]+)')::int, 0), 4000) AS delay_ms
FROM probe p JOIN service s ON s.id = p.service_id;
CREATE TEMP TABLE seed_outage AS
SELECT gen_random_uuid() AS incident_id, p.id AS probe_id, p.revision, p.target || coalesce(':' || p.port, '') AS target, p.type, :'t0'::timestamptz - interval '1 day'
       - make_interval(days => (7 * w + p.k % 7)::int, mins => (p.k * 37 % 1440)::int) AS started_at
FROM seed_probe p, generate_series(0, 3) w;
INSERT INTO probe_result (id, execution_id, probe_id, probe_revision, mode_revision, started_at, observed_at, duration_ms, outcome, error_code, http_status)
SELECT gen_random_uuid(), gen_random_uuid(), id, revision, mode_revision, t, t + duration_ms * interval '1 millisecond', duration_ms,
       CASE WHEN down THEN 'FAIL' ELSE 'PASS' END, CASE WHEN down THEN 'TIMEOUT' END,
       CASE WHEN type = 'HTTP' AND NOT down THEN 200 END
FROM (SELECT p.id, p.revision, p.mode_revision, p.type, t, o.incident_id IS NOT NULL AS down,
             CASE WHEN o.incident_id IS NOT NULL THEN p.timeout_ms WHEN p.type = 'TCP' THEN 1 + (random() * 3)::int
                  ELSE p.delay_ms + 2 + (random() * 20)::int END AS duration_ms
      FROM seed_probe p
      CROSS JOIN generate_series(:'t0'::timestamptz - interval '30 days', :'t0'::timestamptz - interval '1 minute', interval '1 minute') t
      LEFT JOIN seed_outage o ON o.probe_id = p.id AND t >= o.started_at AND t < o.started_at + interval '10 minutes'
      ORDER BY t, p.id) x;
INSERT INTO incident (id, probe_id, probe_revision, target_snapshot, type_snapshot, status, first_failure_at, opened_at, resolved_at)
SELECT incident_id, probe_id, revision, target, type, 'RESOLVED', started_at,
       started_at + interval '2 minutes', started_at + interval '11 minutes'
FROM seed_outage o;
INSERT INTO notification_outbox (id, event_key, recipient, type, incident_id, state, attempts, message_id, created_at)
SELECT gen_random_uuid(), e.kind || ':' || o.incident_id, 'admin@lab.homeops.test', e.type, o.incident_id, 'SENT', 1,
       '<' || gen_random_uuid() || '@lab.homeops.test>', o.started_at + e.after
FROM seed_outage o CROSS JOIN (VALUES ('incident-opened', 'INCIDENT_OPENED', interval '2 minutes'),
                                      ('incident-resolved', 'INCIDENT_RESOLVED', interval '11 minutes')) e(kind, type, after);
INSERT INTO audit_event (id, occurred_at, actor_type, actor_id, action, outcome)
SELECT gen_random_uuid(), :'t0'::timestamptz - make_interval(days => d, hours => h), 'ADMIN', NULL, 'auth.login', 'SUCCESS'
FROM generate_series(1, 30) d, (VALUES (8), (13), (19)) v(h);
CREATE TEMP TABLE seed_first AS SELECT * FROM energy_reading WHERE quality = 'VALID' ORDER BY observed_at LIMIT 1;
INSERT INTO energy_reading (id, source_id, epoch_id, observed_at, power_w, total_wh, quality)
SELECT gen_random_uuid(), source_id, epoch_id, observed_at - n * interval '1 minute', 120, total_wh - 2 * n, 'VALID'
FROM seed_first, generate_series(1, 43199) n;
UPDATE energy_epoch SET started_at = (SELECT observed_at - interval '43199 minutes' FROM seed_first)
WHERE id = (SELECT epoch_id FROM seed_first);
INSERT INTO energy_interval (id, source_id, epoch_id, start_reading_id, end_reading_id, start_at, end_at, delta_wh, quality, is_continuous)
SELECT gen_random_uuid(), source_id, epoch_id, id, next_id, observed_at, next_at, next_total - total_wh, 'VALID', true
FROM (SELECT r.*, lead(id) OVER w AS next_id, lead(observed_at) OVER w AS next_at, lead(total_wh) OVER w AS next_total
      FROM energy_reading r WHERE epoch_id = (SELECT epoch_id FROM seed_first) AND quality = 'VALID' WINDOW w AS (ORDER BY observed_at)) x
WHERE next_id IS NOT NULL AND observed_at < (SELECT observed_at FROM seed_first);
COMMIT;
ANALYZE;
SQL
echo "info   base : $(sql -c "SELECT pg_size_pretty(pg_database_size('homeops'))") ; $(sql -c "SELECT string_agg(t || ' ' || n, ', ') FROM (
    SELECT 'résultats' t, count(*) n FROM probe_result UNION ALL SELECT 'incidents', count(*) FROM incident
    UNION ALL SELECT 'courriels', count(*) FROM notification_outbox UNION ALL SELECT 'audit', count(*) FROM audit_event
    UNION ALL SELECT 'relevés', count(*) FROM energy_reading UNION ALL SELECT 'intervalles', count(*) FROM energy_interval) c")"

# Relevés : chaque client enchaîne une requête et une pause ; docker stats des conteneurs du profil toutes les 10 s environ.
ids=$(compose ps -q db web worker connector proxy)
client() { while [ "$(date +%s)" -lt "$1" ]; do
    echo "$(date +%s) $(web "$2" -o /dev/null -w '%{http_code} %{time_appconnect} %{time_total}' "$base$3")" >> "$4"; sleep "$period"; done; }
stats() { local n=0; while [ "$(date +%s)" -lt "$1" ]; do n=$((n + 1))
    docker stats --no-stream --format '{{.Name}} {{.CPUPerc}} {{.MemUsage}}' $ids | sed "s/^/$n /" >> "$2" || true; sleep 8; done; }
# Coût de collecte, en octets cumulés : reçus et émis par le worker sur le réseau des cibles (172.30.90.0/24), puis journaux, sans
# ceux du Web, plus bavard ici qu'en service (compose.load.yaml).
collect() {
    MSYS_NO_PATHCONV=1 compose exec -T worker bash -c 'i=$(awk "\$2 == \"005A1EAC\" {print \$1}" /proc/net/route)
        awk -v i="$i:" "\$1 == i {print \$2, \$10}" /proc/net/dev' | tr -d '\n'
    echo " $(for s in db worker connector proxy; do docker logs "$(compose ps -q $s)" 2>&1; done | wc -c)"
}
from=$(utc); end=$(( $(date +%s) + (warmup + load) * 60 ))
echo "info   charge : $warmup min d'échauffement puis $load min, deux administrateurs et un kiosque avec une pause de $period s"
client "$end" "$admin1" /summary "$out/admin1.txt" & client "$end" "$admin2" /summary "$out/admin2.txt" &
client "$end" "$kiosk" /kiosk/summary "$out/kiosk.txt" &
sleep $(( warmup * 60 )); measured=$(utc) since=$(date +%s)
stats "$end" "$out/charge.txt"; wait; loaded=$(utc)
echo "info   repos : $rest min, collecte seule"
collected=$(collect)
stats $(( $(date +%s) + rest * 60 )) "$out/repos.txt"; rested=$(utc)
collected="$collected $(collect)"

# Durées côté serveur (journal du Web) et côté client (à travers le proxy), pendant la charge, échauffement exclu.
docker logs --since "$measured" --until "$loaded" "$(compose ps -q web)" > "$out/web.log" 2>&1
server() { sed -n "s#.*Request finished HTTP/[0-9.]* GET [^ ]*$1 - 200 .* \([0-9.]*\)ms\$#\1#p" "$out/web.log"; }
read -r n p50 p95 max <<< "$(server /summary | centiles)"
errors=$(grep -c "Request finished HTTP/[0-9.]* GET [^ ]*/summary - [^2]" "$out/web.log" || true)
read -r an ap50 ap95 amax <<< "$(server '[^k]/summary' | centiles)"
read -r kn kp50 kp95 kmax <<< "$(server /kiosk/summary | centiles)"
echo "mesure synthèse côté serveur (ms) : administrateur n=$an médiane $ap50 p95 $ap95 max $amax ; kiosque n=$kn médiane $kp50 p95 $kp95 max $kmax ; réponses en erreur $errors"
# Côté client : requête sur la connexion TLS établie (curl en ouvre une par requête, un navigateur la garde).
read -r cn cp50 cp95 cmax <<< "$(cat "$out"/admin*.txt "$out/kiosk.txt" | awk -v t="$since" '$1 >= t && $2 == 200 {print ($4 - $3) * 1000}' | centiles)"
others=$(cat "$out"/admin*.txt "$out/kiosk.txt" | awk -v t="$since" '$1 >= t && $2 != 200' | wc -l)
echo "mesure synthèse côté client, proxy compris, TLS établi (ms) : n=$cn médiane $cp50 p95 $cp95 max $cmax ; autres réponses $others"
delay() { sql -c "WITH r AS (SELECT r.started_at, extract(epoch FROM r.started_at - lag(r.observed_at) OVER w) - p.interval_seconds AS late
        FROM probe_result r JOIN probe p ON p.id = r.probe_id WHERE r.started_at >= '$t0' WINDOW w AS (PARTITION BY r.probe_id ORDER BY r.started_at))
    SELECT concat_ws(' ', count(*), coalesce(round(percentile_cont(.5) WITHIN GROUP (ORDER BY late::float8)::numeric, 2)::text, '-'),
        coalesce(round(percentile_cont(.95) WITHIN GROUP (ORDER BY late::float8)::numeric, 2)::text, '-'),
        coalesce(round(max(late), 2)::text, '-'), count(*) FILTER (WHERE late > 5)) FROM r WHERE late IS NOT NULL AND started_at BETWEEN '$1' AND '$2'"; }
read -r dn dp50 dp95 dmax dlate <<< "$(delay "$measured" "$loaded")"
echo "mesure retard de lancement, charge (s) : n=$dn médiane $dp50 p95 $dp95 max $dmax, au-delà de 5 s : $dlate"
read -r rn rp50 rp95 rmax rlate <<< "$(delay "$loaded" "$rested")"
echo "mesure retard de lancement, repos (s) : n=$rn médiane $rp50 p95 $rp95 max $rmax, au-delà de 5 s : $rlate"
# Latences contrôlées tenues : sous 5 s, PASS à la latence demandée (médiane dans [délai − 10 ms, délai + 1 s[, horloges distinctes) ; au-delà, délai
# dépassé ; TCP en PASS. Sonde muette : aucune observation depuis intervalle + délai + 5 s (contrôle bloqué).
off=$(sql -c "SELECT count(*) FROM (SELECT p.type, substring(p.target FROM '/delay/([0-9]+)')::int AS ms,
        bool_and(r.outcome = 'PASS') AS pass, bool_and(coalesce(r.error_code = 'TIMEOUT', false)) AS timeout,
        percentile_cont(.5) WITHIN GROUP (ORDER BY r.duration_ms) AS med
    FROM probe p JOIN probe_result r ON r.probe_id = p.id AND r.started_at >= '$measured'
    WHERE p.retired_at IS NULL GROUP BY p.id) x
    WHERE NOT CASE WHEN type = 'TCP' THEN pass WHEN ms < 5000 THEN pass AND med >= ms - 10 AND med < ms + 1000 ELSE timeout END")
mute=$(sql -c "SELECT count(*) FROM probe p WHERE p.retired_at IS NULL AND coalesce((SELECT max(observed_at) FROM probe_result r
    WHERE r.probe_id = p.id AND r.started_at >= '$t0'), '$t0') < now() - make_interval(secs => p.interval_seconds + p.timeout_seconds + 5)")
echo "mesure sondes hors de leur latence contrôlée : $off ; sondes muettes à la fin : $mute"
# Ressources : processeur en % d'un processeur logique (200 % = les 2 vCPU), mémoire en Mio ; somme de web, worker, connector et db.
resources() { awk '{ cpu = $3; sub("%", "", cpu); mem = $4; unit = mem; gsub("[0-9.]", "", unit); sub("[A-Za-z]+$", "", mem)
        f = unit == "GiB" ? 1024 : unit == "MiB" ? 1 : unit == "KiB" ? 1 / 1024 : 1 / 1048576
        svc = $2; sub("^homeops-load-", "", svc); sub("-[0-9]+$", "", svc)
        if (svc != "proxy") { c[$1] += cpu; m[$1] += mem * f } else { pc += cpu; pn++ } }
    END { for (s in c) { n++; ct += c[s]; mt += m[s]; if (m[s] > mm) mm = m[s] }
        printf "%d %.1f %.0f %.0f %.1f\n", n, ct / n, mt / n, mm, pc / pn }' "$1"; }
read -r ln lcpu lmem lmax lproxy <<< "$(resources "$out/charge.txt")"
echo "mesure ressources, charge : n=$ln processeur moyen ${lcpu} % (proxy ${lproxy} %), mémoire moyenne $lmem Mio, maximum $lmax Mio"
read -r sn scpu smem smax sproxy <<< "$(resources "$out/repos.txt")"
echo "mesure ressources, repos : n=$sn processeur moyen ${scpu} % (proxy ${sproxy} %), mémoire moyenne $smem Mio, maximum $smax Mio"
echo "mesure base après l'essai : $(sql -c "SELECT pg_size_pretty(pg_database_size('homeops'))")"

echo "mesure stockage : $(sql -c "SELECT string_agg(relname || ' ' || pg_size_pretty(pg_total_relation_size(relid)) || CASE WHEN n_live_tup > 0
    THEN ' (' || pg_total_relation_size(relid) / n_live_tup || ' octets/ligne)' ELSE '' END, ', ' ORDER BY pg_total_relation_size(relid) DESC)
    FROM pg_stat_user_tables WHERE pg_total_relation_size(relid) > 1048576")"
failed=0
awk -v m="$rest" 'NF != 6 { print "ÉCHEC  collecte : relevé illisible"; exit 1 } { printf "mesure collecte, repos : %.1f Kio/min reçus, %.1f Kio/min émis par le worker sur le réseau des cibles ; journaux, Web exclu, %.1f Kio/min\n",
    ($4 - $1) / 1024 / m, ($5 - $2) / 1024 / m, ($6 - $3) / 1024 / m }' <<< "$collected" || failed=1

verdict() { if awk "BEGIN { exit !($2) }"; then echo "ok     $1"; else echo "ÉCHEC  $1"; failed=1; fi; }
verdict "REQ-PERF01 synthèse p95 côté serveur < 500 ms, sans erreur : $p95 ms (n=$n, erreurs $errors + $others)" \
    "$n > 0 && $p95 < 500 && $errors + $others == 0"
verdict "REQ-PERF02 retard p95 de lancement < 5 s : charge $dp95 s, repos $rp95 s ; latences tenues, aucune sonde muette" \
    "$dn > 0 && $rn > 0 && $dp95 < 5 && $rp95 < 5 && $off == 0 && $mute == 0"
verdict "REQ-PERF04 mémoire < 2048 Mio : maximum $lmax Mio en charge, $smax Mio au repos" "$sn > 0 && $lmax < 2048 && $smax < 2048"
verdict "REQ-PERF04 processeur moyen au repos < 25 % des 2 vCPU : $(awk "BEGIN { printf \"%.1f\", $scpu / 2 }") %" "$scpu / 2 < 25"
if command -v node > /dev/null; then HOMEOPS_PASSWORD=$password node deploy/eco-check.mjs || failed=1
else echo "ÉCHEC  REC34 : Node absent, contrôle non joué"; failed=1; fi
exit $failed
