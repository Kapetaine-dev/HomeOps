#!/usr/bin/env bash
# Sauvegarde et restauration HomeOps (spec §19.2, REQ-B04), avec le compte propriétaire du schéma.
#   backup             archive chiffrée pour la clé publique /run/secrets/backup_recipient : base (pg_dump),
#                      clés Data Protection et manifeste ; 7 générations conservées dans /backups.
#   restore <archive>  déchiffre avec la clé privée montée sur /identity, restaure base et clés,
#                      révoque les sessions et trace l'opération. Web et worker doivent être arrêtés.
# Le journal du connecteur s'ajoutera au lot L3.
set -euo pipefail
export PGPASSWORD="$(cat /run/secrets/db_migrator_password)"
keys=/data/keys
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

case "${1:-}" in
backup)
    stamp=$(date -u +%Y%m%dT%H%M%SZ)
    pg_dump --format=custom --file="$work/homeops.dump"
    cp -a "$keys" "$work/keys"
    cat > "$work/manifest" <<EOF
created_at=$stamp
schema_version=$(psql -tAc 'SELECT max(migration_id) FROM migrations."__EFMigrationsHistory"')
postgres=$(psql -tAc 'SHOW server_version')
$(pg_dump --version)
EOF
    tar -C "$work" -cf - manifest homeops.dump keys | age -R /run/secrets/backup_recipient -o "/backups/.homeops-$stamp.tmp"
    mv "/backups/.homeops-$stamp.tmp" "/backups/homeops-$stamp.tar.age"
    ls -1t /backups/homeops-*.tar.age | tail -n +8 | xargs -r rm --
    echo "Sauvegarde : homeops-$stamp.tar.age"
    ;;
restore)
    age -d -i /identity "/backups/$(basename "${2:?archive à restaurer}")" | tar -C "$work" -xf -
    cat "$work/manifest"
    # Le schéma migrations appartient au déploiement (init-roles.sh) : seul son contenu est restauré.
    pg_restore --list "$work/homeops.dump" | grep -v ' SCHEMA - migrations ' > "$work/toc"
    pg_restore --clean --if-exists --exit-on-error --use-list="$work/toc" --dbname="$PGDATABASE" "$work/homeops.dump"
    find "$keys" -mindepth 1 -delete
    cp -a "$work/keys/." "$keys/"
    psql -v ON_ERROR_STOP=1 --single-transaction -q <<'SQL'
UPDATE auth_session SET revoked_at = now() WHERE revoked_at IS NULL;
INSERT INTO audit_event (id, occurred_at, actor_type, action, outcome)
VALUES (gen_random_uuid(), now(), 'OPERATOR', 'backup.restore', 'SUCCESS');
SQL
    echo "Restauration terminée : sessions révoquées, relancer migrate, web et worker."
    ;;
*)
    echo "usage : homeops-backup backup | restore <archive>" >&2
    exit 2
    ;;
esac
