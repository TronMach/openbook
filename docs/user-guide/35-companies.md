# Several companies

OpenBook Desktop and OpenBook Server for Windows can keep the books of more than one company: a second business, a family member's books, or a test company to try things in. Each company has its own file, its own users, its own settings and its own backups. One company is open at a time, and you switch between them in OpenBook itself.

OpenBook Server run with Docker, on Linux or with PostgreSQL keeps one company. For another company there, run another OpenBook server with its own database.

## How switching works

When you open another company, OpenBook:

1. backs up the company that's open, as it does when you quit OpenBook Desktop,
2. closes it, which signs everyone out of it,
3. opens the other company at the same address.

Your browser waits on a page that says **Opening** and the company's name, and moves on by itself after a few seconds. If that company has a user with your user name and the password you typed, you're signed in there. Otherwise its sign-in page opens and says which company is open now: sign in with your user name and password for that company. A company that has never been set up opens at **Set up your company**.

Anything that runs on a schedule in a company (recurring invoices and bills, scheduled reports and emails, bank feed updates, backups) waits while that company is closed and catches up when it's opened again.

On OpenBook Server for Windows, switching closes the company for everyone signed in to it. The **Companies** page lists who else is signed in before you switch, so you can tell them first. Only administrators can open another company.

## Switching from Home

On OpenBook Desktop and OpenBook Server for Windows, **Home** has a **Switch company** card for administrators. It says which company is open; choose another under **Company**, type **Your password** and select **Back up and open**. **Start a new company, or see them all** opens the **Companies** page below.

## The Companies page

Open **Settings → Companies** (under **Your data**). On OpenBook Desktop, right-click OpenBook's icon by the clock and choose **Companies**, then **New or archived companies…**. The page needs an administrator.

- **Your companies** lists each company with the folder it's **Kept in** and when it was **Last opened**. The company that's open is marked **Open now**.
- **Open another company**: choose the **Company**, type **Your password** (the one you signed in with) and select **Back up and open**.
- **Start a new company**: type the **Company name**, type **Your password** and select **Back up this company and start the new one**. The new company opens empty, at **Set up your company**. To start from a backup instead, choose the file under **Start from a backup (optional)**: the new company opens with everything in it, its users included, so sign in with one of that company's users. Its connections start out paused (see **A company started from a backup** below).
- **Archive** hides a company you no longer use from the list. Nothing is deleted: its file and backups stay where they were. Archived companies are listed under **Archived companies**, where **Show again** brings one back. The company that's open can't be archived.

### A company started from a backup

A company started from a backup is a copy of another company's books: the same customers and their saved cards, the same online payment, bank, sales channel and email settings, the same bills mailbox and webhooks. So that the copy doesn't act for the original, its connections start out paused. Every page says so to administrators: **This company was started from a backup, so its connections are paused: no emails, card charges, bank syncs or webhooks go out. Manual actions such as Send or Charge still do.**

While its connections are paused, the company doesn't send scheduled or recurring emails, reminders, late fees or scheduled reports, doesn't charge saved cards automatically or close payment links at the provider, doesn't update bank feeds or sales channels, doesn't read the bills mailbox, doesn't send webhooks and holds back alerts to administrators. Recurring journal entries, bills and expenses are still entered. Calls from Stripe, Square and PayPal are answered "try again later", so the provider keeps a payment for the company it belongs to and brings it again once that company is open.

When this company is the one you'll keep using (or once you've given it payment, bank and email settings of its own), select **Turn connections on** on the notice, type **Your password** and select **Turn connections on**. What's due then goes out at once. Turning connections on is recorded in the audit log.

If the backup before switching doesn't work (the backup folder is missing, or the drive is full), the company stays open and the page says why under **The backup didn't work**. Fix the backup first (**Settings → Backups**), or type your password and select **Open** followed by the company's name and **without a backup** to open it anyway.

## On OpenBook Desktop's icon

Right-click OpenBook's icon by the clock and point to **Companies**: each company is listed, with a tick beside the one that's open. Choose another, confirm, and OpenBook backs up the open company, closes it, and opens the other one in your browser. If the backup doesn't work, OpenBook asks whether to open the other company anyway.

## Where the files are

The first company stays where it always was: `Documents\OpenBook` on OpenBook Desktop, `C:\ProgramData\OpenBook` on OpenBook Server for Windows. Each new company gets a folder of its own, named after the company, in a `Companies` folder beside it, for example `Documents\OpenBook\Companies\Acme Hardware`. Its company file (`openbook.db`) and its `Backups` folder are in that folder. **Settings → Backups** sets where each company's own backups go.

To work on one company from a command, such as `reset-password` or `restore-backup`, add `--company` and the company's name, for example:

```bat
"%LOCALAPPDATA%\Programs\OpenBook\OpenBook.Web.exe" reset-password yourname --company "Acme Hardware"
```

Without `--company`, commands work on the company that was open last.

## Good to know

- Switching asks for your password, so a user who only signs in with single sign-on can't switch. Give an administrator a password to switch companies.
- Each company keeps its own users. Inviting someone to one company doesn't give them the others.
- A company's name in the list follows its name under **Settings → Company**.
