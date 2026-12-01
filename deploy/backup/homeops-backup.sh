#!/usr/bin/env bash
# Sauvegarde et restauration HomeOps (spec §19.2, REQ-B04), avec le compte propriétaire du schéma.
#   backup             archive chiffrée pour la clé publique /run/secrets/backup_recipient : base (pg_dump),
#                      clés Data Protection et manifeste ; 7 générations conservées dans /backups.
#   restore <archive>  déchiffre avec la clé privée montée sur /identity, restaure base et clés en une transaction,
#                      révoque les sessions et trace l'opération. Sur une base neuve, Web et worker arrêtés.
# Le journal du connecteur s'ajoutera au lot L3.
set -euo pipefail
PGPASSWORD=$(cat /run/secrets/db_migrator_password)
export PGPASSWORD
keys=/data/keys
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
    printf 'created_at=%s\nschema_version=%s\npostgres=%s\n%s\n' "$stamp" "$schema" "$server" "$(pg_dump --version)" \
        > "$work/manifest"
    tmp="/backups/.homeops-$stamp.tmp"
    tar -C "$work" -cf - manifest homeops.dump keys | age -R /run/secrets/backup_recipient -o "$tmp"
    mv "$tmp" "/backups/homeops-$stamp.tar.age"
    tmp=
    ls -1r /backups/homeops-*.tar.age | tail -n +8 | xargs -r rm --
    echo "Sauvegarde : homeops-$stamp.tar.age"
    ;;
restore)
    archive=$(basename "${2:?archive à restaurer}")
    age -d -i /identity "/backups/$archive" | tar -C "$work" -xf -
    cat "$work/manifest"
    # Le schéma migrations appartient au déploiement (init-roles.sh) : seul son contenu est restauré.
    pg_restore --list "$work/homeops.dump" | grep -v ' SCHEMA - migrations ' > "$work/toc"
    pg_restore --clean --if-exists --single-transaction --use-list="$work/toc" --dbname="$PGDATABASE" "$work/homeops.dump"
    find "$keys" -mindepth 1 -delete
    cp -a "$work/keys/." "$keys/"
    psql -v ON_ERROR_STOP=1 -v archive="$archive" --single-transaction -q <<'SQL'
UPDATE auth_session SET revoked_at = now() WHERE revoked_at IS NULL;
INSERT INTO audit_event (id, occurred_at, actor_type, action, outcome, correlation_id)
VALUES (gen_random_uuid(), now(), 'OPERATOR', 'backup.restore', 'SUCCESS', :'archive');
SQL
    echo "Restauration terminée : sessions révoquées, relancer migrate, web et worker."
    ;;
*)
    echo "usage : homeops-backup backup | restore <archive>" >&2
    exit 2
    ;;
esac
