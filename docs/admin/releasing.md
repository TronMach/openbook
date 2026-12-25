# Releasing OpenBook and its updates

Installed copies of OpenBook Desktop update themselves from the latest release on GitHub. This page is for whoever publishes releases.

## How updates are kept safe

Each release has two files: the installer, `OpenBook-Setup-<version>.exe`, and `latest.json`. The manifest names the version, the installer's address, its size and its SHA-256, and carries a signature made with the **release key**. Copies of OpenBook have the public half of that key built in (`src/OpenBook.Application/Updates/UpdateKeys.cs`). They ignore a manifest the key didn't sign, and throw away a download whose size or hash doesn't match. So a fake release, or a changed file on the download host, is never installed.

The installer itself isn't code-signed yet: Windows SmartScreen warns on a first install downloaded from the web. Updates OpenBook downloads itself don't show that warning. The project is applying to SignPath Foundation for code signing, and the release workflow is ready for it ([Code signing](#code-signing)).

## Code signing

SignPath Foundation signs open-source projects' releases for free, with a certificate in its own name: Windows shows the publisher as **SignPath Foundation**. Their conditions are at [signpath.org/terms](https://signpath.org/terms). What they ask of the project is already in place: the **Code signing policy** section of the README (the project's home page), [PRIVACY.md](../../PRIVACY.md), the policy and privacy links at the top of every release's notes, and installers built only by the release workflow on GitHub-hosted runners. Everyone on the team uses two-factor authentication on GitHub and SignPath.

The workflow signs nothing until the repository has the SignPath settings. Once the project is accepted:

1. On SignPath, link the **GitHub.com** trusted build system to the OpenBook project, and install the SignPath GitHub App on the repository (<https://github.com/apps/signpath>).
2. Paste [`packaging/windows/signpath-artifact-configuration.xml`](../../packaging/windows/signpath-artifact-configuration.xml) into the project's artifact configuration and make it the default. It signs the installer only, with Authenticode, and checks its product name (OpenBook) and version, which `OpenBook.iss` sets in the setup's file details. Inno Setup pads the setup's product name and version with trailing spaces (to 60 and 50 characters; `(Get-Item <setup>).VersionInfo.ProductVersion.Length` shows it). If SignPath refuses the name or version on the first request because of that, ask SignPath support how they compare these values. Don't drop the restriction: their terms require it.
3. Check the signing policies: `release-signing` with yourself as approver, and, if SignPath set one up, `test-signing`. Make a CI user with submitter rights on them and an API token for it.
4. Give the repository the token and the ids (the organization id is on SignPath's organization page):

```bash
gh secret set SIGNPATH_API_TOKEN --repo TronMach/openbook
```

```bash
gh variable set SIGNPATH_ORGANIZATION_ID --repo TronMach/openbook --body "<organization id>"
```

`SIGNPATH_PROJECT_SLUG` (default `openbook`) and `SIGNPATH_SIGNING_POLICY` (default `release-signing`) need setting only when SignPath's names differ. `SIGNPATH_TEST_POLICY` signs trial runs (publish unticked) with that policy; without it, trial runs stay unsigned.

5. Try it with a trial run of the workflow, then check the installer on the run (**Properties → Digital Signatures**).
6. Change the README's code signing policy: replace its first paragraph with "Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)." Remove the "isn't code-signed yet" sentences from the README (**Getting it** and **Checking the download**), this page, `docs/admin/desktop.md`, `docs/admin/threat-model.md`, chapter 1 of the user guide and the website (`Hero.astro`, `DownloadCheck.astro` and the install section of `index.astro`, under `website/src`).

With signing on, each release stops at **Sign the installer** until an approver approves the request on SignPath (the run waits up to an hour; a run that times out can be run again). The workflow checks the signature, puts the signed installer in place of the unsigned one, and only then works out `latest.json`'s hash and size, so installed copies get the file that was signed. The programs inside the installer aren't signed separately. Windows checks the signature of the file people download, and OpenBook checks the installers it downloads itself against `latest.json`.

## Virus scan

After publishing, the release workflow runs the **Virus scan** workflow (`.github/workflows/virustotal.yml`, `tools/virustotal.mjs`). It sends the installer to VirusTotal and waits for the result. Then it puts the result, the report's link and the SHA-256 in the release's notes, attaches `virustotal.json`, and publishes the website again, whose homepage shows the same (**Is the download safe?**). The release is already out by then: a scan that fails turns the run red but holds nothing up.

It needs an API key from a free VirusTotal account (the **API key** page in the account's menu):

```bash
gh secret set VIRUSTOTAL_API_KEY --repo TronMach/openbook
```

Without the secret nothing is scanned, and the homepage says the scan isn't published yet. The free key isn't for commercial products, and allows 500 calls a day and 4 a minute, which one scan stays well inside. VirusTotal shares the files it's sent with antivirus companies, so send only what's published.

To scan a release made before this, or scan one again, run **Virus scan** from the Actions tab (a tag, or empty for the latest). A file VirusTotal already has is scanned afresh, not sent again.

When an engine flags the installer, the site and the notes say so. Read the report first. One or two engines naming a generic or machine-learning detection is usually a false positive, as new unsigned installers get: report it to those engines' makers and scan again after they answer. More than that, or a named threat: take the release down until it's understood.

## The release key

- The private key is a PEM file kept **outside the repository**, at `%USERPROFILE%\.openbook-release\update-signing-key.pem` on the computer where it was made. Back it up somewhere safe. If it's lost, copies already installed can't be told to trust a new key, so they'd have to be updated by hand once.
- The release workflow reads it from the repository secret `OPENBOOK_UPDATE_KEY`. Set it once with the GitHub CLI:

```bash
gh secret set OPENBOOK_UPDATE_KEY --repo TronMach/openbook < "$USERPROFILE/.openbook-release/update-signing-key.pem"
```

- `src/OpenBook.ReleaseTool` made the key (`keygen`); it refuses to overwrite an existing key file. Changing `UpdateKeys.PublicKey` means older copies stop trusting new releases, so don't, unless the private key has leaked.

## Publishing a release

0. Look for a newer Cloudflare connector: it doesn't update itself, and Dependabot doesn't see it. Compare <https://github.com/cloudflare/cloudflared/releases> with `packaging/windows/cloudflared.json`; for a newer one, change the version and the SHA-256 GitHub lists for `cloudflared-windows-amd64.exe`, through a pull request (the **Installer** workflow tries it). Leave `ship` at `true`: the server helper uses it to sign in to Cloudflare.
1. Make sure the tests pass on SQLite and PostgreSQL (see `docs/dev/testing.md`), and that `master` is pushed.
2. Set `<Version>` in `Directory.Build.props` to the new version, and the same version on the `image:` line of `docker-compose.yml` (`ghcr.io/tronmach/openbook:1.2.0`), through a pull request like any change. A test fails when the two differ. It's the version every copy built from the source reports (the Docker image, running from source), so a server built from this tag says what it is on **Settings → System**, and its update check doesn't keep offering the release it already runs. The Release workflow stops when a pushed tag and these files disagree.
3. Once that's on `master`, tag the version and push the tag:

```bash
git tag v1.2.0
```

```bash
git push origin v1.2.0
```

4. The **Release** workflow (`.github/workflows/release.yml`) runs the tests, builds the installer with that version, signs `latest.json` and creates the GitHub release with both files and generated notes. Then it builds the Docker image from the same commit, starts it until its health check answers, and publishes it to GitHub's registry as `ghcr.io/tronmach/openbook:<version>` and `:latest` (the **Publish the Docker image** job), and scans the installer ([Virus scan](#virus-scan)).

   To write the notes yourself, make a **draft** release with the tag's name (`v1.2.0`) and your notes beforehand, including the line `[Code signing policy](https://github.com/TronMach/openbook#code-signing-policy) · [Privacy](https://github.com/TronMach/openbook/blob/master/PRIVACY.md)` at the top. The workflow then puts the files on that draft and publishes it instead of making a new release. Don't press **Publish release** on the draft itself: the release would be out without its installer and `latest.json` until the workflow ran. Push the tag, or run the workflow with the version, instead.

   **The first time an image is published**, GitHub's registry makes the package private, and servers can't download it (Compose then builds the image from the source instead, as on ARM). Open the package from the repository's **Packages** list, then **Package settings → Change visibility → Public**. Later versions keep that. You can also run it by hand from the Actions tab with a version; untick **publish** for a trial run, which builds and signs everything and keeps the installer and `latest.json` on the run for a week instead of creating a release.

Each release also carries `OpenBook-<version>.cdx.json`, the package list (a CycloneDX 1.5 software bill of materials) that `tools/make-sbom.ps1` writes from the published files: every NuGet package in the installer with its version and licence, the .NET runtime it was published with, and the fonts for printed forms. Organisations that review software before installing it often ask for one. To make one by hand after packaging: `powershell -File tools/make-sbom.ps1 -Version 1.2.0`.

5. After the release, make its restore drill sample and commit it through a pull request (master requires the test checks, so it can't be pushed straight to master): `powershell -File tools/make-release-samples.ps1` builds every release tag that has no sample yet (from a worktree under `artifacts`), runs that release's own `make-demo`, and gzips the company file into `tests/OpenBook.Integration.Tests/Samples/Releases`. From then on `ReleaseSampleTests` restores it through each new version's restore and moves it to PostgreSQL, and the books check, the audit chain and the trial balance must all pass. A change that can't bring an older company forward fails there, before anyone's restore does.

Versions are three numbers, `major.minor.patch`. Installed copies offer a release only when its version is higher than theirs.

To check a manifest by hand:

```bash
dotnet run --project src/OpenBook.ReleaseTool -- verify --manifest latest.json --installer OpenBook-Setup-1.2.0.exe
```

## What installed copies do

- **OpenBook Desktop**, installed from the setup, checks a minute after starting and then once a day. It downloads a newer release into `%LOCALAPPDATA%\OpenBook\updates` and checks it. It then offers **Install** in the tray menu and on **Settings → System → Updates**. Installing backs up the books first (as Quit does), runs the installer silently, and starts OpenBook again with the same folders.
- **OpenBook Server for Windows** checks as Desktop does, but downloads and installs nothing: **Settings → System → Updates** links to the installer, which an administrator runs on the server computer ([windows-server.md](windows-server.md#updates)). The update file is the same; silent runs without `/ALLUSERS` stay Desktop updates.
- **OpenBook Server** with Docker doesn't check unless `OpenBook:Updates:Check` is `true`, and then only shows what's available; update it by checking out the new release's tag, then `docker compose up -d`, which downloads that release's image ([server.md](server.md#updates)).
- A copy run from source never checks unless told to.

Settings:

- `OpenBook:Updates:Check` (`true` / `false`) turns checking on or off. On the desktop, **Settings → System → Updates** remembers each person's choice in `%LOCALAPPDATA%\OpenBook\updates.json`.
- `OpenBook:Updates:Feed` points at another manifest, for trying a release before publishing it. It must use HTTPS, except a plain `http://` address on the same computer.

A manifest can set a minimum version (`--minimum` in the release tool): older copies then say to download the new installer by hand instead of updating directly.

## Yearly tax upkeep

A few figures in OpenBook follow US tax rules that change by year. Go through this list each December or January, once the IRS has published the new year's figures and forms, and ship the result in the first release of the year. Each item says where the figure lives and which test holds it. When a figure for a year isn't published yet, leave it: OpenBook uses the latest one it knows, and people can enter the published figure themselves where the item says so.

1. **Standard mileage rate.** `MileageRate.Standard` in `src/OpenBook.Domain/Projects/Projects.cs` lists the IRS business rate per year (72.5 cents for 2026). Add the new year when the IRS announces it (usually in December). Years after the last one use the last rate, and an accountant can set a year's rate on the **Mileage** page (**Set rate**), which wins over the built-in one. Test: `SmallFixTests` (`MileageRate.For`), which assumes the year after the last listed one falls back to it.
2. **1099 reporting threshold.** `PayablesService.DefaultThreshold` in `src/OpenBook.Application/Purchases/PayablesService.cs`: $600 through 2025, $2,000 for 2026, indexed for inflation from 2027 (attorneys' gross proceeds, box 10, stay at $600: `AttorneyThreshold`). Add each year's published figure as it comes out. Until then, the filing data on **Accountant tools** takes a threshold typed in. Test: `PayablesFlowTests`.
3. **1099 forms, boxes and the IRIS upload.** `Form1099Box` (`src/OpenBook.Domain/Purchases/Vendor.cs`) names the 1099-NEC and 1099-MISC boxes vendors can be reported in. Compare the boxes with the new forms. The portal's file: when the IRS posts the year's "Taxpayer Portal CSV template" (2025's came in January 2026), compare its columns with `IrisFile` (`src/OpenBook.Domain/Purchases/IrisFile.cs`), change them and set `LayoutYear`; until then people upload the portal's own blank template. The copies: when the IRS revises Form 1099-NEC or 1099-MISC, put the new PDFs in `src/OpenBook.Infrastructure/Forms/Irs`, name them in `Form1099Filler` and check each box's field name (`January1099Tests` reads the boxes back). `AccountantTools.Filing1099CsvAsync` is the plain CSV for filing services. Vendors store the box by its enum name, so a renumbered box changes its description, never its name.
4. **Tax form lines.** `TaxLines` in `src/OpenBook.Domain/Accounts/TaxLines.cs` maps profit and loss accounts to the lines of Schedule C, Form 1065, Form 1120-S, Form 1120 and Form 990. Its comment names the forms' year. When the new forms are final, compare each line's number and name. A line that moved goes in `Moved` with its new number, and `Before2026` shows how an earlier year keeps the old one; **never change a key**: accounts and the starter charts store the keys. A line the new form drops stays in the list, since accounts may be mapped to it; say in its name what replaced it. Check the 50% meals line (`HalfDeductible`) still applies. Test: `ReportsAndBudgetsTests` (keys unique). Chapter 3 and chapter 7 of the user guide describe the tax summary.
5. **MACRS tables.** `Depreciation` in `src/OpenBook.Domain/Assets/FixedAssets.cs` holds the percentages of IRS Publication 946, Tables A-1 (half-year), A-6 (27.5-year residential) and A-7a (39-year nonresidential). They rarely change. Compare them with the new Publication 946 anyway. Bonus depreciation and section 179 limits aren't built in: people enter a first-year amount themselves (chapter 19), so a new limit needs no code.
6. **Donor letter wording.** `GiftService` (`src/OpenBook.Application/Nonprofit/GiftService.cs`) writes the IRS statements in gift acknowledgments and giving statements (goods or services received in return, or none). Check them against the current IRS Publication 1771.
7. **Backup withholding rate.** `BackupWithholding.Rates` in `src/OpenBook.Domain/Purchases/BackupWithholding.cs` lists the rate by the date it starts (24% from 2018). It changes only with the law: add a row when it does. Test: `UseTaxAndWithholdingTests`.
8. **Payroll.** Payroll can't calculate a pay date in a year without a federal table, so this has to ship before the first January payday. Follow [The December routine](../dev/payroll.md#the-december-routine): the federal, Georgia and other states' tables (`src/OpenBook.Domain/Payroll/Tables`: wage bases, new employer unemployment rates and due dates among them), the year's Form 941, 940 and W-2 PDFs (`src/OpenBook.Infrastructure/Forms/Irs`), and the W-2 file's layout (`Efw2`, from the SSA's new Publication 42-007). Holidays are worked out, so check only that no law added one (`PayrollCalendar`). Tests: `PayCalculatorTests`, `PayrollYearTests`, `PayrollStateTests`, `PayrollIncomeStateTests`.
9. **The user guide.** Search `docs/user-guide` for the old year and for each figure changed above, and update what it says in the same commit.

Not in the list, because people enter them for their own company: sales tax rates and agencies, nexus thresholds, a company's own unemployment tax rate and bank holidays.

Note the date the list was last done here: **2026-11-12** (2026 figures in place; 2027 mileage rate and threshold not yet published).
