# OpenBook Server for Windows

For an office where several people work on the books and one Windows computer can stay on. The other computers need nothing installed: they open OpenBook in a browser. It's the same program as [OpenBook Desktop](desktop.md), from the same installer, run as a Windows service. For a Linux server, or a server people reach over the internet, use the [Docker image with PostgreSQL](server.md) instead.

## Installing

On the computer that will keep the books (Windows 10 or later, or Windows Server 2016 or later, 64-bit):

1. Run `OpenBook-Setup-<version>.exe` and choose **Several people on our network**. Windows asks for an administrator. (The installer isn't code-signed yet, so SmartScreen may warn first: **More info → Run anyway**.)
2. When this person keeps a company with OpenBook Desktop here, the installer offers to bring it to the server. Quit OpenBook Desktop first (its tray icon → **Quit OpenBook**).
3. The last page gives the address for the other computers, such as `http://office-pc:5190`, and opens OpenBook. A new server shows **Set up your company** with the setup code filled in.
4. Add people under **Settings → Users and invitations**, and bookmark the address on their computers.

**OpenBook Server** in the Start menu opens it again. **Settings → System** shows the address whenever you need it, also by number (`http://192.168.1.20:5190`) for phones and other devices that don't find the computer by name.

Keep the computer on and awake while people work: in Windows **Settings → System → Power & sleep**, set **Sleep** to **Never** when plugged in. OpenBook starts with Windows, before anyone signs in, and Windows starts it again if it stops unexpectedly.

### If another computer can't open it

- **The network is "Public" in Windows.** The installer lets in computers on private and domain networks only. On the server: **Settings → Network & Internet**, the connection's properties, **Private**. Don't do that on a café's or a hotel's network.
- **The name isn't found.** Use the address by number from **Settings → System**. Ask for a fixed address for the server in the router (a DHCP reservation), or it may change.
- **Another firewall.** Some antivirus programs have their own: allow incoming TCP on port 5190.

## What the installer sets up

| What | Where |
|---|---|
| Program | `C:\Program Files\OpenBook Server` |
| Company file, backups, keys, logs, add-ins, settings | `C:\ProgramData\OpenBook` |
| Service | `OpenBook` ("OpenBook Server"), starts with Windows, runs as `NT SERVICE\OpenBook` |
| Firewall rule | "OpenBook Server": incoming TCP on its port, private and domain networks |
| Start menu | **OpenBook Server** (its address) and **OpenBook Server - Reach from outside** (below) |

Only administrators, Windows itself and the service can open `C:\ProgramData\OpenBook`. If that folder was there before and an administrator didn't make it, the installer refuses to use it.

The port is 5190, or the next free one when something else already uses it on a first install. A new install's `settings.json` also has a public port for customers' pages (8081, or the next free one) and `127.0.0.1` as the one proxy OpenBook believes. Neither opens anything: the firewall rule lets other computers reach the ordinary port only. They're there so a tunnel on this computer (below) works without editing the file.

The installer asks **Will anyone use OpenBook away from this office?** Either "Yes" answer offers to start **OpenBook Server - Reach from outside** on its last page; the answer changes nothing else.

Unattended: `OpenBook-Setup-<version>.exe /VERYSILENT /SUPPRESSMSGBOXES /ALLUSERS`, with `/PORT=5200` for another port and `/BRINGDESKTOP=1` to bring in the person's Desktop company (both on a first install only). `/OUTSIDE=staff` or `/OUTSIDE=customers` only answers the question above: the helper needs a person, so a silent install never starts it. Without `/ALLUSERS` it installs OpenBook Desktop. Exit code 20 means the program is in place but the server couldn't be set up as asked (`/LOG=<file>` says why). The setup code is then in `C:\ProgramData\OpenBook\setup-code.txt`, until the company is set up.

## How many people

The company file is SQLite: one person's save waits while another's finishes, which takes hundredths of a second. Measured on 2026-11-27, on a fast desktop computer with a company of two years and 3,700 invoices. Each person opened two pages and saved an invoice every nine seconds or so, for a minute or more: a much busier pace than people keep. The ranges are two runs.

| People at that pace | Pages (95% within) | Saves (95% within) | Refused saves |
|---|---|---|---|
| 5 | 0.09–0.17 s | 0.04–0.18 s | none |
| 20 | 0.11–0.22 s | 0.03–0.08 s | none |
| 40 | 0.12–0.19 s | 0.03–0.04 s | none, of 420 or more |

With 20 people saving invoices one after another without a pause, none was refused either, and 95% of saves took under half a second. Invoices and other documents saved at the same moment take numbers in turn, so two never get the same one. So do customer payments, bills, bill payments, bank entries, deposits and journal entries: none of them is refused because another took its entry number.

So an office of 20 is no strain. For many more, or for people working over the internet, use [PostgreSQL](server.md); `OpenBook.Web.exe move-to-postgres` moves the company there.

## Backups

On from the start: every day from noon into `C:\ProgramData\OpenBook\Backups`, the last 14 kept. That folder is on the same computer as the books, so also do one of these:

- **Settings → Backups → Save to → Online storage (Amazon S3 and similar)**, or
- another folder there, such as a second drive. The service needs permission to write to it: `icacls "D:\OpenBook backups" /grant "NT SERVICE\OpenBook:(OI)(CI)M"`. On a network share it goes as the computer's own account, so a share on another computer works only in a Windows domain, or
- have your usual backup program copy `C:\ProgramData\OpenBook\Backups`.

Keep a copy of `C:\ProgramData\OpenBook\keys` as well, as private as the backups: stored passwords, bank connections, vendors' and employees' bank account numbers, employees' Social Security numbers and two-factor sign-in can't be read without it.

Before an update changes the company file, a `pre-upgrade-…` copy goes into `Backups` too (the last three are kept).

## Updates

OpenBook checks GitHub for a newer release once a day, sending nothing but its version, and says so on **Settings → System → Updates** with a link to the new installer. Run it on the server computer and choose **Several people on our network** again. It stops OpenBook for a minute or two, updates it and starts it again; the books and settings stay. Tell people first: typing they haven't saved is kept only on the forms that offer it back. **Stop checking automatically** on the same page turns the check off.

The service doesn't install updates by itself: its account has no rights to change programs, on purpose.

## HTTPS

OpenBook Server speaks plain HTTP on the office network: passwords and the books can be read by someone able to listen in on it. On a wired network, or Wi-Fi only your people use, many offices accept that. It isn't good enough for guest Wi-Fi shared with strangers, and **never** forward the port from your router to the internet.

These need HTTPS, or work only in a browser on the server itself at `localhost`: passkeys, installing OpenBook as an app from the browser, and offline capture on phones. Single sign-on and Microsoft mail need it too, when the provider refuses an address without it.

- **A virtual private network with certificates**, such as Tailscale, gives HTTPS and reaches people at home too, without opening anything to the internet.
- **Your own certificate** (`.pfx`), in `C:\ProgramData\OpenBook\settings.json`:

  ```json
  {
    "OpenBook": {
      "WindowsServer": { "Port": 5190, "Address": "https://books.example.com:5190" }
    },
    "Kestrel": {
      "Endpoints": {
        "Https": {
          "Url": "https://*:5190",
          "Certificate": { "Path": "C:\\ProgramData\\OpenBook\\books.pfx", "Password": "…" }
        }
      }
    }
  }
  ```

  Put the certificate in the folder, so only the service can read it, and restart the service. Change the Start menu shortcut's address by hand.

## Reaching it from outside the office

**OpenBook Server - Reach from outside** (Start menu, as an administrator) does it step by step, with Tailscale, for someone who has never set up a network. Each step says what it's for, checks what it can, and says what's wrong:

1. **What this does**, and whether customers open links or pay online too (tick it or not).
2. **A Tailscale account**: free for a small office. Use a work address, not a person's own, and read what Tailscale can and can't see.
3. **Tailscale on this computer**: install it from Tailscale's page and sign in; the helper checks.
4. **Name and HTTPS**: the computer's and the tailnet's names go into public certificate logs once HTTPS is on, so the helper shows them and how to change them first; then turn on HTTPS on Tailscale's DNS page.
5. **Connect OpenBook**: adds the public port and the trusted proxy to `settings.json` if they're missing (keeping the old file as `settings.json.bak`, and restarting OpenBook once), turns on Tailscale's **Run unattended** so it works while nobody is signed in to Windows, and runs `tailscale serve --bg --https=443 http://127.0.0.1:<port>` for your own people. With customers ticked, `tailscale funnel --bg --https=8443 http://127.0.0.1:<public port>` publishes the customers' door only. When Tailscale wants something allowed first (HTTPS, or Funnel), its page opens.
6. **What's next**: the two addresses, and **Open OpenBook at the new address**, which goes to **Settings → System → Reach from outside** to finish there: customers' links, passkeys and approved devices, and the check.

It never replaces something else already published at those Tailscale ports: it says what's there and stops. Run it again to check, to add or take away customers, or to stop reaching OpenBook from outside (on its first page). It runs these commands, which an administrator can also run by hand from `C:\Program Files\OpenBook Server`: `OpenBook.Web.exe outside-status`, `outside-connect [--customers]` and `outside-disconnect`.

### With only a browser, through Cloudflare

The helper's first page asks **How should people reach OpenBook?**: **Cloudflare Tunnel: everyone uses only a web browser, at a web name you own** uses a Cloudflare account of your own instead of Tailscale. Tick who needs it: customers, your own people, or both. Each gets an address on your web name, such as `https://pay.smithbooks.com` and `https://books.smithbooks.com`, and nobody installs anything. You can also use Cloudflare for customers and Tailscale for your own people.

1. **A Cloudflare account**: free, with a business address rather than a person's own. Turn on its two-factor sign-in.
2. **A web name** in that account. OpenBook doesn't buy or sell web names and never asks for payment details: get it yourself on Cloudflare's website (**Domain registration → Register domains**, roughly $10 to $15 a year; leave automatic renewal on) and wait until Cloudflare shows it as **Active**. A name just for OpenBook is safest. Using a name your website or email already has means moving all its DNS to Cloudflare first, where a record missed on the way can stop your email. OpenBook never does that for you.
3. **Your web name**: type it, such as `smithbooks.com`, and the names in front (**pay** and **books** unless you change them).
4. **Connect to Cloudflare**: your browser opens Cloudflare's own page for its connector. Choose the same web name in its list and press **Authorize**. OpenBook makes one tunnel and a DNS record for each address, starts the connector, checks that they come back to it, and deletes the sign-in file Cloudflare gave this computer. Changing or stopping it later asks you to sign in again the same way.
5. In OpenBook, **Settings → System → Reach from outside** puts the address into customers' links and checks it.

What to know:

- **The ordinary port is never connected.** Customers' address goes to the public port: their pages and payment webhooks, nothing else.
- **Your own people's address goes to a door of its own**, the outside port (`OpenBook:OutsidePort` in `settings.json`, 8082 or the next free one, reachable only from this computer). It has the sign-in page, so anyone on the internet can find it, and it's stricter than the office's:
  - An approved device is always needed, whatever the trusted devices rule says. Someone with only a password can add a passkey and wait, and nothing else. Approve a device only when you know whose it is. Where a computer can't make a passkey, an administrator can let a password with a two-factor code in as well: **From the internet, also accept a password with a two-factor code** under **Trusted devices**.
  - Wrong passwords from the internet are counted apart, so nobody out there can lock your people out in the office.
  - An API key works only with an address list on it. First-time setup and the health probe aren't there.
- **The first device is approved from the office**: sign in at the new address, add a passkey, then approve it at OpenBook's usual address under **Settings → Sign-in and two-factor → Trusted devices**.
- **Cloudflare decrypts what passes through it**: customers' pages, and with your own people connected, the pages of your books they open and the passwords they type. If that isn't acceptable, use Tailscale.
- Through Cloudflare, an upload can be at most 100 MB and a page has to answer within about two minutes. Restore a large backup in the office.
- **The connector** is Cloudflare's own `cloudflared.exe`, installed with OpenBook and updated with it. It runs as the Windows service **OpenBook Server - customers' links** (`OpenBookConnector`), under an account that can read its own files in `C:\ProgramData\OpenBook` (`connector-tunnel.json` and `connector.yml`, or `connector-key.txt` for a tunnel made by hand) and nothing else of OpenBook's. It only makes outgoing connections, to port 7844: allow that if your firewall restricts what goes out.
- **Run the helper again** to check and repair it, or to stop it. Untick customers or your own people to take away their address only. **Stop using Cloudflare** signs in again and removes the addresses and tunnel from Cloudflare. Where Cloudflare's sign-in doesn't let OpenBook delete an address, it names the record for you to delete on the web name's **DNS → Records** page. **Stop only this computer's connector** closes it at once without signing in, and leaves those for you to delete. Uninstalling OpenBook Server removes the connector and its key, but not what's at Cloudflare.

If you made a tunnel at Cloudflare yourself, `OpenBook.Web.exe outside-connector-install --key-file <file>` starts the connector with its key (as an administrator). Point the tunnel at `http://127.0.0.1:<public port>`, never the ordinary port. For your own people, give `OpenBook:OutsidePort` a free port and point a second address at that.

For WireGuard, a router's VPN or your own proxy, follow the [remote access guide](remote-access.md).

**By hand, or without Tailscale.** Don't forward the port from the router. Give them a VPN to the office (Tailscale, WireGuard or your router's own), and consider letting only approved devices sign in from outside: **Settings → Sign-in and two-factor → Trusted devices**, with the office's network (such as `192.168.1.0/24`) as a trusted network. In the office anyone signs in as before; from elsewhere only a passkey an administrator has approved gets in. Passkeys need HTTPS, and work only at the address they were made at, so use one name for the server everywhere. More in the server guide's [Reaching OpenBook from the internet](server.md#reaching-openbook-from-the-internet) and, step by step, the [remote access guide](remote-access.md). For customers' links and payment webhooks from outside, point a tunnel or HTTPS proxy at the public port only (`"OpenBook": { "PublicPort": 8081 }` in `settings.json`; a new install has it): it answers customers' pages and nothing else. If nobody can sign in any more, `reset-password --allow-any-device` (under Commands) lets any device in again.

## Settings

`C:\ProgramData\OpenBook\settings.json`, opened as an administrator (Notepad → **Run as administrator**). Any OpenBook setting can go in it, as JSON (`"OpenBook": { "Alerts": { "To": "…" } }`; the list is in [the server guide](server.md#settings-worth-knowing)). Restart the service afterwards: **Services → OpenBook Server → Restart**, or `net stop OpenBook` and `net start OpenBook`.

- `OpenBook:WindowsServer:Port`: the port. Change it in the firewall rule too, or run `OpenBook.Web.exe install-service` (below), which does.
- `OpenBook:WindowsServer:Address`: the address **Settings → System** and invitations give, when it isn't the computer's name and port.

The database, backup and key folder settings are ignored: they're always in `C:\ProgramData\OpenBook`.

## Commands

From a command prompt opened with **Run as administrator**, in `C:\Program Files\OpenBook Server`. Those marked * need the service stopped first (`net stop OpenBook`, then `net start OpenBook`), and refuse otherwise. With several companies (Settings > Companies, kept in `C:\ProgramData\OpenBook\Companies`), a command works on the company that was open last; add `--company "<name>"` for another one. The service always opens the company that was open last.

- `OpenBook.Web.exe reset-password <username>`: a forgotten password (`--clear-two-factor`, `--restore-admin`, `--allow-any-device`).
- `OpenBook.Web.exe verify-audit`: checks that the audit trail is as it was written.
- `OpenBook.Web.exe restore-backup <file>`\*: a backup too large for the Backup page.
- `OpenBook.Web.exe bring-desktop-company [--from <file>] [--keys <folder>]`\*: brings a company from OpenBook Desktop into a server that has none yet. The defaults are the person's own `Documents\OpenBook\openbook.db` and `%LOCALAPPDATA%\OpenBook\keys`; give both for another person's, or for copies from another computer. An encrypted file's key goes in `settings.json` first (`"OpenBook": { "EncryptionKey": "…" }`).
- `OpenBook.Web.exe move-to-postgres …`\*: moves the company to a PostgreSQL server ([Moving a desktop company in](server.md#moving-a-desktop-company-in); the keys are in `C:\ProgramData\OpenBook\keys`).
- `OpenBook.Web.exe encrypt-database`\*, `decrypt-database`\*, `rekey-database`\*, `rekey-secrets`\*: as in [the server guide](server.md), with the key in `settings.json`. `rekey-secrets` does every company at once, since they share the keys folder.
- `OpenBook.Web.exe outside-status`, `outside-connect [--customers]`, `outside-disconnect`: what **OpenBook Server - Reach from outside** runs (above). Each answers in one line of JSON. Its Cloudflare commands need its window; `outside-connector-install --key-file <file>` doesn't (above).
- `OpenBook.Web.exe install-service`: puts the service, the folder's permissions and the firewall rule right, and starts it. `stop-service` and `remove-service` are what the installer uses; `remove-service` leaves the books.

## Moving to another computer

Stop the service and copy the whole of `C:\ProgramData\OpenBook` somewhere safe. Install OpenBook Server on the new computer without setting up a company, `net stop OpenBook`, put the copied files into its `C:\ProgramData\OpenBook` as an administrator, run `OpenBook.Web.exe install-service` (which gives the service its permissions to them), and open it. Then uninstall it on the old one.

## Uninstalling

Windows **Settings → Apps → OpenBook Server**. The service, the firewall rule and the program go; `C:\ProgramData\OpenBook` stays, with your books, until you delete it.

## If it doesn't start

The newest file in `C:\ProgramData\OpenBook\logs` says why: look for the line that starts `OpenBook stopped:`. Without one, look in Windows **Event Viewer → Windows Logs → Application**. Most often another program uses its port: change it as above. The other reasons, and what to do:

- **The company file is damaged** (after a power cut or a failing disk, say). OpenBook doesn't open it and doesn't change it. Put back your newest backup: `net stop OpenBook`, then from a command prompt opened with **Run as administrator**, in `C:\Program Files\OpenBook Server`, `OpenBook.Web.exe restore-backup "C:\ProgramData\OpenBook\Backups\<newest file>"`, then `net start OpenBook`. The damaged file is kept in `Backups` as `pre-restore-…-unreadable.openbook.db`. If the company file is encrypted, give the command the same `OpenBook:EncryptionKey` OpenBook has (`--OpenBook:EncryptionKey=…` before the file): without it, the command can't tell an encrypted file from a damaged one and changes nothing. Anything entered after that backup was made has to be entered again.
- **The books were updated by a newer version**: someone went back to an older installer after an update. Run the newer installer again. To stay on the older version, put back the books from before the update, the newest `pre-upgrade-…` file in `Backups`, with `restore-backup` as above; anything entered since the update is then lost.
- **An update of the company file was cut short** (a power cut, say). The service goes on with it at the next start. When it can't, the line says `OpenBook couldn't finish updating the company file` and gives the command that puts the copy from before the update back; run it as for a damaged file above, then `net start OpenBook`. Nothing is lost: nobody could enter anything after that copy was made, and it's kept until the update has finished, however often the service starts. Stopping the service in the middle of an update waits for it to finish.
- **OpenBook may not write to the company file.** It's read-only, or the service's account has lost its rights to the folder (a file copied in from elsewhere). Clear **Read-only** in the file's Properties, run `OpenBook.Web.exe install-service`, which puts the permissions right.
- **There isn't room for the copy before an update.** Nothing was changed. Free up space on the drive with `C:\ProgramData\OpenBook` (the message says how much the copy needs), then `net start OpenBook`.

A full disk while OpenBook runs stops every save: people see "The disk OpenBook keeps the company file on is full", and the scheduled backup fails. OpenBook emails the admins each day while the drive has less than 1 GB free, or less than twice the company file when that's bigger.

## Testing the installer

`tools/test-server-install.ps1` installs, checks, updates and uninstalls it on a computer that can be thrown away. The **Installer** workflow (`.github/workflows/installer.yml`) runs it on GitHub when the installer or what it uses changes.
