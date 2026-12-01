#!/bin/sh
# Comptes distincts (REQ-B03) : homeops_migrator possède le schéma, homeops_app ne manipule que les données
# et lit sans pouvoir l'écrire l'historique des migrations (schéma migrations).
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
     -v migrator_pw="$(cat /run/secrets/db_migrator_password)" \
     -v app_pw="$(cat /run/secrets/db_app_password)" <<'SQL'
CREATE ROLE homeops_migrator LOGIN PASSWORD :'migrator_pw';
CREATE ROLE homeops_app LOGIN PASSWORD :'app_pw';
GRANT USAGE, CREATE ON SCHEMA public TO homeops_migrator;
GRANT USAGE ON SCHEMA public TO homeops_app;
ALTER DEFAULT PRIVILEGES FOR ROLE homeops_migrator IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO homeops_app;
CREATE SCHEMA migrations AUTHORIZATION homeops_migrator;
GRANT USAGE ON SCHEMA migrations TO homeops_app;
ALTER DEFAULT PRIVILEGES FOR ROLE homeops_migrator IN SCHEMA migrations
    GRANT SELECT ON TABLES TO homeops_app;
SQL
