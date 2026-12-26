# OpenBook

Open-source bookkeeping for small businesses and nonprofits, in your browser, with your books in a file or database you control. Invoices and estimates, bills and payments, banking and reconciliation, inventory, sales tax, projects and time, fixed assets, payroll (a preview: federal taxes and Georgia, North Carolina, South Carolina, Alabama, Illinois, Virginia, Arizona and the states with no income tax), budgets and reports, with a full audit trail and a ledger that always balances.

OpenBook comes in two installs of the same program:

- **OpenBook Desktop** for one computer: a Windows installer, the company file in your Documents folder, daily backups, and an icon in the system tray. A **simple view** with a menu bar by task and a step-by-step home page suits a business one person runs.
- **OpenBook Server** for several people. In an office with a Windows computer that stays on: the same installer, run as a Windows service that everyone opens in their browser. On Linux or over the internet: a Docker image, with PostgreSQL, behind your own HTTPS proxy.

Moving in from QuickBooks Desktop or Online, GnuCash, Xero, Wave or FreshBooks is built in.

## Getting it

- **Windows:** download `OpenBook-Setup-<version>.exe` from [Releases](https://github.com/TronMach/openbook/releases) and run it. Choose **Just me** (it installs for your Windows user, without administrator rights) or **Several people on our network** ([OpenBook Server for Windows](docs/admin/windows-server.md)). The installer isn't code-signed yet, so Windows may warn before it runs: [check the download](#checking-the-download), then **More info → Run anyway**.
- **Docker:** `docker compose up -d` with the included `docker-compose.yml`, after putting two passwords in a `.env` file beside it. See [docs/admin/server.md](docs/admin/server.md).
- **From source:** install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then `dotnet run --project src/OpenBook.Web` and open the address it prints.

## Checking the download

OpenBook doesn't have a code signing certificate yet, so Windows can't tell who made the installer and may show **Windows protected your PC** with an unknown publisher. Before you run it:

- **Read its virus scan.** Releases link a report from [VirusTotal](https://www.virustotal.com), which checks the installer with about 70 antivirus engines, in their notes. A scan finds known threats; it can't prove that any program is safe. New installers without a certificate are sometimes flagged by mistake, so if an engine flagged it, read the report before deciding. If the notes have no scan, you can send the file to VirusTotal yourself.
- **Compare its SHA-256.** In PowerShell, `Get-FileHash "$HOME\Downloads\OpenBook-Setup-<version>.exe"` prints the hash of your copy. Capitals aside, it should match the one beside the file on the [release page](https://github.com/TronMach/openbook/releases).
- **Get it only from this project's [Releases](https://github.com/TronMach/openbook/releases).** Each installer is built on GitHub by the [Release workflow](.github/workflows/release.yml) from this source code, after the tests pass. Later updates are checked against OpenBook's own release key before they're installed.

## Documentation

- [User guide](docs/user-guide/README.md): every area, written for bookkeepers.
- Admin guides: [Desktop](docs/admin/desktop.md), [Server for Windows](docs/admin/windows-server.md), [Server with Docker](docs/admin/server.md).
- [Privacy](PRIVACY.md): what OpenBook sends to other services, and when.
- [Roadmap](ROADMAP.md): what's built and what's planned.
- [CLAUDE.md](CLAUDE.md): how the code is organized and the rules it keeps, for contributors, with each area's notes in [docs/dev](docs/dev).

## Taking part

Bug reports, ideas and pull requests are welcome: [CONTRIBUTING.md](CONTRIBUTING.md) says how, and the [code of conduct](CODE_OF_CONDUCT.md) applies everywhere around the project. Please report security problems privately, as [SECURITY.md](SECURITY.md) describes, never in a public issue.

## Building and testing

```bash
dotnet build
```

```bash
powershell -File tools/run-tests.ps1
```

`tools/run-tests.ps1 -Postgres` runs the integration tests on PostgreSQL too, on a test-only server it sets up from an installed PostgreSQL (`tools/pgtest.ps1`; see [docs/dev/testing.md](docs/dev/testing.md)). `tools/package-desktop.ps1 -Version x.y.z` builds the Windows installer (needs Inno Setup 6).

## Code signing policy

OpenBook is applying to [SignPath Foundation](https://signpath.org) for free code signing of its Windows installer. Until the project is accepted, releases aren't code-signed.

- **What is signed:** the installer, `OpenBook-Setup-<version>.exe`, of each release on the [Releases](https://github.com/TronMach/openbook/releases) page. Nothing else is signed with the project's certificate.
- **How:** only the [Release workflow](.github/workflows/release.yml) signs. It runs on GitHub Actions from a version tag of this repository, tests the code, builds the installer from the tagged source and sends it for signing. Nothing built on anyone's own computer is signed.
- **Approval:** a person on the team approves every signing request by hand, release by release, after checking that it comes from the expected tag.
- **Team:**
  - Committers and reviewers: [TronMach](https://github.com/TronMach) (maintainer). Changes from anyone else come in as pull requests, which a reviewer reads before merging.
  - Approvers: [TronMach](https://github.com/TronMach).
- **Accounts:** everyone on the team uses two-factor authentication on GitHub and on SignPath.
- **Libraries:** third-party libraries inside the installer keep their own publishers' signatures, or none. They're listed with their licences in each release's package list (`OpenBook-<version>.cdx.json`).
- **Privacy:** what OpenBook sends to other services, and when, is in [PRIVACY.md](PRIVACY.md).

## Licence

OpenBook is free software under the [GNU Affero General Public License, version 3 or later](LICENSE): you may use, study, change and share it, and if you change it and let others use it, including over a network, you must offer them your changes' source under the same licence. The fonts bundled for printed forms are under the SIL Open Font License; other components keep their own licences.
