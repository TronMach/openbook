# Threat model

For admins deciding how to run OpenBook, and for security reviewers. It says what OpenBook protects, from whom, what it does about each threat, what it leaves to you, and what it can't protect against. How to report a problem: [SECURITY.md](../../SECURITY.md). Running it: [the server guide](server.md), [the Windows server guide](windows-server.md) and [the desktop guide](desktop.md).

## What OpenBook protects

- **The books and their history.** Journal entries, documents (invoices, bills, payments …), the closing date, and the audit log of every change with who made it.
- **Personal data.** Customers', vendors' and users' contact details; vendors' tax IDs and bank account numbers (ACH); attached files.
- **Secrets.** Users' password hashes, two-factor secrets and recovery codes, API keys, invitation and link tokens, and the credentials OpenBook keeps for other services: SMTP and bills mailbox passwords, Microsoft mail sign-ins (a refresh token and the app's client secret), Stripe keys and webhook secret, SimpleFIN and bank connections, sales channel tokens, S3 backup keys, webhook signing secrets, the single sign-on client secret, the Claude API key. Outside the database: the ASP.NET **Data Protection keys** (which encrypt most of those secrets and the sign-in cookies), the **SQLCipher key** of an encrypted company file, the PostgreSQL password, and the maintainers' **update release key**.
- **Availability.** People being able to sign in and work, and the books surviving a lost disk.
- **Backups.** A backup holds everything above that's in the database.

## Who might attack, and from where

- someone on the internet, at a Server's public address (sign-in, anonymous links, the API);
- a customer, or whoever has their link: the portal (`/portal/…`), document links (`/view/…`), payment pages, invitations;
- anyone at all, when a nonprofit opens it: the giving page (`/give`), which only starts a card checkout at the payment provider (rate-limited); the gift is recorded only when the provider's signed webhook says it was paid;
- a signed-in user trying to do more than their role or permission set allows;
- a program with a stolen or limited API key;
- a malicious file: attachments, statements and OFX, migration files, CSVs, documents to read, fonts, backups to restore;
- a malicious or compromised service answering OpenBook: SimpleFIN, Stripe, sales channels, Claude, Google Fonts, the update feed;
- someone with the laptop, the disk or a backup;
- someone with the server, Docker, the database login or the company file;
- a malicious add-in, loaded into OpenBook itself;
- a fake update offered to the desktop.

## Threats and what OpenBook does

### Someone on the internet (Server)

What OpenBook does:

- **Every page and endpoint needs sign-in** unless marked public; the API answers 401 rather than redirecting. A test lists every endpoint open without signing in (`PageSmokeTests.Every_endpoint_needs_sign_in_unless_it_is_public_on_purpose`), so a new one is added to it on purpose. Public pages are the sign-in pages, `/setup` (only until a company exists, and on a server only with the setup code OpenBook writes to its log when it starts without a company, or `OpenBook:SetupCode`; its posts count against the sign-in rate limit), the anonymous links below, `/healthz` and the OpenAPI description.
- **Password guessing**: per-address rate limits (an IPv6 address counts by its /64 network, here and in the lockout below) (`RateLimits`: 20 sign-in posts a minute, covering passwords, two-factor codes, single sign-on and invitations; 120 a minute to anonymous links; then 429). After 5 wrong passwords one address is shut out of that account for 5 minutes (`SignInThrottle`) while the owner can still sign in elsewhere; after 100 from all addresses the account itself is shut. Two-factor codes lock after 5, and count against the password too. The sign-in page doesn't say which usernames exist.
- **Passwords** are hashed with ASP.NET Core Identity's PBKDF2 hasher, 12 to 128 characters. The 2,000 most common passwords of 8 or more characters (and those with digits or symbols tacked on, or "openbook") are refused, as NIST SP 800-63B asks (`CommonPasswords`).
- **Two-factor sign-in** (TOTP; recovery codes stored as SHA-256 hashes; no code accepted twice) can be required from a role upwards. Single sign-on (one OpenID Connect provider, code flow with PKCE) can be required for all but admins.
- **Cookies**: `OpenBook.Auth` is HttpOnly, SameSite=Lax, and secure on HTTPS (behind a proxy, with forwarded headers on). Its security stamp and session id are checked on every request, so a password, role or permission set change, deactivation, "Sign out all other sessions" or a restore ends sessions. Sessions end after 8 hours unused and 12 hours after sign-in however much they're used (ASVS 3.3.2); people see and end theirs on `/account/password`. A password change or reset, two-factor on or off, new recovery codes, or a passkey added or removed emails the person (no link), so a takeover doesn't go unnoticed.
- **Headers** (`SecurityHeadersMiddleware`): `nosniff`, no framing by other sites, `Referrer-Policy: same-origin` (link tokens don't leak), `Cross-Origin-Opener-Policy: same-origin`, a `Permissions-Policy` that keeps camera, microphone and location from other sites' frames, and a content security policy with `base-uri 'self'` and `object-src 'none'`; HSTS for a year outside development (sent only over HTTPS); no `Server` header. No full content security policy for scripts: the pages use inline script.
- **Cross-site requests**: every signed-in form post checks an antiforgery token (a test walks every route), on top of SameSite cookies. An API write signed in with the browser's cookie is refused when the browser says it came from another site (`Sec-Fetch-Site`), sibling subdomains included; API keys aren't affected.
- **The database password**: a server won't start with the sample `change-me` that `docker-compose.yml` carried before December 2026 (`SamplePasswords`), and the compose file now takes its passwords from a `.env` file, so it holds none.

- **Trusted devices** (2026-11-29): an administrator can let only approved devices sign in, everywhere or outside listed office networks. An approved device is a passkey an administrator has approved, so a phished or guessed password alone gets a session that can only add a passkey and wait for approval (announced on the home page and by email). Checked on every request from the client's address, failing closed when it isn't known; the server's own address can never be a trusted network. Saving a rule that would shut out the admin saving it is refused, and `reset-password --allow-any-device` is the way back in. With `OpenBook:TrustedProxies`, forwarded client addresses are believed only from the listed proxies ([server guide](server.md#reaching-openbook-from-the-internet)).

- **Switching companies** (2026-12-17, Desktop and Server for Windows): opening another company asks for the password, then the browser comes back to `/companies/arrive` with a one-use 256-bit token kept in memory for three minutes, which signs in to the next company as the same user name and password if it has them. The two `/companies/arrive*` paths are open without signing in (the closed company's cookie means nothing to the next one) and rate-limited; without a good token nothing happens, not even a sign-out.
- **Customers' links through Cloudflare** (2026-12-15, Server for Windows): the helper connects the public port and, if chosen, the outside port, never the ordinary one, with a connector that runs as an account of its own and can read its key and nothing else of OpenBook's. OpenBook's access to the Cloudflare account is limited to listing domains, DNS records and tunnels, lives in one process's memory, and is revoked when the set-up ends. Left to you: Cloudflare decrypts customers' pages, and whoever controls that Cloudflare account (or the domain) can point customers' links elsewhere, so use two-factor sign-in there.
- **Signing in through Cloudflare's connector** (2026-12-16, the way every release uses, since OpenBook has no registration with Cloudflare): Cloudflare's page gives this computer a sign-in file (`cert.pem`) whose access covers the chosen web name's tunnels and DNS. The helper keeps it in a folder only administrators and SYSTEM can read, for the one run, and deletes it in the end, with the tunnel's credentials as made; the connector keeps only its tunnel's own credentials. Deleting the file doesn't withdraw that access at Cloudflare: until then it's a secret on this computer for the minutes the helper runs. Left to you: check Cloudflare's own list of access given (**My Profile → API Tokens**), where it may be listed, and delete it there if you want it gone.
- **The outside port** (2026-12-15): `OpenBook:OutsidePort`, for OpenBook's own people through a tunnel with only a browser. The sign-in page faces the internet there, so what's decided by the port, which nobody outside can change, is: an approved device is always needed, before two-factor setup too (a stolen password can't turn two-factor on for the owner); wrong passwords count apart from the office's, so guessing can't shut anyone out there or stop passkeys; API keys need an address list; setup, the health probe and the API description aren't answered. Left to you: approving only devices you know, and that the tunnel's company decrypts the traffic, typed passwords included. An administrator can let a password with a two-factor code in there as well (off by default, only with no device rule chosen, 2026-12-17): a phished password then needs the code too, but a phished code within its 30 seconds would do, which an approved passkey doesn't allow; passkeys added that way still wait for approval, and two-factor can't be turned on from there.
- **No copies by proxies** (2026-12-15): every answer but a static file says `Cache-Control: private` unless it says something stricter, since a proxy such as Cloudflare keeps `.csv` and `.pdf` downloads by their names otherwise.
- **The public port** (2026-11-29): `OpenBook:PublicPort` is a second port that answers only customers' pages (portal, payment, "View invoice" and donation links), the payment webhooks, the connection check's `/reach` and static files; anything else is a bare "Not found." and authentication doesn't run there, so a stolen cookie or password is no use on it. A tunnel or proxy for customers points at it while staff reach the ordinary port over a private network ([remote access guide](remote-access.md)). Settings → System checks where the customers' address leads. What's left on that port is what's already open to anyone holding a link: the link tokens and webhook signatures are what protect it, as before.

Left to you: HTTPS from a reverse proxy, with nothing but the proxy able to reach port 8080, or `OpenBook:TrustedProxies` naming it (otherwise OpenBook trusts `X-Forwarded-*` from whoever sends them when forwarded headers are on); preferably a VPN rather than an open port, with only the public port behind a tunnel for customers, and the trusted devices rule for anything that faces the internet; a firewall; requiring two-factor sign-in for admins and accountants; setting `AllowedHosts` to the server's own name; setting up the company as soon as a new server starts, and keeping its log, which holds the setup code until then, from others.

### Someone on the office network (Server for Windows)

What OpenBook does: everything above. The service runs as `NT SERVICE\OpenBook`, an account with no rights beyond its folder, and only administrators, Windows and that account can open `C:\ProgramData\OpenBook` (the books, backups, keys, settings and the setup code). The installer refuses a folder there that someone who isn't an administrator made, since add-ins left in it would run as the service. The firewall rule covers private and domain networks, never public ones. Updates are installed by an administrator with the installer, not by the service.

Left to you: it speaks **plain HTTP** unless you give it a certificate ([HTTPS](windows-server.md#https)), so someone able to listen on the network can read passwords and the books. Keep strangers off that network, or use HTTPS. Never forward its port from the internet.

### A customer, or whoever has their link

Portal, document, payment and invitation links are bearer links: whoever has the address gets what it shows.

What OpenBook does: tokens are 192 or 256 random bits, stored only as SHA-256 hashes; a link shows one customer's own documents (or one invitation); links can be revoked and invitations expire (7 days by default); these paths are rate-limited per address. A payment is recorded only from Stripe's signed webhook (HMAC-SHA256, calls older than 5 minutes refused, compared in constant time) or by OpenBook asking Stripe about the checkout itself, never from what the browser says. Answering an estimate is an antiforgery-checked form.

Left to you: sending links only to the right people, and revoking a portal link when a customer relationship ends (portal links don't expire).

### A signed-in user going beyond their role

What OpenBook does:

- **One access decision** for pages, form posts and the API: `AccessRules` by path and method, enforced by `AccessMiddleware` on every request. Roles are View-only < Standard < Accountant < Admin; a **permission set** gives a level per area instead. Tests check every page has an area and the rules' mapping. Buttons a person can't use are greyed out, but the server decides.
- **Employees who see only their own pay** are checked against a short list of pages before any role: everything else, the API included, is refused, and a test runs every endpoint through it. Whose pay it is comes from the database by who is signed in, never from the address.
- Users, others' API keys, webhooks, sign-in settings, backups, restore, the data export and add-ins are admin only. There's always an active admin; nobody changes their own role or access.
- **Closed periods**: posting or voiding before the closing date needs the closing password (stored hashed), and each override is audited.
- **Posted entries are immutable.** Everything that affects balances posts through `PostingEngine`; corrections are voids posting a reversal. Database triggers refuse an unbalanced entry, any change to a sealed entry or its lines, and any update or delete of the audit log (`SqliteLedgerTriggers`; the same in PL/pgSQL on PostgreSQL, which also refuses TRUNCATE).
- **Every change writes an audit record** in the same save, naming the user.

Left to you: giving people the lowest role that lets them work, ending access (users can be given an end date), and looking at the audit log.

### A stolen or limited API key

What OpenBook does: keys (`obk_…`, 256 random bits) are shown once and stored as SHA-256 hashes. They act as their user, with that user's role or permission set, and stop when the user is deactivated or their access ends. Keys can expire and be revoked, by their owner or an admin; last use, and where from, is recorded. A key can be limited to a list of addresses, and is refused (and logged) anywhere else. A **scoped key** ("area:read" / "area:write") is refused outside its areas before the role check and never reaches users, keys, webhooks, sign-in or email settings, or pages. Retries with an `Idempotency-Key` never store a response holding a one-time secret.

Left to you: scoping keys, giving them an expiry and an address list, keeping them out of scripts and repositories, revoking one that may have leaked. API keys skip two-factor sign-in and the trusted devices rule by design.

### A malicious uploaded or imported file

What OpenBook does:

- Attachments must be one of a fixed list of types (PDF, images, text, CSV, Office files, email) up to 10 MB. They're served with `nosniff`, a sandboxing content security policy, and as a download unless they're an image or PDF. OpenBook never runs an uploaded file.
- Every reader of files and service answers (migration files, OFX, CSV, statements, channel reports, document text, Claude's answers, SimpleFIN, update manifests, report queries, …) must read the input or refuse it with an ordinary error. They're **fuzzed** with damaged samples on every test run, each within 5 seconds of processor time (`tests/OpenBook.Integration.Tests/Fuzz`). XML is read with DTDs prohibited and no resolver, so no external entities. Amounts read stop at `Money.MaxAmount`, so sums can't overflow.
- Imports preview first and go in all at once or not at all, through the same services and rules as typing.
- Fonts are checked before use. A backup is restored only after checks (integrity, known migrations, ledger triggers present, the ledger balanced) on a migrated temporary copy, with a safety copy of the current books kept.

Left to you: if you set up Tesseract for reading photos, keep it updated, since it reads uploaded images. Restore only your own backups and `pg_dump` files: a PostgreSQL restore doesn't go through OpenBook's checks.

### A malicious or compromised third-party service

What OpenBook does:

- **Outbound calls to addresses people type in** (webhooks, SimpleFIN claim and access URLs) go through `PublicNetwork.Handler`: it resolves the name and refuses loopback, private, link-local (cloud metadata), shared, multicast and reserved addresses, connecting to the address it checked, and follows no redirects. `OpenBook:Outbound:AllowPrivateNetworks=true` turns this off. Shopify addresses must end in `.myshopify.com` and are https only.
- Answers go through the fuzzed readers above. Bank feed lines wait for review unless a rule you made adds them; documents read by Claude become drafts a person checks. Google Fonts files come only from `fonts.gstatic.com` over https and are checked as fonts.

Left to you: what you send. Claude reading sends those documents to Anthropic; bank, Stripe and channel connections exchange data with those companies; webhooks send audit snapshots (customer and vendor details, never secrets) to the address you give. S3 backup and SMTP hosts may be on your network; choose TLS for SMTP.

### Someone with the laptop, the disk or a backup file

What OpenBook does:

- Secrets in the database are encrypted with Data Protection (`ISecretProtector`, columns named `Protected…`), so the company file or a backup alone doesn't give them up. Password hashes, API key and token hashes, protected secrets, vendor tax IDs, ACH files and attachment bytes are left out of the data export (`DataExporter.Excluded`).
- **SQLCipher** can encrypt the SQLite company file (`encrypt-database`, key `OpenBook:EncryptionKey`); backups made afterwards use the same key, and restore accepts only backups with it.
- Offline capture drafts on a phone are encrypted in the browser's storage with a non-extractable key. That keeps them out of the browser's files as plain text; anyone who can use that browser can use the key too. A revoked device wipes its drafts the next time it checks.

Left to you: the Data Protection keys folder is **not encrypted** (Desktop `%LOCALAPPDATA%\OpenBook\keys`, Server for Windows `C:\ProgramData\OpenBook\keys`, Docker `/data/keys`) so it can move with the company; anyone with the keys and a database or backup can read every protected secret, so keep the keys as private as the backups. Use disk encryption (BitLocker, LUKS): a SQLCipher key kept in an environment variable on the same disk protects nothing if the disk is taken. If the keys or the SQLCipher key may have been copied, `rekey-secrets` and `rekey-database` replace them ([server guide](server.md#if-the-keys-may-have-been-copied)); backups made before stay readable with the old ones. OpenTelemetry is off unless an endpoint is set; when on, paths go out with ids and tokens replaced by `{id}` and query values redacted, and calls to other services with their server only ([server guide](server.md#alerts-and-monitoring)). Keep backups somewhere else: Desktop's daily backups go to `Documents\OpenBook\Backups` on the same disk, and a Documents folder synced to OneDrive or similar takes the company file and backups there. Backups made before encrypting stay unencrypted.

### Someone with the server or the database

What OpenBook does: makes changes visible afterwards. Each audit record is chained to the one before by a SHA-256 hash (`AuditChain`, append-only by trigger). The books check (daily, and on `/accountant/check`) works the chain out again, along with whether entries balance and documents agree with the ledger. The chain's position and hash are written to the log once a day and into the accountant's package; `verify-audit --fingerprint <position>:<hash>` checks that a fingerprint noted then is still the same, and `--against <backup file>` compares with a SQLite backup.

Left to you: keep a fingerprint somewhere the server can't reach (the accountant's package, a note, an emailed log line), and run `verify-audit` now and then. Protect shell, Docker and database access like the books themselves. In the compose file, OpenBook connects as `openbook`, which owns its database and isn't a superuser (a database made before December 2026 has `openbook` as the superuser until you follow the [server guide](server.md#a-database-login-that-isnt-a-superuser)); the administrator is `postgres`. Keep both passwords long and the database port unpublished, as the compose file does. The containers run with `no-new-privileges` and the fewest capabilities that work.

### A malicious add-in

What OpenBook does: add-ins are DLLs in the plugins folder, loaded at startup. They can only be installed by someone who can write to that folder on the machine; there is no upload. Admins see each one on `/settings/plugins` and can turn it off (applied at restart); `--safe-mode` or `OpenBook:Plugins:SafeMode=true` starts without any.

Left to you: an add-in can do anything OpenBook can (below), so install only ones you trust and let only admins write to the plugins folder.

### A fake update

What OpenBook does: each release's `latest.json` names the version, the installer's address, size and SHA-256, and is signed with the release key (ECDSA P-256). Copies trust only the public key built into them (`UpdateKeys`); they ignore an unsigned or wrongly signed manifest and throw away a download whose size or hash doesn't match, and check the downloaded installer again just before running it. Only a higher version is offered. A genuine manifest older than one already seen is ignored (someone replaying it to hold updates back), and when the newest release a copy can see is more than six months old, Settings → System says so: OpenBook can't otherwise tell a quiet project from a feed being held back. The feed must be https (plain http only on the same computer). Desktop backs up before installing. A server never installs anything; it only reports when `OpenBook:Updates:Check` is on.

Left to you (maintainers): the release key is kept outside the repository and as a GitHub Actions secret; whoever holds it can sign an update every desktop copy will install.

## What OpenBook doesn't protect against

- **Whoever controls the server, the database or the company file can change anything.** Triggers stop mistakes and OpenBook's own code, not someone who can drop them; the database login OpenBook uses can, and so can anyone with the SQLite file. `reset-password --restore-admin` gives anyone with a shell an admin account. The audit chain only shows a change afterwards, and only against a fingerprint or backup kept elsewhere: someone with the database, every log file and every backup could rewrite them all, and a record inserted with a new id and a believable time looks like any other.
- **An admin user** can add users, raise roles, create keys and webhooks, export all data, download and restore backups, and change settings. All of it is audited, but an admin isn't restricted.
- **An add-in has full trust.** It runs in OpenBook's process with OpenBook's access to the database, the keys and the network. Its own load context only keeps its dependencies apart; it isn't a sandbox.
- **A compromised client computer or browser.** Malware or a malicious browser extension can act as the signed-in person, read what's on screen and capture passwords and codes. On Desktop, anything running as the Windows user can also change the program itself (it's installed per user under `%LOCALAPPDATA%\Programs`) and read the keys folder.
- **The installer isn't code-signed yet**, nor the QuickBooks export helper. A first install downloaded from the web can't be told apart from a fake by Windows; get it from the project's GitHub releases. Updates the desktop downloads itself are checked by the signed manifest.
- **Denial of service.** Rate limits cover only sign-in and anonymous links, with counters in memory per process (reset on restart, not shared between containers). Guessing from many addresses can shut an account for everyone (100 failures, by design); signed-in users and API keys aren't limited. Add limits at the proxy if the server faces the internet.
- **Leaked bearer links.** A forwarded portal or document link works for whoever has it until it's revoked.
- **Compression at the proxy.** Compressing pages over HTTPS is what the BREACH attack needs; OpenBook leaves it off on purpose ([server guide](server.md#https-behind-a-reverse-proxy)).

## Desktop and Server differ

| | Desktop | Server |
|---|---|---|
| Listens on | `localhost` only, whatever the URL settings say (`DesktopHost`: Kestrel's `ListenLocalhost`), port 5180 or a free one | Plain HTTP on 8080; the compose file publishes it to `127.0.0.1` for a proxy |
| Answers to | Only `localhost`, `127.0.0.1` and `[::1]` (`DesktopHost.RestrictHosts`), so a web page can't reach it through a name of its own pointed at this computer (DNS rebinding) | Whatever `AllowedHosts` says (any name by default) |
| Setting up | No setup code: only this computer can reach it | The setup code from the log |
| Who can reach it | Programs on this computer, other Windows users of it included (they still need an OpenBook password) | Whoever the proxy and firewall let through |
| Database | SQLite, optionally SQLCipher | PostgreSQL (or SQLite) |
| Backups | Daily from the start (14 kept), on quit and before updates | `pg_dump`, scheduled by you |
| Updates | Downloads, verifies, installs on request | Reports only, if turned on |
| Other | The tray's named pipe opens only to the same Windows user | `/healthz` for probes |

Customer links, invitations, capture devices and Stripe webhooks need others to reach OpenBook, which Desktop doesn't offer; its pages say so. Forwarding or tunnelling Desktop's port makes it an internet-facing server without HTTPS: use Server instead.

## Checklist for running it safely

Server ([server.md](server.md)):

1. Put long random passwords in a `.env` file beside `docker-compose.yml` before the first start ([server guide](server.md#starting-it)), set `AllowedHosts` to the server's name in `docker-compose.override.yml`, and set up the company straight away with the setup code from `docker compose logs openbook`.
2. Put an HTTPS reverse proxy in front, with TLS 1.2 and 1.3 only, and let nothing else reach port 8080 ([HTTPS behind a reverse proxy](server.md#https-behind-a-reverse-proxy)). On a database made before December 2026, give OpenBook a login that isn't a superuser ([server guide](server.md#a-database-login-that-isnt-a-superuser)).
3. Back up the database **and** `/data/keys`, keep copies off the server, and try a restore now and then ([Backups with pg_dump](server.md#backups-with-pg_dump), [Data Protection keys](server.md#data-protection-keys)).
4. Require two-factor sign-in for admins and accountants (Settings → Sign-in); give everyone the lowest role that works.
5. Scope API keys and give them an expiry and an address list; revoke unused ones.
6. Facing the internet: prefer a VPN to an open port, and publish only the public port for customers ([remote access guide](remote-access.md)); set `OpenBook__TrustedProxies` to your proxy; let only approved devices sign in (Settings → Sign-in → Trusted devices), with one address for OpenBook everywhere ([Reaching OpenBook from the internet](server.md#reaching-openbook-from-the-internet)).
7. Keep the host, Docker and PostgreSQL updated, and update OpenBook when a release appears ([Updates](server.md#updates)).
8. Install add-ins only from people you trust; know `--safe-mode`.
9. Note the audit chain fingerprint somewhere off the server and check it with `verify-audit` ([Other tasks](server.md#other-tasks)).

Desktop ([desktop.md](desktop.md)):

1. Install from the project's GitHub releases; let it update itself ([Updates](desktop.md#updates)).
2. Turn on BitLocker (or another disk encryption) and lock the computer when you leave it.
3. Copy backups and `%LOCALAPPDATA%\OpenBook\keys` somewhere else, kept privately ([Moving to a new computer](desktop.md#moving-to-a-new-computer)).
4. Consider `encrypt-database`, which protects the file and backups once copied elsewhere; the key itself is only as safe as the disk ([Where things are](desktop.md#where-things-are)).
5. Don't expose its port to the network.
