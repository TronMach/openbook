#!/bin/sh
# Runs once, when the db service starts with an empty volume (PostgreSQL's image runs what's in
# /docker-entrypoint-initdb.d then, and never again). It gives OpenBook a login of its own that owns its database and
# nothing else, so OpenBook doesn't sign in as the administrator (postgres), which could run programs on the server.
set -eu
psql -v ON_ERROR_STOP=1 -v app_password="${OPENBOOK_DB_PASSWORD:?OPENBOOK_DB_PASSWORD is not set}" --username "$POSTGRES_USER" --dbname postgres <<'SQL'
CREATE ROLE openbook LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'app_password';
CREATE DATABASE openbook OWNER openbook;
SQL
