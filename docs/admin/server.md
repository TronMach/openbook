# Running OpenBook Server

For whoever looks after the server. This page is about the Docker image with PostgreSQL, for several people working on the books from their own computers. (In an office with a Windows computer that stays on, [OpenBook Server for Windows](windows-server.md) is easier: an installer, no Docker, no database to look after. One person on one Windows computer can use [OpenBook Desktop](desktop.md) instead; a company can move from Desktop to Server later, see [Moving a desktop company in](#moving-a-desktop-company-in).)

## What you need

- A computer with Docker Engine and its Compose plugin (`docker compose version` answers v2 or later), and git. Each release comes with a ready-made image for 64-bit Intel and AMD processors (`ghcr.io/tronmach/openbook`, about 160 MB to download and 580 MB on disk). On other processors (ARM), or where the server can't reach GitHub's registry, Compose builds the image from the source instead, which wants about 2 GB of memory and 5 GB of disk.
- Docker set to start with the computer (`sudo systemctl enable docker` on most Linux systems). The compose file starts OpenBook and its database again whenever Docker starts, so after a power cut the server comes back by itself.

## Starting it

1. Get OpenBook at its newest release. The [Releases](https://github.com/TronMach/openbook/releases) page names it; use that version in place of `v1.2.0`:

   ```
   git clone https://github.com/TronMach/openbook.git
   cd openbook
   git checkout v1.2.0
   ```

2. Choose the two database passwords, in a file named `.env` beside `docker-compose.yml`. `POSTGRES_PASSWORD` is the database administrator's (`postgres`) and `OPENBOOK_DB_PASSWORD` OpenBook's own login (`openbook`). This makes both, long and random, readable by you alone:

   ```
   printf 'POSTGRES_PASSWORD=%s\nOPENBOOK_DB_PASSWORD=%s\n' "$(openssl rand -hex 24)" "$(openssl rand -hex 24)" > .env
   chmod 600 .env
   ```

   Leave `docker-compose.yml` itself as it is, so an update never clashes with your changes: settings of your own go in `docker-compose.override.yml` ([Your own settings](#your-own-settings)). Without a `.env`, `docker compose` says which password is missing. PostgreSQL keeps the passwords a database was first created with, so changing them in `.env` later changes nothing: change them in the database too, `docker compose exec db psql -U openbook -c "ALTER USER openbook PASSWORD 'the new password'"`.
3. `docker compose up -d` downloads OpenBook's image for this release (or builds it, several minutes, where there isn't one for this computer) and starts PostgreSQL and OpenBook. The first start creates the database tables, which takes a minute or two: wait until `docker compose ps` shows `openbook` as `healthy`.
4. Get the setup code: `docker compose logs openbook | grep "setup code"` shows a line saying OpenBook has no company yet, with a code like `K7QM-3XRT`. Until a company exists, anyone who can reach the server could open the setup page, so it asks for this code. A new code is made each time OpenBook starts without a company; set `OpenBook:SetupCode` to choose one yourself (for automated installs).
5. On the server itself, open `http://localhost:8080`, enter the code and set up the company (or move a desktop company in first: the move needs an empty database). Do it straight away. Other computers can't open that port, on purpose; they come in through the HTTPS proxy below. A server with no screen or browser of its own: from your own computer, run `ssh -L 8080:localhost:8080 you@the-server` (your user name and the server's name) and, while that window stays open, open `http://localhost:8080` in your own browser. It reaches the server's port through the SSH connection.

The first start's log has a few lines that look worse than they are: `fail: … Failed executing DbCommand` about `__EFMigrationsHistory` (the database is new, so its tables aren't there yet), `No XML encryptor configured` (the keys are protected by the volume's permissions instead, below) and `Failed to determine the https port for redirect` (HTTPS is the proxy's job). Anything else marked `fail` or `crit` is worth reading.

### Your own settings

Settings from this guide (`AllowedHosts`, `OpenBook__TrustedProxies`, `OpenBook__Updates__Check` and the rest under [Settings worth knowing](#settings-worth-knowing)) go in a file named `docker-compose.override.yml` beside `docker-compose.yml`, which `docker compose` reads with it and git leaves alone:

```yaml
services:
  openbook:
    environment:
      AllowedHosts: "books.example.com"
      OpenBook__TrustedProxies: "172.18.0.0/16"
```

Then `docker compose up -d` again.

`GET /healthz` answers `ok` while OpenBook runs and its database answers, for load balancers and monitoring. The image has a Docker `HEALTHCHECK` that asks it every 30 seconds (with `dotnet OpenBook.Web.dll healthcheck`, since the image has no curl), so `docker ps` and compose show the container as healthy or unhealthy; `healthcheck --url …` asks another address.

The compose file runs both containers without extra privileges (`no-new-privileges`), OpenBook with none of the kernel's capabilities and PostgreSQL with only the few its start-up needs, so a flaw in either gives an attacker as little as possible inside the container. Keep those lines if you adapt the file.

Data lives in two Docker volumes: `db-data` (PostgreSQL) and `app-data` (`/data` in the app: Data Protection keys, logs, the email folder). Both matter for a restore.

## HTTPS behind a reverse proxy

OpenBook itself speaks plain HTTP on port 8080. Anything beyond a trusted local network needs HTTPS, from a reverse proxy in front of it. The compose file sets `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, so OpenBook trusts the proxy's `X-Forwarded-For` and `X-Forwarded-Proto` headers: sign-in cookies are then marked secure and links use `https`. Because it trusts those headers from anyone, nothing but the proxy may reach port 8080, so the compose file publishes it to this computer only (`"127.0.0.1:8080:8080"`). With the proxy on another host, open the port to that host alone, by firewall.

Pages update over a WebSocket (Blazor), so the proxy must pass WebSocket upgrades and keep idle connections open.

**Caddy** (gets and renews a certificate by itself), `Caddyfile`:

```
books.example.com {
    reverse_proxy localhost:8080
}
```

**nginx**, inside the `server { listen 443 ssl; … }` block for your name and certificate:

```
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $connection_upgrade;
    proxy_read_timeout 1h;
    client_max_body_size 100m;
}
```

with `map $http_upgrade $connection_upgrade { default upgrade; '' close; }` in the `http` block. `client_max_body_size` covers attachment and import uploads.

**TLS settings.** Caddy's defaults are good as they are. With nginx, allow TLS 1.2 and 1.3 only (`ssl_protocols TLSv1.2 TLSv1.3;`) and leave its default ciphers; Mozilla's SSL Configuration Generator gives a full "intermediate" block, and an online test such as SSL Labs should then grade the site A. OpenBook itself sends `Strict-Transport-Security` (a year) on HTTPS requests, so browsers that have been to the site once refuse plain HTTP to it afterwards; don't add a second one at the proxy.

**Compression.** OpenBook sends its stylesheets and scripts already compressed (Brotli or gzip) and cached for a year under names that change with each version, but pages and API answers go out as they are: a long list is 50–60 KB of HTML. Over a slow connection the proxy can compress them too: Caddy with `encode zstd gzip` inside the site block, nginx with `gzip on; gzip_types text/html application/json;` (text shrinks to about a tenth). OpenBook leaves this to the proxy on purpose. Compressing pages over HTTPS that hold a secret (the anti-forgery token in every form) next to text someone else can put in them (a search typed into the address) is the setting the BREACH attack needs. On a network you trust that doesn't matter; facing the internet, weigh it against the time saved, or leave pages uncompressed.

Once it's on HTTPS, use the public address wherever OpenBook asks for one: **Settings → Online payments → Public address of OpenBook** (customer portal links and Stripe's return pages) and the redirect address shown on **Settings → Sign-in** for single sign-on.

## Reaching OpenBook from the internet

HTTPS keeps what's sent private, but on its own it lets anyone who learns a password in, from anywhere. Before people sign in from outside the office, decide who may, and from which devices. The safest way leaves no port open at all; the rest of this section makes a server that does face the internet hold up.

**1. Prefer a private network.** With a VPN such as WireGuard, Tailscale or its self-hosted coordination server Headscale, OpenBook stays off the internet: only devices you've added to the private network can reach it at all. Tailscale's `tailscale serve` also gives the server an HTTPS address with a real certificate, which passkeys need. Customers' links (portal, payment and document links, donation pages) and the payment providers' webhooks (`/hooks/stripe`, `/hooks/paypal`, `/hooks/square`) need to be reachable by people and services that aren't on your network, so if you use them, something has to stay public: point a tunnel or HTTPS proxy at OpenBook's **public port** (`OpenBook__PublicPort`, `8081` in the compose file), which answers those pages and nothing else, sign-in included. The [remote access guide](remote-access.md) sets up both halves step by step, with Tailscale, WireGuard, a Cloudflare Tunnel or your own proxy, and **Settings → System → Reaching OpenBook from outside** checks the result.

**2. Believe forwarded addresses only from your proxy.** OpenBook goes by the client's address for its rate limits, the trusted devices rule and API keys' address lists, so it must not believe an address anyone can make up. Set `OpenBook__TrustedProxies` to the address your proxy connects from: `127.0.0.1` for a proxy on the same computer outside Docker; with the compose file, the Docker network's gateway, which `docker network inspect <folder>_default` shows under `Gateway` (Compose names the network after the compose file's folder, so usually `openbook_default`) (for example `172.18.0.1`), or the network's subnet (`172.18.0.0/16`) when the proxy runs in the compose file too. Forwarded headers are then believed from those addresses only, even with `ASPNETCORE_FORWARDEDHEADERS_ENABLED` on, and someone reaching the port directly can't claim to be in the office. **Settings → Sign-in and two-factor → Trusted devices** shows the address OpenBook sees for your browser: through the proxy it should be your own, not the proxy's, and the page warns while forwarded addresses are believed from anyone.

**3. Let only approved devices in.** Under **Settings → Sign-in and two-factor → Trusted devices**, choose **Only approved devices, everywhere** (or, for a server people also reach in the office, approved devices outside the office's networks only). An approved device is a passkey an administrator has approved. Anyone signing in another way can only add a passkey on that device and wait for an administrator to approve it, which the home page's to-do list and an email to the administrators announce. A stolen password is then not enough from a device of the thief's. Before choosing it:

- Pick one address for OpenBook and use it everywhere, in the office too (point the name at the server on the office network's DNS). A passkey works only at the address it was made at, so one made at `openbook.local` won't sign in at `books.example.com`.
- Add and approve your own passkey first, and sign in with it: OpenBook won't let you choose a setting that would shut you out, and with approved devices needed everywhere it won't remove the last administrator's last approved passkey.
- If every administrator loses their devices, run `reset-password --allow-any-device` on the server (see [Other tasks](#other-tasks)): it resets the password and lets any device in again.

**4. Hold API keys to where they're used.** Keys aren't held to the device rule, since programs have no passkeys. Give each key an expiry, the fewest areas that work, and an address list (**Only from these addresses**) naming where the program using it connects from; anywhere else it's refused, even if it's copied. The trusted devices section lists keys without a list that were used from outside the office lately.

**5. The rest of the basics:** set `AllowedHosts` to the server's name, require two-factor sign-in at least for administrators and accountants (a passkey counts as two factors), keep the rate limits on, and never forward port 8080 from the router.

## A database login that isn't a superuser

OpenBook only has to own its own database. A superuser login can also run programs on the database server (`COPY … TO PROGRAM`) and read its files, so if anyone ever got their own SQL through OpenBook, a login that isn't one keeps them inside the books.

The compose file does this for a new database: the first start runs `compose/postgres/init-openbook.sh`, which makes the `openbook` login (not a superuser, can't create databases or logins) and the `openbook` database it owns. The administrator is `postgres`, whose password only you need. To check: `docker compose exec db psql -U postgres -tAc "select rolsuper from pg_roles where rolname = 'openbook'"` answers `f`.

**Settings → System** warns when OpenBook's login is a superuser. A database made before December 2026 keeps its logins when you take the new compose file: there `openbook` is the superuser, there's no `postgres` login, and the script doesn't run again. Put its password in `OPENBOOK_DB_PASSWORD` in `.env` ([Updates](#updates) has the one-time move), and OpenBook starts as before. To give it a login of its own:

1. Take a backup ([Backups with pg_dump](#backups-with-pg_dump)) and stop OpenBook: `docker compose stop openbook`.
2. Make the login and a database it owns (use a long random password of your own):

   ```
   docker compose exec db psql -U openbook -d postgres -c "CREATE ROLE openbook_app LOGIN PASSWORD 'your app password'" -c "CREATE DATABASE books OWNER openbook_app"
   ```

3. Copy the company across as the new login:

   ```
   docker compose exec -T db sh -c "pg_dump -U openbook -d openbook -Fc | PGPASSWORD='your app password' pg_restore -h localhost -U openbook_app -d books --no-owner --no-privileges --exit-on-error"
   ```

4. Give OpenBook the new connection string in `docker-compose.override.yml` ([Your own settings](#your-own-settings)), then `docker compose up -d`:

   ```yaml
   services:
     openbook:
       environment:
         ConnectionStrings__OpenBook: "Host=db;Database=books;Username=openbook_app;Password=your app password"
   ```

   Sign in and check that the books are as before; `verify-audit` (below) should say the chain is unbroken.

The old `openbook` database stays as it was until you drop it. Keep the `openbook` login for administration; in the backup commands below, use `-U openbook_app -d books`.

## Data Protection keys

OpenBook encrypts with ASP.NET Data Protection keys kept in `/data/keys` (the `OpenBook:DataProtectionKeys` setting; the image sets it). They protect:

- sign-in cookies (without the keys everyone simply signs in again), and
- secrets stored in the database: ACH files (they hold vendors' bank account numbers), the email (SMTP) password, two-factor sign-in secrets, Stripe, bank connection, sales channel and backup storage keys, webhook signing secrets, the single sign-on client secret, the Claude API key, vendors' and employees' bank account numbers, and employees' Social Security numbers.

If the keys are lost, the database alone can't read those secrets: everyone with two-factor sign-in needs it reset (`reset-password <user> --clear-two-factor`, below) and the connections, passwords, bank account numbers and Social Security numbers must be entered again. So back up `/data/keys` together with the database, and keep the backups as private as the keys themselves: anyone with both can read the secrets.

### If the keys may have been copied

Stop OpenBook (every container using the keys folder), then run `OpenBook.Web rekey-secrets` in a one-off app container with the same volumes, for example `docker compose run --rm openbook rekey-secrets`. It checks that every stored secret can be read, makes a new key, revokes the old ones and writes every secret again with the new key, recording it in the audit log. On OpenBook Desktop and Server for Windows the companies share one keys folder, so it does all of them, archived ones too, whichever is open. Start OpenBook again: everyone signs in again, and two-factor "remember this computer" asks again. A copy of the old keys folder can't read the secrets as they are now, but it still reads backups made before, so treat those as exposed too.

If a secret can't be read, nothing is changed and the message names it: enter that setting again in OpenBook, then run the command again. If something fails after the old keys are revoked, running it again finishes the job.

## Backups with pg_dump

The in-app backup buttons are for the single SQLite company file; with PostgreSQL the Backup page shows these commands instead. A backup is a `pg_dump` custom-format file plus a copy of the keys, taken through the app so their owner and permissions come along:

```
docker compose exec -T db pg_dump -U openbook -d openbook -Fc > openbook-$(date +%Y%m%d-%H%M).dump
docker compose exec -T openbook tar -C /data -cf - keys > keys-$(date +%Y%m%d-%H%M).tar
```

Back up the keys with every dump, not once: OpenBook makes a new key every three months, and secrets saved after that need it. Keep a copy of `.env` too.

Schedule it, for example every night at 01:30 from the host's crontab, keeping 30 days:

```
30 1 * * * cd /srv/openbook && docker compose exec -T db pg_dump -U openbook -d openbook -Fc > backups/openbook-$(date +\%Y\%m\%d).dump && docker compose exec -T openbook tar -C /data -cf - keys > backups/keys-$(date +\%Y\%m\%d).tar && find backups \( -name 'openbook-*.dump' -o -name 'keys-*.tar' \) -mtime +30 -delete
```

and copy the `backups` folder somewhere else (another machine, object storage). `pg_dump` takes a consistent snapshot while OpenBook runs. Keep the folder as private as the keys (`chmod 700 backups`).

To restore, stop OpenBook, empty the database and restore into it as OpenBook's own login, so the tables stay its own:

```
docker compose stop openbook
docker compose exec -T db psql -U openbook -d openbook -v ON_ERROR_STOP=1 -c "DROP SCHEMA public CASCADE" -c "CREATE SCHEMA public"
docker compose exec -T db pg_restore -U openbook -d openbook --no-owner < openbook-20261101.dump
docker compose start openbook
```

If the keys were lost too, or you're restoring onto another server, put the saved keys back into the `app-data` volume before starting OpenBook, through the app so they belong to it:

```
docker compose run --rm --no-deps -T --entrypoint tar openbook -C /data -xf - < keys-20261101.tar
```

(`docker compose cp` would leave them belonging to root, where OpenBook can't read them: it then refuses to start and says so. Keys already put back that way are given to it with `docker compose run --rm --no-deps --user root --cap-add CHOWN --entrypoint chown openbook -R app:app /data/keys`.) Try a restore on a spare machine now and then: a backup is only proven by restoring it.

The ledger's safeguards (balanced, immutable entries; the append-only audit log) are database triggers, and `pg_dump` / `pg_restore` carry them along. OpenBook's restore checks don't run on a `pg_restore`, so restore only your own dumps.

## Updates

A server doesn't check for new versions unless `OpenBook:Updates:Check` is `true` (for example `OpenBook__Updates__Check: "true"` in `docker-compose.override.yml`). It then shows what's available on **Settings → System → Updates**, and never installs anything itself. Take a backup (above), then update it yourself from the folder with `docker-compose.yml`, with the new version from the [Releases](https://github.com/TronMach/openbook/releases) page:

```bash
git fetch --tags
git checkout v1.3.0
docker compose up -d
```

`docker compose up -d` downloads the new version's image (or builds it where there isn't one for this computer, as when it was set up). To build it from the source anyway, run `docker compose build --pull` before `docker compose up -d`. The database is migrated when the new version starts (a minute or two; `docker compose ps` shows `healthy` when it's done). Sessions and passwords carry over, so people sign in as before. **Settings → System** shows the version now running.

**Once, on a server set up before December 2026**, whose passwords are in `docker-compose.yml` itself: git won't update a file you've changed, so move them out first. Make a `.env` beside it with `OPENBOOK_DB_PASSWORD` set to the password in the old connection string (`Password=…`), and `POSTGRES_PASSWORD` set to the same one (an existing database ignores it). Copy anything else you changed in the file into `docker-compose.override.yml` ([Your own settings](#your-own-settings)). Then put the shipped file back with `git checkout docker-compose.yml` and update as above. The image those servers built for themselves, `openbook:latest`, isn't used any more: `docker image rm openbook:latest` frees its space. Such a database keeps `openbook` as a superuser; [A database login that isn't a superuser](#a-database-login-that-isnt-a-superuser) changes that.

## Moving a desktop company in

A company kept by OpenBook Desktop moves into the server's empty database with the `move-to-postgres` command. It copies the company file (which stays as it was), checks it like a restore, copies everything in one transaction and checks again (every entry balances, every account's balance and the audit log match, the ledger triggers are there) before keeping anything. Stored secrets are re-encrypted with the server's keys, so two-factor sign-in and connections keep working.

1. On the desktop computer, quit OpenBook (**Quit OpenBook** on its tray icon, or **Settings → System → Quit OpenBook**) and copy two things to the server, say into `/srv/openbook/move`:
   - the company file `Documents\OpenBook\openbook.db`;
   - the keys folder `%LOCALAPPDATA%\OpenBook\keys`.

   OpenBook runs in its container as user 1654, so give it the copies: `sudo chown -R 1654:1654 /srv/openbook/move`.
2. Make sure the server's database is empty: nobody has set up a company there. (If someone did, empty it as in the restore steps above.)
3. Run the move in a one-off app container, which uses the server's own keys folder as the target:

   ```
   docker compose run --rm -v /srv/openbook/move:/move openbook move-to-postgres \
     --from /move/openbook.db --source-keys /move/keys \
     --to "Host=db;Database=openbook;Username=openbook;Password=<the database password>"
   ```

   If the desktop file was encrypted, add `-e OpenBook__EncryptionKey=<its key>` after `run --rm`.
4. `docker compose up -d` (or restart `openbook`) and sign in as on the desktop. The move is the newest entry in **Settings → Audit log**. If the company never had a time zone set it now follows the server's, usually UTC, so choose one under **Settings → Company details**, or "today" can be a day out.
5. Delete the copied keys from `/srv/openbook/move`. Keep the desktop file as a backup, but stop using it.

The command can also run on the desktop computer against the server's database, from the OpenBook program folder: `OpenBook.Web.exe move-to-postgres --to "Host=<server>;…" --target-keys <a copy of the server's keys folder>`. Whichever side it runs on, the other side's keys folder is the one to give.

Nothing is changed when a check fails; the message says what differed. `move.target_not_empty` means the database already has data; `move.secret_unreadable` means the source keys folder isn't the one the company was used with.

## Other tasks

- **A forgotten password**: `docker compose exec openbook dotnet OpenBook.Web.dll reset-password <username>` (add `--restore-admin` when nobody can administer the company any more, `--clear-two-factor` for a lost phone, `--allow-any-device` when only approved devices may sign in and nobody has one left).
- **Updating OpenBook**: see [Updates](#updates).
- **Logs**: one file per day in `/data/logs`; **Settings → System** shows background jobs and recent problems, and **Download support file** there zips the last seven days of logs with addresses, usernames, passwords, keys and tokens taken out, for a bug report.
- **Checking the audit trail**: `docker compose exec openbook dotnet OpenBook.Web.dll verify-audit` works out every audit record's fingerprint again (it reads only, so OpenBook keeps running). Each day the log records where the chain has reached (`Audit chain at position …`), and the accountant's package records it too; `verify-audit --fingerprint 1234:<first 16 or more characters>` checks that a fingerprint noted then is still the same, which shows a rewrite of the audit trail by someone with access to the database. For a SQLite company, `--against <backup file>` compares with a backup instead. Exit code 3 means the chain is broken or differs.
- **Offering the QuickBooks export helper**: copy `OpenBook.QuickBooksExport.exe` (built by `tools/package-qb-export.ps1`, see [the desktop guide](desktop.md#the-quickbooks-export-helper)) into a `QuickBooks` folder beside `OpenBook.Web.dll` (in a container, `/app/QuickBooks`) and the import page links to it for accountants.
- **Rate limits**: sign-in attempts (passwords, two-factor codes, single sign-on, accepting an invitation, the setup code) are limited to 20 a minute per address, and the links people open without signing in (customer portal, payment pages, emailed document links, invitations, capture devices, Stripe's webhook) to 120. Too many answers 429 "Too many tries". Change them with `OpenBook__RateLimits__SignInPerMinute` and `OpenBook__RateLimits__LinksPerMinute` (0 turns one off). Behind a proxy the limits apply to the client's address only with forwarded headers on (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`, as the compose file sets); otherwise every request comes from the proxy and shares one limit. **Settings → System** shows the limits in force.
- **More than one OpenBook container** on the same PostgreSQL database (behind a load balancer): every container serves pages, and each background job (the hourly work, scheduled emails, webhooks, bank and channel syncs, backups) runs in one container at a time, which holds a lease on it and renews it each run. If that container stops, another takes the job over once the lease lapses (within 90 minutes for the hourly work, minutes for the rest). Share the Data Protection keys folder between them, or sign-ins and stored secrets won't work across containers.
- **SQLite on a server**: the image also runs without PostgreSQL (`docker run -p 8080:8080 -v openbook-data:/data ghcr.io/tronmach/openbook:1.2.0`, with the release's version): one company file in `/data`, with the in-app backups. PostgreSQL is better for several people.

## Alerts and monitoring

**Alerts.** OpenBook emails the people who look after it when something needs attention: a background job that fails twice in a row (a scheduled backup at its first failure), or a daily books check that finds a problem, a broken audit chain among them. They go to the active admins who have an email address (Settings → Users and invitations), through the company's own email settings (Settings → Email), at most once a day per problem. `OpenBook__Alerts__To` sends them elsewhere (addresses separated by `,`), and `OpenBook__Alerts__Enabled=false` turns them off. **Settings → System** lists the latest alerts, including any that couldn't be sent and why.

**OpenTelemetry.** Give an OTLP endpoint (`OpenBook__Telemetry__OtlpEndpoint=http://collector:4317`, or the standard `OTEL_EXPORTER_OTLP_ENDPOINT` with the other `OTEL_*` settings) and OpenBook sends traces and metrics to it: page and API requests, the calls it makes to other services, the .NET runtime, and its own `openbook.job.runs`, `openbook.job.duration` and `openbook.alerts`, with a span for each background job run. Without an endpoint nothing is collected or sent. Paths are sent with record ids, tokens and anything else that could identify a record replaced by `{id}`, and query values redacted, so a customer's portal link or an invitation never reaches the collector. Of the calls OpenBook makes only the other server's address is sent, and error texts have email addresses, network addresses and tokens taken out.

## When something goes wrong

If OpenBook won't start, `docker compose logs openbook` shows why, in a line that starts `OpenBook stopped:` or in the last lines before it stopped.

- **The disk is full.** Saves stop and people see "The disk OpenBook keeps the company file on is full". Free up space (`docker system prune` removes old images; the database and backups take the rest). OpenBook emails the admins each day while the disk with the company file or the backups has less than 1 GB free, or less than twice the company file when that's bigger, so this should come as a warning first.
- **An update went wrong.** Starting it again is the first thing to try: on PostgreSQL an update cut short (a crash, a restart) goes on from the last step it finished. A SQLite company file can be left half updated (next point but one). To go back to the version before, check out its tag and `docker compose up -d`, then restore the backup you took before updating: an older version would misread books that a newer one has updated (versions from this one on refuse to open them) ([Backups with pg_dump](#backups-with-pg_dump)).
- **A SQLite company file is damaged** (the `docker run` set-up without PostgreSQL). OpenBook doesn't open it and doesn't change it. With the container stopped, put back the newest backup: `docker run --rm -v openbook-data:/data ghcr.io/tronmach/openbook:<version> restore-backup /data/backups/<newest file>` (any `--option=value` goes before the file name). The damaged file is kept in `/data/backups` as `pre-restore-…-unreadable.openbook.db`. Before an update changes a SQLite file, OpenBook copies it to `/data/backups/pre-upgrade-…` (the last three are kept); if there isn't room for that copy, it stops without changing anything and says how much room it needs.
- **An update of a SQLite company file was cut short** (a power cut, the container killed). OpenBook goes on with it at the next start. When that can't work, because the file was left half updated, the log has "OpenBook couldn't finish updating the company file" and names the copy it made before the update. Put that copy back as above (`restore-backup /data/backups/pre-upgrade-…`), then start OpenBook: nothing is lost, since nobody could enter anything after it was made. OpenBook keeps that copy and makes no other until the update has finished, however often it starts; the file `openbook.db.updating` beside the company file is how it knows, so leave it there.
- **Lost keys or passwords**: [Other tasks](#other-tasks) for passwords and two-factor; without the Data Protection keys, stored passwords for connections have to be entered again ([Data Protection keys](#data-protection-keys)).

## Settings worth knowing

Set these as environment variables, with `__` in place of `:`.

| Setting | What it does |
|---|---|
| `OpenBook__PublicPort` | A second port, beside the ordinary one, that answers only customers' pages (portal, payment, "View invoice" and donation links), the payment providers' webhooks and their static files; everything else there is "Not found." and nobody is signed in. Plain HTTP, for a tunnel or proxy that gives customers HTTPS ([remote access guide](remote-access.md)). The compose file sets `8081` without publishing it. OpenBook doesn't start when it isn't a port number or is one it already listens on for everything. |
| `OpenBook__TrustedProxies` | The proxies whose `X-Forwarded-For` and `X-Forwarded-Proto` OpenBook believes, separated by `,` (for example `127.0.0.1`, or `172.18.0.0/16` for a Docker network). With it, forwarded headers are on from those proxies only, so someone reaching OpenBook's port directly can't claim another address. Without it, `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` believes them from anyone. The client address decides the trusted devices rule, API keys' address lists and the rate limits. OpenBook doesn't start when the list can't be read. |
| `AllowedHosts` | The names OpenBook answers to, separated by `;` (for example `books.example.com`). The default `*` answers any name; setting it refuses requests for other names, which stops a web page reaching the server under a name of its own (DNS rebinding). Desktop always answers only `localhost`, `127.0.0.1` and `[::1]`. |
| `OpenBook:SetupCode` | The code the setup page asks for until a company exists. Without it, OpenBook makes one when it starts without a company and writes it to the log. |
| `OpenBook:Ocr:TesseractPath` | The Tesseract program, for reading photos and scans of documents and receipts, scanned settlement statements, and checks from customers when Claude doesn't read them (their printed parts only; the amount is always typed). The image doesn't include it; without it, photos are kept but not read. |
| `OpenBook:Ocr:MicrTrainedData` | The full path of a `micr_e13b.traineddata` file: Tesseract trained data for the E-13B font of the numbers along the bottom of a check (the MICR line). Only with it, and `TesseractPath`, are a check's routing and account numbers read on this server; otherwise they're left blank for people to type. OpenBook doesn't ship such a model: find one whose licence suits you, put the file in a folder of its own (OpenBook points Tesseract's `--tessdata-dir` at that folder and uses the file's name as the language), and check a few real checks with it, since models differ in how they write the four MICR symbols (OpenBook takes the Unicode ⑆ ⑇ ⑈ ⑉ or the letters A, B, C, D). Like the pictures it reads, nothing leaves the server. |
| `OpenBook:IrsSchemas` | The folder holding the IRS's 94x e-file schema package, unzipped, which the 941 and 940 e-file data are checked against. The IRS gives it only to registered e-file software developers, so OpenBook doesn't ship it. It defaults to `IRS schemas` in the data folder on Desktop and Windows Server, and `irs-schemas` in the working directory otherwise (in a container, point it into the volume). OpenBook only reads the schemas, and only files inside the folder. |
| `OpenBook:EncryptionKey` | The key of an encrypted SQLite company file (below). |
| `OpenBook:Plugins:Path` | Where add-ins live. It defaults to `plugins` in the working directory, which in a container is outside `/data`: point it into the volume. |
| `OpenBook:Plugins:SafeMode` | `true` starts without any add-ins. |
| `OpenBook:LogDirectory` | Where log files go. |
| `OpenBook:Outbound:AllowPrivateNetworks` | `true` lets webhooks and bank connections reach addresses on your own network. |

## Encrypting a SQLite company file

Only for the SQLite image; PostgreSQL has its own disk encryption.

1. Stop OpenBook (`docker compose stop`), and take a backup first.
2. Run `OpenBook.Web encrypt-database` with `OpenBook__EncryptionKey` set, using the same volume. `decrypt-database` undoes it.
3. Keep `OpenBook__EncryptionKey` set from now on, and start OpenBook. Without the key the file can't be opened.
4. The original stays beside the file as a `.bak`. Check OpenBook works, then delete it: it isn't encrypted.

Backups and `pre-restore-` copies made before encrypting stay unencrypted, so keep them safe or delete them. They can't be restored into the encrypted company until it's decrypted again.

The command takes the file for itself while it copies, and stops if something has it open. On Linux a server that's idle can't be noticed, so stopping it first is what keeps the copy whole.

To change the key (one that may have been seen), stop OpenBook and run `OpenBook.Web rekey-database` with `OpenBook__EncryptionKey` set to the current key and `OPENBOOK_NEW_ENCRYPTION_KEY` to the new one (or leave it out to type the new key twice). Then set `OpenBook__EncryptionKey` to the new key and start OpenBook. The file under the old key stays beside it as a `.bak`; backups made before still need the old key to restore, so keep it with them or make a fresh backup and delete them.
