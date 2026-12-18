#!/usr/bin/env bash
# Does what docs/admin/server.md tells someone running OpenBook with Docker to do, on a computer that can be thrown away
# (CI: .github/workflows/docker.yml): it starts and deletes Docker Compose projects and their volumes.
#
#   tools/test-docker-install.sh [<release tag to update from>]
#
# 1. Update: installs the release (the newest v* tag by default) as its guide said (from 0.23.0, passwords in .env;
#    before, written into docker-compose.yml), fills it with a year of demo books, then (from an older release) makes the
#    one-time move to .env and updates to the commit checked out here. The books must be the same afterwards, the audit trail unbroken and the password still
#    good.
# 2. Fresh install: with a .env only, sets up a company with the setup code from the log.
# 3. Backup and restore: pg_dump and the keys' tar file, both volumes deleted, a new server with new passwords, then the
#    restore. The same person must sign in and the books must agree.
# 4. Keys put back with docker compose cp: OpenBook must refuse to start and say so, and the fix it names must work.
set -euo pipefail

repo=$(git rev-parse --show-toplevel)
commit=$(git -C "$repo" rev-parse HEAD)
old=${1:-$(git -C "$repo" tag --list 'v*' --sort=-v:refname | head -n 1)}
work=${RUNNER_TEMP:-/tmp}/openbook-docker-test
check="python3 $repo/tools/docker-install-check.py"
address=http://localhost:8080
password='Install-check-passw0rd!'

step() { printf '\n== %s\n' "$*"; }
die() { printf 'FAILED: %s\n' "$*"; exit 1; }

# Waits for the compose project's openbook container to report healthy (migrations take a minute on a new database).
healthy() {
    local container i
    container=$(docker compose ps -q openbook)
    for i in $(seq 1 90); do
        [ "$(docker inspect -f '{{.State.Health.Status}}' "$container" 2>/dev/null)" = healthy ] && { echo "Healthy after $((i * 2)) seconds."; return 0; }
        sleep 2
    done
    docker compose logs --tail 80 openbook
    die "OpenBook didn't become healthy in three minutes."
}

counts() {
    docker compose exec -T db psql -U openbook -d openbook -tA -c "
        select 'entries', count(*)::text from \"JournalEntries\"
        union all select 'lines', count(*)::text from \"JournalLines\"
        union all select 'invoices', count(*)::text from \"Invoices\"
        union all select 'customers', count(*)::text from \"Customers\"
        union all select 'audit', count(*)::text from \"AuditRecords\"
        union all select 'users', count(*)::text from \"Users\"
        union all select 'net', coalesce(sum(\"AmountMinor\"), 0)::text from \"JournalLines\"
        union all select 'balances', md5(string_agg(a || ':' || s, ',' order by a))
            from (select \"AccountId\"::text a, sum(\"AmountMinor\")::text s from \"JournalLines\" group by \"AccountId\") b"
}

clean() {
    for dir in "$work"/*/; do
        [ -f "$dir/docker-compose.yml" ] && (cd "$dir" && docker compose down -v --remove-orphans >/dev/null 2>&1 || true)
    done
}
if docker volume ls -q | grep -q '^obtest-'; then die "Volumes of an earlier run are still there (docker volume ls | grep obtest-)."; fi
trap clean EXIT
rm -rf "$work"
mkdir -p "$work"

# ---------------------------------------------------------------------------------------------------------------------
step "1. Update from $old to $(git -C "$repo" log -1 --format='%h %s' "$commit")"
git clone -q "$repo" "$work/obtest-update"
cd "$work/obtest-update"
git checkout -q "$old"
# Releases from 0.23.0 take their passwords from .env (and make OpenBook a login of its own); older ones had sample
# passwords in docker-compose.yml, which their guide said to change in the file itself.
if grep -q 'OPENBOOK_DB_PASSWORD' docker-compose.yml; then
    env_compose=yes
    printf 'POSTGRES_PASSWORD=Old-admin-passw0rd\nOPENBOOK_DB_PASSWORD=Old-db-passw0rd\n' > .env
    chmod 600 .env
else
    env_compose=no
    sed -i 's/change-me/Old-db-passw0rd/g' docker-compose.yml
fi
# Releases up to v0.22.0 restored with the package advisory audit on, so they no longer build once a package they use
# has an advisory (warnings are errors). Owners met that on the update itself; here it only stands in the way.
grep -q 'NuGetAudit=false' Dockerfile || sed -i 's|^RUN dotnet restore \(.*\)$|RUN dotnet restore \1 -p:NuGetAudit=false|' Dockerfile
docker compose up -d --build --quiet-pull
healthy
docker compose run --rm --no-deps openbook make-demo --years 1 --invoices 40 --password "$password" >/dev/null
docker compose restart openbook >/dev/null
healthy
counts > "$work/before.txt"
cat "$work/before.txt"

# From an older release, the one-time move from server.md's Updates: passwords to .env, the shipped compose file back,
# then the usual update.
if [ "$env_compose" = no ]; then
    printf 'POSTGRES_PASSWORD=Old-db-passw0rd\nOPENBOOK_DB_PASSWORD=Old-db-passw0rd\n' > .env
    chmod 600 .env
fi
git checkout -q -- docker-compose.yml Dockerfile
git fetch -q "$repo" HEAD
git checkout -q "$commit"
[ -z "$(git status --porcelain --untracked-files=no)" ] || die "The update left changes in tracked files."
docker compose build --quiet
docker compose up -d
healthy
counts > "$work/after.txt"
diff "$work/before.txt" "$work/after.txt" || die "The books changed in the update."
echo "The books are the same."
docker compose run --rm --no-deps openbook verify-audit | tee "$work/verify.txt"
grep -q Unbroken "$work/verify.txt" || die "verify-audit didn't report an unbroken trail."
# The compose file before 0.23.0 signed OpenBook in as the database's superuser; Settings → System says so.
if [ "$env_compose" = no ]; then admin="full admin rights"; else admin="!full admin rights"; fi
$check login "$address" owner "$password" /accountant/check "The books agree" /settings/system "$admin"
sh "$repo/tools/check-page-scripts.sh" "$address" || die "The updated image doesn't serve its pages' scripts."
docker compose down -v >/dev/null

# ---------------------------------------------------------------------------------------------------------------------
step "2. Fresh install with a .env"
git clone -q "$repo" "$work/obtest-fresh"
cd "$work/obtest-fresh"
git checkout -q "$commit"
if docker compose config >/dev/null 2>"$work/config.txt"; then die "docker compose started without the passwords."; fi
grep -q 'Put POSTGRES_PASSWORD and OPENBOOK_DB_PASSWORD in a .env file' "$work/config.txt" || { cat "$work/config.txt"; die "docker compose didn't say which passwords go in .env."; }
printf 'POSTGRES_PASSWORD=%s\nOPENBOOK_DB_PASSWORD=%s\n' "$(openssl rand -hex 24)" "$(openssl rand -hex 24)" > .env
chmod 600 .env
# Built here, so the run tests this commit and not a released image of the same version.
docker compose build --quiet
docker compose up -d
healthy
[ "$(docker compose exec -T db psql -U postgres -tAc "select rolsuper from pg_roles where rolname = 'openbook'")" = f ] \
    || die "OpenBook's database login is a superuser."
code=$(docker compose logs openbook | grep -o 'setup code [A-Z0-9-]*' | tail -n 1 | cut -d' ' -f3)
[ -n "$code" ] || die "The log has no setup code."
sh "$repo/tools/check-page-scripts.sh" "$address" || die "The image doesn't serve its pages' scripts."
$check setup "$address" "$code" owner "$password"
$check login "$address" owner "$password" /settings/system "$(grep -o '<Version>[^<]*' "$repo/Directory.Build.props" | cut -d'>' -f2)" \
    /settings/system "!full admin rights"

# ---------------------------------------------------------------------------------------------------------------------
step "3. Back up, then restore on a new server"
mkdir -p backups
docker compose exec -T db pg_dump -U openbook -d openbook -Fc > backups/openbook.dump
docker compose exec -T openbook tar -C /data -cf - keys > backups/keys.tar
docker compose down -v >/dev/null
printf 'POSTGRES_PASSWORD=%s\nOPENBOOK_DB_PASSWORD=%s\n' "$(openssl rand -hex 24)" "$(openssl rand -hex 24)" > .env
docker compose up -d
healthy
docker compose stop openbook >/dev/null
docker compose exec -T db psql -q -U openbook -d openbook -v ON_ERROR_STOP=1 -c "DROP SCHEMA public CASCADE" -c "CREATE SCHEMA public" 2>/dev/null
docker compose exec -T db pg_restore -U openbook -d openbook --no-owner < backups/openbook.dump
docker compose run --rm --no-deps -T --entrypoint tar openbook -C /data -xf - < backups/keys.tar
docker compose start openbook >/dev/null
healthy
$check login "$address" owner "$password" /accountant/check "The books agree"

# ---------------------------------------------------------------------------------------------------------------------
step "4. A key put back with docker compose cp"
docker compose stop openbook >/dev/null
mkdir -p copied && tar -C copied -xf backups/keys.tar && chown -R "$(id -u):$(id -g)" copied && chmod 600 copied/keys/*.xml
docker compose cp copied/keys/. openbook:/data/keys
docker compose start openbook >/dev/null
# grep -c reads to the end: grep -q stops at the match, and under pipefail the logs command, cut off, fails the check.
refused() { docker compose logs openbook 2>&1 | grep -c "OpenBook can't read the key" >/dev/null; }
for i in $(seq 1 30); do
    refused && break
    sleep 2
done
refused || { docker compose logs --tail 40 openbook; die "OpenBook didn't refuse a key it can't read."; }
echo "OpenBook refused to start and said why."
docker compose run --rm --no-deps --user root --cap-add CHOWN --entrypoint chown openbook -R app:app /data/keys
docker compose restart openbook >/dev/null
healthy
$check login "$address" owner "$password"

step "All Docker install checks passed."
