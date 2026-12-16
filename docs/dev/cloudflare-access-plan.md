# Internet access through the company's own Cloudflare account (L24, proposed 2026-12-15)

**Status: the trial (C0) passed on 2026-12-15; C1–C3 and C5 are built. Since 2026-12-16 they're on without a registration of OpenBook's: the helper signs in through Cloudflare's own connector (`cloudflared tunnel login`) at a web name the person already has at Cloudflare, which OpenBook never sells (`install-and-moving-in.md`, Signing in through the connector).** The rules are in `install-and-moving-in.md` (With only a browser, through Cloudflare) and `security.md` (Outside port). C4 isn't built. C5 differs from the plan below: staff come in by a port of their own where an approved device is always needed, rather than by the ordinary port with the device rule set, so nothing in the settings can open it.

The goal: someone with no network experience gets an `https` address for OpenBook Server for Windows that works in any browser, with nothing to install on staff or customers' devices, no router changes and no settings files. Each company uses its own Cloudflare account and web name, so the project runs no relay and carries nobody's traffic.

It builds on L23 (PR 92, not merged when this was written): the elevated helper `OpenBook.ServerSetup`, the `outside-*` commands, `OutsideSetup`, `outside.json`, **Settings → System → Reach from outside**, and the public port and trusted proxy in a new `settings.json`. L23 goes in first.

## What the person does

1. Opens **Reach from outside** and chooses Cloudflare.
2. Creates a Cloudflare account in the browser and verifies the email address. (OpenBook can't do this for them: creating accounts by API is documented for Cloudflare's partners only.)
3. Clicks **Connect to Cloudflare**, then **Allow** in the browser.
4. Chooses a web name (Choosing the name, below).
5. Chooses who it's for: customers' links only (the default), or staff too.
6. OpenBook makes the tunnel and addresses, installs the connector, tests it and shows the address.

## How it fits together

```
customer ─┐                                ┌─ pay.<name>   → 127.0.0.1:<public port>
          ├─ https ─ Cloudflare ═ tunnel ═ connector (office)
staff ────┘                                └─ books.<name> → 127.0.0.1:<ordinary port>, only if staff access is on
                                              anything else → 404
```

The connector (`cloudflared`) only makes outgoing connections, so the router and firewall stay closed. The two ports stay as they are: the public port answers customers' pages and nothing else (`security.md`, Public port).

## What Cloudflare's documentation says (read 2026-12-15), and what the trial showed

| Question | Answer |
|---|---|
| Can an open-source program offer **Connect**? | Yes. Public OAuth clients since June 2026; Authorization Code with PKCE (S256) and no secret. No device flow. |
| What must the project do once? | Register a client (name, logo, address, scopes) and prove a domain with a TXT record. Making it public can't be undone, and the verified domain can't be changed. |
| Can the browser come back to a program on the same computer? | **Yes**, tried 2026-12-15: `http://127.0.0.1:53682/callback`. Whether another port than the registered one works isn't tried. |
| Can the connection cover tunnels, DNS and buying names? | **Tunnels and DNS: yes**, tried 2026-12-15 with `account-settings.read zone.read dns.write teams-connectors.write offline_access`. Buying names: not known. |
| How long do its tokens last? | An hour (seen 2026-12-15), with a refresh token when `offline_access` is asked for. Revoking works at once. |
| Buying a name by API | Beta. Needs a payment method, a default contact and the registration agreement accepted in the dashboard. Some endings only. No refunds. `auto_renew` is **off** unless asked for; renewals can't be managed through the API yet. |
| Several addresses on one tunnel | Yes, each to its own local port, ending in a catch-all rule. |
| WebSockets (Blazor needs them) | On every plan. Idle ones are closed after an unstated time, and Cloudflare's restarts drop them. |
| Limits | A request must be answered within 125 s. 100 MB per upload is documented for Workers on the Free plan; assume it here until tested. |
| The connector | Apache-2.0, `.exe` and `.msi`. **Doesn't update itself on Windows.** |

## Choosing the name

A tunnel address works only for a domain that's in the same Cloudflare account. Pointing `books.example.com` at the tunnel from another DNS host isn't a supported route: adding only a subdomain needs Cloudflare's Enterprise plan, and keeping DNS elsewhere needs Business or Enterprise.

| Choice | Effect on an existing website and email | Offer it as |
|---|---|---|
| **A separate name for OpenBook** (`smithbooks.com`) | None | The recommended choice |
| **Move the existing domain's DNS to Cloudflare** (change its nameservers) | The site and mailboxes stay where they are, but every DNS record has to be copied first. A missed MX, SPF, DKIM or other record breaks email or the site. DNSSEC has to be off first. | Explained, with a link to Cloudflare's steps. OpenBook never changes nameservers and never edits a record it didn't make. |
| **Keep DNS where it is, and add one record** (Cloudflare for SaaS, on a separate name) | One added CNAME for `books`, and perhaps a TXT record | Only if C0 shows it works with a tunnel. 100 names are included on Free; payment details are asked for. |

A plain web forward from `books.example.com` to the separate name also leaves the site and email alone; the browser then shows the separate name. The guide mentions it.

## Safety rules

- **Customers only is the default.** Staff access is a second, separate question with its own explanation.
- **Staff access needs approved devices.** It can't be turned on while `DeviceRule` is `AnyDevice`. If no rule is set, the step sets one through `TrustedDeviceService.SetRuleAsync`, with its lock-out guard. Two-factor alone isn't enough here, since the sign-in page faces the whole internet.
- **Passkeys belong to an address.** One made at the office address doesn't work at `books.<name>`, so each person adds one there and an admin approves it. The page says so before staff access is turned on.
- **Say what Cloudflare can see.** It decrypts traffic on its way through. The step says this in plain words and offers Tailscale as the way that doesn't.
- **The visitor's address.** The connector is on loopback, already the trusted proxy. The last `X-Forwarded-For` entry should be the visitor as Cloudflare saw them; C0 checks that a made-up header can't change what OpenBook believes. Rate limits and the device rule both depend on it.
- **Ask for as little as possible, then let go.** The Cloudflare token lives in the helper's memory for the setup and is revoked at the end, never stored. Later changes ask for **Allow** again.
- **The tunnel's own key** can only run that tunnel. It's kept in a file only administrators and the connector's service can read, never on a command line, in `outside.json`, logs, exports or audit records.
- **Buying is always confirmed** with the exact name, first-year price, renewal price and "can't be refunded", on a page of its own. Automatic renewal is asked about there, since a lapsed name stops every link already sent.
- **Leave other things alone.** An address or tunnel OpenBook didn't make is reported, never replaced, as L23 does with ports.

## Steps

Sizes follow `ROADMAP.md` (S 0.5–1 M tokens, M 2–4 M, L 5–10 M).

| Step | What | Size | Needs |
|---|---|---|---|
| C0 | A trial that answers the open questions (**done** 2026-12-15) | S | A Cloudflare account and a spare name |
| C1 | The connector: packaged, installed as a service, updated (**done** 2026-12-15) | M | C0 |
| C2 | Connect to Cloudflare (**done** 2026-12-15) | M | C0 |
| C3 | Tunnel, addresses and the check (**done** 2026-12-15) | M | C1, C2 |
| C4 | Choosing and buying a name | S–M | C2 |
| C5 | Staff access (**done** 2026-12-15) | S–M | C3 |
| C6 | Guides and a run on a real PC | S | all |

Total: about 9–18 M tokens. C1–C3 with a name already in the account is the smallest useful release.

### C0 Trial

No product code. With a private client and a spare name, find out:

1. Whether `http://127.0.0.1:<port>` works as the return address, and whether the port can vary. If neither works: a static page on the project's website that hands the code to the helper (PKCE makes a seen code useless without the verifier).
2. Which scopes exist for tunnels, DNS, zones and buying names, and whether `state`, revoking and token lifetimes behave as expected.
3. Whether OpenBook works well through the tunnel: Blazor circuits left idle, a large upload, a long report, live pages after a dropped connection.
4. What OpenBook sees as the visitor's address, with and without a made-up `X-Forwarded-For`.
5. Whether a name on another DNS host works through Cloudflare for SaaS with a tunnel behind it.
6. Whether a new name's DNS zone is made by itself after buying.

**Stop here if** 1 has no workable answer or 2 lacks tunnels and DNS. The way left would then be a pasted API token, which is no easier than Tailscale.

**First half done 2026-12-15** (a private client, a real account and a spare name): questions 1 and 2 pass. The browser came back to the loopback address, the code was exchanged with PKCE and no secret, a tunnel with two addresses on two ports and a DNS record were made and deleted, and the revoked sign-in stopped working (403). In the dashboard the tunnel scope is **Cloudflare One Connectors**, Edit.

**Second half done 2026-12-15** (a made-up company on a Release publish, `cloudflared` 2026.12.0, both addresses on one tunnel for under an hour, everything removed afterwards): questions 3 and 4 pass.

- A live page stayed connected through ten idle minutes and answered in about 50 ms. With the connector off for 3 s and for 25 s it reconnected by itself and kept what was typed.
- A 9.3 MB attachment uploaded in 5 s (OpenBook's own limit is 10 MB, well under Cloudflare's).
- An answer taking 100 s arrived; one taking 135 s was cut off at 125 s with a 524. Anything that could run longer on a big company's books needs to run as a job.
- OpenBook saw the visitor's own address, and a made-up `X-Forwarded-For` didn't change it: one entry arrives, set by Cloudflare. `X-Forwarded-Proto` is `https`.
- Each address reached its own port; the sign-in page and API are 404 at the customers' address.

Learned for the build:

- **Give file rights by SID, never by name.** On a computer named like its user, `icacls … /grant NAME:F` gave the key file to the computer, and the connector couldn't read it.
- The connector answers 503 for a moment after starting, until it has fetched its rules: the check has to retry.
- A tunnel can be deleted only once its connections are gone: stop the connector first, then retry.
- The sign-in cookie is marked `secure` through the tunnel, but the antiforgery cookie isn't (ASP.NET Core's default). Set it to follow the request, as the others do, in C5 or before.

Still open: 5 and 6 (neither blocks C1–C3), the port varying, and a scope for buying names (C4).

### C1 The connector

- `cloudflared.exe` is fetched by `tools/package-desktop.ps1` at a pinned version and SHA-256, and put in the installer with its licence and an entry in the third-party notices.
- Its own Windows service with a low-privilege account, reading the key from its file, restarting after a failure, and starting without anyone signed in. If a `cloudflared` service exists already, OpenBook's uses another name.
- Updated with OpenBook's releases. Dependabot doesn't see it, so the release checklist has a line (`docs/admin/releasing.md`).
- Uninstalling OpenBook removes the service and key. The virus scan of the release covers the new file.

### C2 Connect to Cloudflare

- In the helper, which already opens the browser unelevated: PKCE, `state`, a listener on loopback for one request and at most ten minutes.
- `CloudflareClient` behind an interface, with fixed Cloudflare hosts only. Its answers are a new fuzz target and sample (`Fuzz/FuzzTests.cs`, `Seeds.cs`).
- If someone has several Cloudflare accounts they choose one. Refusing, closing the browser and an administrator who has blocked such apps each get their own message.

### C3 Tunnel, addresses and the check

- `OutsideSetup` is split into what's shared (settings, restart, `outside.json`) and a provider: Tailscale as now, Cloudflare new. `OutsideState` gets the provider, defaulting to Tailscale for existing files.
- Make the tunnel, its rules and the DNS records in an order that can be run again: each step looks for what an earlier try left. A failure says what was made and what wasn't.
- The existing connection check tells whether `pay.<name>` comes back to this OpenBook on the public port. A new name can take a while, so it waits and says so.
- **Stop access** removes the DNS records and tunnel (asking for **Allow** again). Without Cloudflare it can still stop the connector at once.
- The customers' address goes into links through the L23 button, audited.

### C4 Choosing and buying a name

- List the domains already in the account; or search, show prices, confirm and buy. If the payment method, contact or agreement is missing, open the right dashboard page and wait.
- If buying by API isn't covered by the connection or is still too limited, open Cloudflare's own page for it and carry on once the name appears. This is the first version if C0 is unsure.

### C5 Staff access

- The rules above; `books.<name>` to the ordinary port; the page lists who has an approved passkey at that address.
- Before building: a fresh look at everything anonymous on the ordinary port, the sign-in rate limits and the threat model, since L23 was designed so this port never faces the internet.

### C6 Guides and a real run

- `docs/user-guide/08-users-and-backups.md`, `docs/admin/windows-server.md`, `docs/admin/remote-access.md` (which way suits whom) and the threat model.
- On a Windows PC with a new Cloudflare account: from nothing to a working address, a restart with nobody signed in, an update and an uninstall. Ideally done by someone who hasn't seen it before.

## Costs

For each company: the name (roughly $10–15 a year for a common ending; the purchase page has the real price). The tunnel itself is expected to fit Cloudflare's free plan. For the project: a domain to verify (it can't be `github.io`, whose DNS isn't ours) and keeping the client registered. Confirm the free plan's terms for this use in C0.

## Compared with the other ways

| | Cloudflare (this) | Tailscale (L23) | Paired apps |
|---|---|---|---|
| Staff install something | No | Yes | Yes |
| Works for customers' links | Yes | Yes (Funnel) | No |
| The middle can read traffic | Cloudflare could | No | No |
| Staff sign-in page on the internet | Yes, if staff access is on | No | No |
| The project runs a service | No | No | A small meeting point and relay |
| State | Proposed | Built, untested on a real account | Idea only |

They can live side by side: Cloudflare for customers' links and Tailscale for staff gives the simplest links and the most private sign-in.

## Decisions for the owner

1. Build it at all, or first see how L23 does with real people?
2. Offer staff access (C5), or customers' links only?
3. Which domain represents the project to Cloudflare? It can't be changed later.

## Sources

All at `developers.cloudflare.com`: `/fundamentals/oauth/create-an-oauth-client/`, `/changelog/post/2026-06-03-public-oauth-clients/`, `/tenant/get-started/`, `/registrar/registrar-api/`, `/dns/zone-setups/full-setup/setup/`, `/dns/zone-setups/partial-setup/`, `/dns/zone-setups/subdomain-setup/`, `/cloudflare-for-platforms/cloudflare-for-saas/plans/`, `/fundamentals/reference/connection-limits/`, `/workers/platform/limits/`, `/network/websockets/`, `/fundamentals/reference/http-headers/`; and under `/cloudflare-one/networks/connectors/cloudflare-tunnel/`: `routing-to-tunnel/dns/`, `downloads/`, `do-more-with-tunnels/local-management/configuration-file/`. The return address on loopback: `ubitools.com/cloudflare-oauth-client/` (third party).
