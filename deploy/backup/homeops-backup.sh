#!/usr/bin/env bash
# Sauvegarde et restauration HomeOps (spec §19.2, REQ-B04), avec le compte propriétaire du schéma.
#   backup             archive chiffrée pour la clé publique /run/secrets/backup_recipient : base (pg_dump),
#                      clés Data Protection, copie du journal du connecteur prise après la base, et manifeste ;
#                      7 générations conservées dans /backups.
#   restore <archive>  déchiffre avec la clé privée montée sur /identity ; en une transaction, restaure la base,
#                      révoque les sessions, pose le mode de récupération (ni commande ni courriel jusqu'à sa levée par
#                      end-recovery, REQ-OPS04) et trace l'opération ; puis restaure les clés. Sur une base neuve ; refusée,
#                      avant toute écriture, si le Web ou le worker est connecté ou si l'archive est antérieure à 0.3.0.
#   restore-journal <archive>
#                      perte de l'hôte piloté : pose le journal du connecteur de l'archive, connecteur arrêté ; refusée si un
#                      journal existe, qui fait toujours foi (ARB-R70).
set -euo pipefail
PGPASSWORD=$(cat /run/secrets/db_migrator_password)
export PGPASSWORD
keys=/data/keys
journal=/data/connector
connector_uid=1654 # APP_UID de l'image du connecteur
work=$(mktemp -d)
tmp=
trap 'rm -rf "$work" ${tmp:+"$tmp"}' EXIT

case "${1:-}" in
backup)
    stamp=$(date -u +%Y%m%dT%H%M%SZ)
    schema=$(psql -tAc 'SELECT max(migration_id) FROM migrations."__EFMigrationsHistory"')
    server=$(psql -tAc 'SHOW server_version')
    pg_dump --format=custom --file="$work/homeops.dump"
    cp -a "$keys" "$work/keys"
    # Journal pris après la base, une fois passé le délai au-delà duquel une intervention de la base ne peut plus être reçue
    # (3 min, ARB-R21) : il connaît alors toute opération reçue pour une intervention de l'archive (ARB-R70).
    wait=$(psql -tAc "SELECT coalesce(ceil(greatest(0, extract(epoch FROM max(requested_at) + interval '3 minutes' - now()))), 0)
        FROM intervention")
    if [ "$wait" != 0 ]; then
        echo "Intervention récente : journal du connecteur pris dans $wait s."
        sleep "$wait"
    fi
    files=(manifest homeops.dump keys)
    connector=absent
    if [ -f "$journal/journal.db" ] && [ ! -f "$journal/journal-copy.db" ]; then
        echo "Journal du connecteur sans copie : connecteur à mettre à jour ou en échec, sauvegarde abandonnée." >&2
        exit 1
    fi
    if [ -f "$journal/journal-copy.db" ]; then
        cp "$journal/journal-copy.db" "$work/connector-journal.db"
        files+=(connector-journal.db)
        connector=present
    fi
    printf 'created_at=%s\nschema_version=%s\npostgres=%s\nconnector_journal=%s\n%s\n' "$stamp" "$schema" "$server" \
        "$connector" "$(pg_dump --version)" > "$work/manifest"
    tmp="/backups/.homeops-$stamp.tmp"
    tar -C "$work" -cf - "${files[@]}" | age -R /run/secrets/backup_recipient -o "$tmp"
    mv "$tmp" "/backups/homeops-$stamp.tar.age"
    tmp=
    ls -1r /backups/homeops-*.tar.age | tail -n +8 | xargs -r rm --
    echo "Sauvegarde : homeops-$stamp.tar.age"
    ;;
restore)
    archive=$(basename "${2:?archive à restaurer}")
    # Un worker encore actif pourrait envoyer, avant de lire le mode de récupération, ce que la base restaurée met en attente.
    if [ "$(psql -tAc "SELECT count(*) FROM pg_stat_activity WHERE usename = 'homeops_app'")" != 0 ]; then
        echo "Web ou worker encore connecté à la base : les arrêter avant de restaurer." >&2
        exit 1
    fi
    age -d -i /identity "/backups/$archive" | tar -C "$work" -xf -
    cat "$work/manifest"
    pg_restore --schema-only --file="$work/schema.sql" "$work/homeops.dump"
    if ! grep -q 'recovery_since' "$work/schema.sql"; then
        echo "Archive antérieure à la version 0.3.0, sans mode de récupération : restauration refusée." >&2
        exit 1
    fi
    # Le schéma migrations appartient au déploiement (init-roles.sh) : seul son contenu est restauré.
    pg_restore --list "$work/homeops.dump" | grep -v ' SCHEMA - migrations ' > "$work/toc"
    pg_restore --clean --if-exists --use-list="$work/toc" --file="$work/restore.sql" "$work/homeops.dump"
    # Script de restauration et suites dans la même transaction : jamais de base restaurée hors mode de récupération.
    psql -v ON_ERROR_STOP=1 -v archive="$archive" --single-transaction -q -f "$work/restore.sql" -f - <<'SQL'
RESET search_path; -- vidé par le script de pg_restore
UPDATE auth_session SET revoked_at = now() WHERE revoked_at IS NULL;
UPDATE instance_settings SET recovery_since = now();
INSERT INTO audit_event (id, occurred_at, actor_type, action, outcome, correlation_id)
VALUES (gen_random_uuid(), now(), 'OPERATOR', 'backup.restore', 'SUCCESS', :'archive');
SQL
    find "$keys" -mindepth 1 -delete
    cp -a "$work/keys/." "$keys/"
    echo "Restauration terminée : sessions révoquées, mode de récupération posé. Journal du connecteur perdu aussi : restore-journal"
    echo "avant tout démarrage du connecteur. Relancer la pile, vérifier, puis rapprocher"
    echo "et lever le mode : docker compose run --rm --no-deps worker end-recovery (guide d'exploitation, Restaurer)."
    ;;
restore-journal)
    archive=$(basename "${2:?archive dont restaurer le journal du connecteur}")
    if compgen -G "$journal/journal.db*" > /dev/null; then
        echo "Journal du connecteur présent : il fait foi, restauration refusée." >&2
        exit 1
    fi
    age -d -i /identity "/backups/$archive" | tar -C "$work" -xf -
    if [ ! -f "$work/connector-journal.db" ]; then
        echo "Archive sans journal du connecteur : rien n'est restauré." >&2
        exit 1
    fi
    cat "$work/manifest"
    install -o "$connector_uid" -g "$connector_uid" -m 0600 "$work/connector-journal.db" "$journal/journal.db"
    chown "$connector_uid:$connector_uid" "$journal"
    echo "Journal du connecteur restauré. Démarrer le connecteur, puis rapprocher : docker compose run --rm --no-deps worker"
    echo "end-recovery (guide d'exploitation, Restaurer)."
    ;;
*)
    echo "usage : homeops-backup backup | restore <archive> | restore-journal <archive>" >&2
    exit 2
    ;;
esac
