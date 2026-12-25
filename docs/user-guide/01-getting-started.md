# Installing and starting OpenBook

OpenBook runs as a small web server. You start it on a computer (your own, or a server for the whole office), then use it from a web browser. Nothing is sent to anyone else: your books live in a single *company file* on that computer, or in a PostgreSQL database if you choose one.

## Choose how to run it

| You are… | Run it | Your data is in |
| --- | --- | --- |
| One person on one Windows computer | **OpenBook Desktop**: download the installer from the [releases page](https://github.com/TronMach/openbook/releases) | `Documents\OpenBook\openbook.db`, a single file |
| One person on another computer | From source with .NET, or the Docker image with SQLite | `openbook.db`, a single file |
| A team in one office, with a Windows computer that stays on | **OpenBook Server for Windows**: the same installer | `C:\ProgramData\OpenBook\openbook.db`, a single file |
| A team working over the internet, or with a Linux server | Docker Compose with PostgreSQL, on a server | A PostgreSQL database |

You can start with the single file and move to a server later.

### On Windows

Download `OpenBook-Setup-<version>.exe` from the [releases page](https://github.com/TronMach/openbook/releases) and run it. It asks **Who will use OpenBook?**

- **Just me, on this computer** installs OpenBook Desktop. It needs no administrator.
- **Several people on our network** installs OpenBook Server for Windows, which needs an administrator. This computer keeps the books and stays on; everyone else opens OpenBook in their browser, with nothing to install. If you already keep a company with OpenBook Desktop on this computer, the installer offers to bring it along. Its last page gives the address for the other computers, such as `http://office-pc:5190`, and opens OpenBook to set up your company. Then invite people under **Settings → Users and invitations**.

The installer also asks **Will anyone use OpenBook away from this office?** If people will work from home, or customers will open invoice links or pay online, choose one of the **Yes** answers. At the end, the installer offers to start **OpenBook Server - Reach from outside**, a helper that takes you through it step by step with Tailscale, a free private network for your own devices, so OpenBook's sign-in page is never on the open internet. You can start the helper later from the Start menu too. Chapter 8 ("Reaching OpenBook from outside") has the rest.

Whoever looks after the computer will find more in `docs/admin/windows-server.md`: backups to another place, updates, and what to do when another computer can't open the address.

#### Before you run the installer

OpenBook doesn't have a code signing certificate yet, so Windows can't tell who made the installer and may show **Windows protected your PC** with an unknown publisher. Check the file first:

1. **Get it only from the releases page**, not from a copy on another site.
2. **Read its virus scan.** Releases link a report from [VirusTotal](https://www.virustotal.com), which checks the installer with about 70 antivirus engines, in their notes. A scan finds known threats; it can't prove that any program is safe. New installers without a certificate are sometimes flagged by mistake, so if an engine flagged it, read the report before deciding. If the notes have no scan, you can send the file to VirusTotal yourself.
3. **Compare its SHA-256.** Open PowerShell and run the line below with your file's name. Capitals aside, the hash it prints should match the one beside the file under **Assets** on the releases page.

```powershell
Get-FileHash "$HOME\Downloads\OpenBook-Setup-<version>.exe"
```

When it all agrees, run the installer and choose **More info**, then **Run anyway**. Updates that OpenBook downloads itself don't show this warning.

### On your own computer (from source)

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). In the OpenBook folder, run:

```bash
dotnet run --project src/OpenBook.Web
```

The first start creates `openbook.db` in `src/OpenBook.Web`, the folder the project runs in. Open the address it prints (usually `http://localhost:5135`) in your browser.

### With Docker, single file

Each release has a ready-made image. Use the newest version from the [releases page](https://github.com/TronMach/openbook/releases) in place of `1.2.0`:

```bash
docker run -d --name openbook --restart unless-stopped -p 127.0.0.1:8080:8080 -v openbook-data:/data ghcr.io/tronmach/openbook:1.2.0
```

Then open `http://localhost:8080`. It runs in the background and starts again with the computer. The setup page asks for a setup code, which `docker logs openbook` shows. Only this computer can open it; for other people, set it up as below, with HTTPS. The company file is kept in the `openbook-data` volume, so it survives restarts and upgrades.

### On a server, with PostgreSQL

The repository's `docker-compose.yml` starts OpenBook and PostgreSQL 17 together:

```bash
docker compose up -d
```

Before you do, put two long random passwords in a file named `.env` beside `docker-compose.yml`: one for the database's administrator (`POSTGRES_PASSWORD`) and one for OpenBook's own login (`OPENBOOK_DB_PASSWORD`). Leave `docker-compose.yml` itself as it is, so updates go smoothly. The [server guide](../admin/server.md) has the commands. Then `docker compose logs openbook` shows a **setup code**, which the setup page asks for, so only whoever runs the server can set up the company. Open `http://localhost:8080` on the server (a server with no screen of its own: the server guide shows how to open it from your computer through SSH). Other computers reach it through an HTTPS reverse proxy, such as Caddy, nginx or Traefik, on the server.

> In-app backups (see [People, backups and safety](08-users-and-backups.md)) work with the single company file. With PostgreSQL, back up the database with `pg_dump`.

## Set up your company

The first time you open OpenBook it shows **Set up your company**. On OpenBook Server it first asks for the **Setup code**; OpenBook Desktop doesn't. With Docker it's in the server's log (see above). On Windows the installer opens the page with the code filled in; afterwards it's in `C:\ProgramData\OpenBook\setup-code.txt` on the server, which an administrator can open. Then fill in three parts: what the business is and uses, your sign-in, and details you can usually leave as they are.

**Moving from QuickBooks or another program?** Before filling anything in, open **Moving from QuickBooks or another program?** at the top of the page, choose your export under **Export from**, pick the file and select **Read the file**. OpenBook fills in the company details it finds (name, legal name, address, phone, email, fiscal year, currency, and the legal structure from QuickBooks Desktop's tax form) and says what the file holds. QuickBooks Desktop qbXML files with a company query, QuickBooks Online files with CompanyInfo and GnuCash books carry these details; IIF and CSV exports don't, so type them in. The button then reads **Create company and import**: the company is created and everything in the file is imported with it, or, if any row has a problem, nothing is created and the problems are listed. See [Moving in](24-moving-in.md#importing-the-history) for what to export.

**1. Your business**

- **Company name** is what appears on screens.
- **What do you sell?** (services, products or both), **I keep products in stock and want them counted**, **I charge sales tax** and **I pay employees**: these decide what the menus and the home page show (no Inventory menu without stock; sales tax and adding employees as the first steps under **Getting started** when you said yes). In the simple view they also set up your chart of accounts for you (see below); in the full view you choose a starter chart on the next page instead. Change them later under **Settings → Company details → What your business uses**.

**2. Your sign-in**

Choose a username and a password of at least 12 characters that isn't one of the common ones (OpenBook refuses those, such as `password1234`; a few unrelated words make a good one). This first person is an administrator and can add everyone else later.

**3. Details you can leave as they are**

These start at sensible choices and are folded shut; open them to change any. If one of them needs fixing when you select **Create company**, the part opens by itself.

- **Legal name** (optional) is for forms.
- **Legal structure** (sole proprietor, partnership, corporation, nonprofit and so on) picks the starter chart of accounts and the tax form your accounts are mapped to. If you leave it at sole proprietorship and choose the **Nonprofit** menu below, the company is set up as a nonprofit.
- **Which menu suits your work?** picks an *edition*: General, Professional services, E-commerce, Nonprofit, Trucking or Wholesale. It only changes the order of the menu and the home page shortcuts; every feature stays available. You can change it later in **Settings → Company details**.
- **How should OpenBook look?** picks the view people start with: the *simple view* (a short menu bar by task and a home page that walks through each step, suggested when one person runs the business) or the *full view* (every area in the menu). Both work on the same books, and anyone can switch at any time. See [The simple view](28-simple-view.md).
- **When do you count income and expenses?**: when you send the invoice or get the bill (accrual), or when the money comes in or goes out (cash). Reports start on this basis, and each can show the other; it can be changed under **Settings → Company details**. Many small businesses file on cash; ask your tax adviser if you aren't sure.
- **Region** sets how dates look on invoices, statements and emails. It starts at your browser's region.
- **Time zone** is where the business is. It starts at your browser's time zone (a server, especially one in Docker, usually runs on UTC, which would make "today" turn over in the evening). It decides which day "today" is for new documents, what's overdue, when the scheduled jobs run, and the times shown on pages. You can change it later under **Settings → Company details**.
- **Fiscal year starts in**: the first month of your financial year. Most small businesses use January.
- **Home currency**: a three-letter code such as `USD`. **This can't be changed later.** OpenBook keeps books in one currency.
- **Email, phone and address** are optional; the address is printed on invoices.

Select **Create company**. You're signed in and taken to the **Chart of accounts** page, which offers starter charts, or, after an import, shows the accounts that came in. In the simple view (without an import) the starter chart for your legal structure is set up for you, trimmed to what you sell (no product sales or cost of goods sold for a services business, an Inventory Asset account when you keep stock), and you go to the home page, where **Set your sales tax rate** is the first step if you said you charge it. The home page has a **Getting started** list that ticks off each step as you do it. On OpenBook Desktop, backups are already on, to a folder beside your books; its last step, **Keep backups off this computer**, is ticked once they go to another drive or a cloud-synced folder. The usual order is:

1. Pick a chart of accounts ([chapter 3](03-chart-of-accounts.md)).
2. Enter opening balances, if you're moving from other books.
3. Add customers, vendors and products and services, by hand or by importing a CSV file.
4. Start entering invoices, bills and bank transactions.

If you're moving from QuickBooks, GnuCash, Xero, Wave or FreshBooks, see [Moving in](24-moving-in.md): you can bring in your accounts, names and transactions at once with **Settings → Move in from another program**.

## Signing in and out

Go to OpenBook's address and sign in with your username and password, or with **Sign in with …** when your company uses single sign-on (see [Single sign-on](08-users-and-backups.md#single-sign-on)). You stay signed in on that browser while you keep using it; after 8 hours without activity, or 12 hours after you signed in however busy you've been, you're asked to sign in again. **Sign out** is in the menu under your username, at the right of the top bar. Closing the browser signs you out too: on OpenBook Desktop, OpenBook itself keeps running (its icon stays by the clock), and opening it again from the Start menu asks you to sign in, unless you ticked **Keep me signed in on this computer** when you last signed in. That box is on OpenBook Desktop's sign-in page only. Ticked, you stay signed in for 30 days from the last time you used OpenBook, until you select **Sign out** or your password changes; leave it off when other people use the computer with your Windows account. Every 90 days OpenBook asks for the password once more, however often you use it, and with two-step sign-in it asks again whenever the code is due. **Sign out** ends it in every browser where you ticked the box, not only the one you sign out of. [Desktop or Server](08-users-and-backups.md#desktop-or-server) says more about the icon, quitting and updates.

Select your username in the top bar, then **Password and sessions**, to change your password. The same page lists every browser and device signed in as you, with when each was last used. You can sign out any one of them, or **Sign out all other sessions** if you think someone else has your password. Changing your password signs out every other session too.

### Forgotten password

If another administrator can sign in, they can reset your password on the **Users** page. If nobody can, someone with access to the computer that runs OpenBook can reset it from the OpenBook folder:

```bash
dotnet run --project src/OpenBook.Web -- reset-password yourname
```

On OpenBook Desktop, right-click OpenBook's icon by the clock and choose **Reset password…**: pick your username, type the new password twice and select **Reset**, and the sign-in page opens. Without the icon (OpenBook isn't running, or it was started some other way), quit OpenBook if it's running, open **Command Prompt** and run this, with your username in place of `yourname`. The sign-in page shows the same line under **No icon by the clock?**, with the folder OpenBook is installed in:

```bat
"%LOCALAPPDATA%\Programs\OpenBook\OpenBook.Web.exe" reset-password yourname
```

Then start OpenBook again from the Start menu.

It asks for the new password twice. Add `--clear-two-factor` to turn off their two-factor sign-in as well, for someone who has also lost their phone and recovery codes. Add `--restore-admin` to make them an active administrator, when nobody else can.

### Two-factor sign-in

With two-factor sign-in, signing in takes your password and a 6-digit code from an authenticator app on your phone, so a stolen password isn't enough. See [Two-factor sign-in](08-users-and-backups.md#two-factor-sign-in).

## Upgrading

OpenBook Desktop looks for new versions by itself and offers to install them from its tray icon and **Settings → System**, backing up first.

OpenBook Server for Windows looks too, and links to the new installer on **Settings → System**: run it on the server computer and choose **Several people on our network** again.

OpenBook with Docker and PostgreSQL updates by checking out the new release and running `docker compose up -d`, which downloads the new version ([server guide](../admin/server.md#updates)).

Otherwise, stop OpenBook, get the new version, and start it again. It updates the company file or database on start-up. Take a backup first; it's one click on the **Backup & restore** page.
