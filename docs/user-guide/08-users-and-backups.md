# People, backups and safety

## Users and roles

Administrators add people on **Settings → Users and invitations**. Each person signs in with their own username, so the audit log shows who did what.

**Add a user** asks for a username, a starting password (at least 12 characters and not a common one such as `password1234`; ask them to change it after signing in) and a role:

| Role | Can |
| --- | --- |
| View-only | See lists, documents and reports; change nothing |
| Standard | Also enter and void day-to-day work: invoices, payments, bills, expenses, bank imports and reconciling, time |
| Accountant | Also the books themselves: chart of accounts, journal entries and opening balances, imports, closing the books, most settings, the audit log, budgets, accountant reports |
| Admin | Also people and the system: users, email and online payment settings, webhooks, backups and restore, data export, add-ins |

Pages a role can't use are left out of its menu. On pages, buttons and forms it can't use stay visible but greyed out, saying what they need; selecting one opens a page that says which access is missing and names the administrators who can give it. They work again as soon as an administrator changes the role (the person signs in once more).

From the Users page an administrator can change someone's role, **reset their password** or **make them inactive** when they leave. Changing a role or making someone inactive signs them out everywhere at once, and a form they still have open stops working: saving it tells them they've been signed out. People are never deleted, so their name stays on what they entered. There's always at least one active administrator, and you can't change your own role or deactivate yourself.

## Passkeys

A passkey signs you in with your fingerprint, face or PIN, without typing a password, and nobody can phish it: it only works at the address OpenBook was opened at when it was made. Select your username in the top bar, then **Passkeys**: say what it's on, enter your password and **Add a passkey**. From then on the sign-in page's **Sign in with a passkey** is enough; it counts as two-factor sign-in, so no code is asked for. Your password goes on working.

Passkeys need a recent browser and OpenBook opened at an https address (or on the same computer, as `localhost`). A passkey can live in Windows, on your phone or in a password manager such as Dashlane; whichever it is, it has to be unlocked with your PIN, fingerprint, face or the password manager's own password when it's made. Remove one you no longer use on the same page: any other browser signed in with it is signed out. When an administrator resets your password, or it's reset with `reset-password`, your passkeys are removed too.

The **Approved** column matters only where your company lets in approved devices alone (next section). A passkey you add from such a place shows **Waiting for an admin** until an administrator approves it.

### Trusted devices

An administrator can let only approved devices sign in, which matters most when OpenBook can be reached from the internet. An approved device is a passkey an administrator has approved. Set it up under **Settings → Sign-in and two-factor → Trusted devices**, in **Who may sign in**:

- **Any device**: as before; nothing is checked.
- **Any device on the trusted networks; elsewhere only approved devices**: list the office's own networks under **Trusted networks**, such as `192.168.1.0/24`. In the office anyone signs in as usual; from anywhere else only an approved passkey gets in.
- **Only approved devices, everywhere**: the safest choice when OpenBook is on the internet.

The section says where OpenBook sees your browser and whether that's inside the trusted networks. You can't choose a setting that would shut you out: sign in with an approved passkey first. If every visitor seems to come from the server itself, OpenBook is behind a proxy that doesn't pass on their address, so ask whoever runs the server to turn forwarded headers on.

**For everyone else:** someone who signs in with their password (or single sign-on, or an invitation) from somewhere only approved devices may sign in lands on **Passkeys**. There they add a passkey on that device and wait. They can't do anything else, nor remove passkeys, until an administrator approves it. Once it's approved, the same browser goes on; next time, they sign in with the passkey.

**A two-factor code from the internet:** at the address for your own people from the internet (set up with **Reach from outside**), an approved device is always needed, whatever **Who may sign in** says. For people whose computer can't make a passkey, an administrator can tick **From the internet, also accept a password with a two-factor code** under **Trusted devices** (shown only when that address is set up, and only with **Any device** chosen). Then someone with two-factor sign-in turned on gets in there with their password and the code from their authenticator app, or a browser remembered after one. A passkey they add from there still waits for an administrator. Two-factor sign-in can't be turned on from that address, so turn it on in the office first. A passkey made in the office for the internet address (where the office reaches OpenBook by that name) also waits for an administrator, as one added from the internet does. If OpenBook's own people reach it through a tunnel you set up yourself rather than with **Reach from outside**, ask whoever runs the server to put its web name in `OpenBook:OutsideWebName`.

**Approving:** the home page's to-do list shows **Devices waiting for approval**, and administrators with an email address get an email (when email is set up) naming the person, the device and where it was added from. The **Devices** list under **Trusted devices** shows everyone's passkeys: **Approve** one only if you know it's theirs, and **Remove** one that isn't (then reset that person's password, since someone else knows it). While only approved devices may sign in everywhere, the last administrator's last approved passkey can't be removed. If nobody can get in any more, whoever runs the server can run `reset-password --allow-any-device`, which lets any device in again.

## Two-factor sign-in

Two-factor sign-in asks for a 6-digit code from an authenticator app (Google Authenticator, Microsoft Authenticator, 1Password, Authy and others) after the password, so someone who learns your password still can't get in.

**Turn it on:** select your username in the top bar, then **Two-factor sign-in** (or **Settings → Your two-factor sign-in**). Scan the QR code with your app (or type the key shown under it), enter the code the app shows and select **Turn on two-factor sign-in**. OpenBook then shows ten **recovery codes**: save them somewhere safe (print them or keep them in a password manager). Each one signs you in once if you lose your phone; they aren't shown again.

**Signing in:** after your password, enter the code your app shows for OpenBook, or one of your recovery codes. Tick **Remember this browser for 30 days** on a computer or phone that's yours, to skip the code there. Changing your password or **Sign out all other sessions** forgets every remembered browser. Wrong codes count like wrong passwords: after five in a row the account is locked for five minutes.

**Keeping watch:** when five wrong passwords from one address pause sign-in there, and when someone signs in from a device they haven't used before, the user's history in the **Audit log** says so (with the address and device), and a webhook for user changes hears of it. Each refused sign-in is also written to the log files with the username and address (never the password); an administrator sees them on **Settings → System**.

**Security emails:** when someone's password is changed or reset, two-factor sign-in is turned on or off, new recovery codes are made, or a passkey is added or removed, OpenBook emails that person to say so, whoever made the change. They need an email address on their user page, and email has to be set up (**Settings → Email**). The email names what changed and has no link; if they didn't make the change, they should tell an administrator.

On the same page you can **Make new recovery codes** (the old ones stop working) or **Turn off two-factor sign-in**; both ask for your password and a code. To move to a new phone, turn it off and set it up again.

**Lost your phone and your recovery codes?** An administrator can select **Turn off** in the **Two-factor** column on **Settings → Users and invitations**; that also signs you out everywhere. If no administrator can sign in, the `reset-password` command with `--clear-two-factor` does it (see [Forgotten password](01-getting-started.md#forgotten-password)).

**Requiring it (administrators):** **Settings → Sign-in and two-factor** → **Require it for**: nobody (each person decides), admins, accountants and admins, everyone but view-only users, or everyone. People in those roles who haven't set it up are taken to the setup page at their next sign-in and can't do anything else until they have; the page lists who that is. API keys keep working without a code.

### Inviting someone

To bring someone in, such as an outside accountant, invite them rather than making up a password for them: **Settings → Users and invitations** → **Invite someone**. Enter their email (and a name if you like), choose a role (or a permission set, listed under **Permission sets** in the same list), and optionally **Access ends on**, for someone who needs the books for a while, like tax season. **Link works for** sets how long the invitation stays open (7 days unless you choose otherwise).

**Send invitation** emails them a link when email is set up (**Settings → Email**); either way the page shows the link once, to copy and send yourself. Following it, they choose their own username and password and are signed in with the role you gave them. If their role must use two-factor sign-in, they set it up next.

The **Invitations** list shows each one as waiting, accepted, expired or withdrawn. **Send again** makes a new link (the old one stops working); **Withdraw** cancels it. Each link works once.

An **employee** invited from their page in Payroll sees only their own pay stubs, time off and W-2s. They show as **Their own pay only** in the list, and nothing else opens for them unless you give them a role on their own page. See [Employees seeing their own pay](37-payroll.md#employees-seeing-their-own-pay).

### Email and end of access

Select a username on the Users page to set their **Email** and **Access ends on**. From the day access ends, they can't sign in, their API keys stop working, and within the hour they're made inactive (signed out everywhere). Clear the date to keep them on. You can't end your own access, and there must always be an administrator whose access doesn't end. The same page lists their **API keys** (name, the key's last characters, when it was made and last used): **Revoke** one that's in the wrong hands, or a leaver's, and programs using it stop at once.

### Permission sets

When the four roles are too coarse (a front-desk clerk who should enter sales but not see the bank, say), give someone a **permission set** instead of a role. Create sets on **Settings → Users and invitations** → **Permission sets** → **New permission set**: a name, and a level for each area of the books:

| Level | Means in that area |
| --- | --- |
| None | Its pages are left out of the menu and refused |
| View only | Look, change nothing |
| Standard | The day-to-day work, as the standard role does it |
| Accountant | Also that area's settings and the books themselves, as the accountant role does it |

The areas are accounts and journal (including company settings and the audit log), customers, items and sales, vendors and purchases, the document inbox, banking, inventory, projects, time and mileage, sales channels, trucking, fixed assets and loans, payroll (its pages open at the accountant level only), nonprofit, reports (including the dashboard), offline capture, and imports, exports, notes and custom field values. Pages outside every area (home, search, your own password, two-factor and API keys) are open to everyone; search only lists what a person can open. The notes, custom field and "print later" boxes on record pages belong to the imports, exports, notes and custom field values area: give it standard for someone who should add notes or fill in custom fields. The books hold every entry, whatever area it came from: someone with accounts and journal, banking or reports sees each paycheck there, with the employee's name and pay, even without payroll (see [Payroll](37-payroll.md#turning-it-on)). Home shows a figure only to someone who can open the page it comes from. Notes, like attached files, also need access to the record's own area: someone without purchases can't read or add notes on bills.

**Salespeople who see only their own customers.** Under **Customers**, choose **Only their own customers** instead of **Every customer**. Someone with the set then reaches only the customers they look after: those whose **Responsible** person (on the customer's page, in the **Projects and time** card) is the person linked to their username on **Projects → People** (**OpenBook user**), and, for a team sharing customers, those in the **sales territories** that person covers (see [Sales territories](04-sales.md#sales-territories)). A sub-customer without its own responsible person or territory goes with its parent's, and one billed with its parent always goes with the parent. Everyone else's customers, and their invoices, quotes, orders, receipts, payments, credits and refunds, are left out of every list, search and picker, and opening one by its address says it wasn't found. Sales with no customer chosen stay visible. With projects in their set, they see every project, but one for a customer who isn't theirs is shown as **Another customer**. With offline capture in their set, the phone's lists name only their customers, and a draft for anyone else's customer (one reassigned since it was captured) waits under **Needs attention** with "This customer isn't one of yours now": ask the office to enter it, or dismiss it. With reports in their set, they get the reports about customers (sales by customer and by product, open invoices, A/R aging, customer balances and contacts, open sales orders, estimates, retainers, commissions and the product list), showing only their customers; sales by customer then totals their customers' sales rather than matching the profit and loss. Reports about the whole business (profit and loss, balance sheet, ledgers, the dashboard, budgets, custom reports and scheduled reports) the sales tax pages, and price levels and rules aren't open to them, and the page they reach says why. On their documents each line is priced for the customer as usual, from the customer's price level. They can't choose a customer's price level: customers they add start at list prices, and the customer's page shows the level an administrator or someone else who can reach every customer chose. To set someone up:

1. On **Projects → People**, add the salesperson (or edit them) and choose their username under **OpenBook user**.
2. On each of their customers, choose them as **Responsible**, or put the customers in a territory and tick it under **Sales territories they cover** on the person.
3. Give them a permission set with **Customers, items, sales and printing** at **Standard** and **Only their own customers**.

Customers they add are theirs automatically. Someone with no linked person sees no customers, and OpenBook won't let them add one. Handing a customer to someone else (changing its **Responsible** person or its territory, or the territories a person covers) moves it at once; nobody needs to sign in again. They see their customers' territory but can't change it, nor what territories anyone covers. Changing a set's **Customers** choice signs out everyone who has it, as changing its levels does.

**Hiding what items cost.** Under **Costs**, tick **Hide what items cost** on any permission set, for a salesperson or a warehouse clerk who needs quantities but not costs. Someone with the set doesn't see purchase costs, average costs, stock value, margins or landed costs on item and inventory pages, in reports (cost columns are left out, and the inventory valuation, aging and roll-forward, profit by product, purchases by product and received-not-billed reports aren't open to them) or through the API. Landed costs, opening stock, the items spreadsheet and the item batch change aren't open to them either. When they save an item, its purchase cost stays as it was. Bills and purchase orders show what was paid, so leave vendors and purchases out of such a set. Changing the box signs out everyone who has the set.

**Hiding list prices.** Under **Prices**, tick **Hide items' list prices** on any permission set, for a salesperson who should quote each customer's own price rather than the standard one. Someone with the set doesn't see an item's own price on the item pages, in the products and services list, the **Item Center**, the line's product panel, in **Search** and **Go to anything** (where typing a price doesn't find the products at that price either) or through the API, and the product list report leaves out its price column. Price levels, price rules, quantity breaks, the price list report, the items spreadsheet and the item batch change aren't open to them. On a document the line picker shows each product's price only once a customer is chosen, and a line's price note gives where the price came from without the list price. When they save an item, its price stays as it was. Documents still start from the customer's price (their price level or rules, then the item's price), so for a customer without a price level the item's own price shows on that customer's documents. Changing the box signs out everyone who has the set.

**Limiting discounts.** Under **Discounts**, enter a **Discount limit (%)** for people who may give only so much off without asking: how far below the customer's own price (their price level, then the item's price, with any price rules) they may sell. It's checked line by line, together with the document's discount lines: 5% off a line and 6% off the whole quote is 10.7% off that line. A negative line on an income account counts as a discount too. Lines that pass on a cost, time or mileage, and items with no price, don't count. Leave the box blank for no limit. What happens past the limit:

- A **quote (estimate) or sales order** saves as **Waiting for approval**. Until it's approved it can't be printed for the customer, emailed, texted, added to the print queue, offered in the customer portal or turned into an invoice; its page says which lines are past the limit and by how much. Someone with **Accountant** level in sales (or the accountant or admin role) and no discount limit of their own approves it or sends it back with a note, never the person who saved it. See [Approving discounts](04-sales.md#approving-discounts).
- An **invoice or sales receipt** they make directly is refused, saying which lines are past the limit: make a quote or sales order instead, which can be approved, or ask someone without a limit to enter it. An invoice made from an approved quote or order goes through at its prices. A recurring invoice they set up is checked the same way when they save it.

Changing the limit signs out everyone who has the set.

A set gives a record's files with the record, so someone with sales sees the files on invoices. Batch printing belongs with sales, and purchase orders in a batch need vendors and purchases too. What offline capture enters needs that area as well: an invoice from a phone needs sales. Item and customer Centers leave out documents from areas the set doesn't cover.

To give someone a set, choose it in their **Role** list on the Users page (under **Permission sets**) and select **Change**; choose a role there to take it away. Admin things (users, backups, data export, webhooks, add-ins, system settings) always need the admin role, so no set reaches them. A set counts as its highest level where OpenBook asks for a role, for example when two-factor sign-in is required "for accountants and admins".

Changing a set signs out everyone who has it, so their next sign-in uses the new levels. A set can be switched off once nobody active uses it. API keys of someone with a set reach only the set's areas (and a limited key narrows that further).

### Setting up a salesperson

A worked example with every option for salespeople, in order. Robin sells to shops in the north and looks after a few customers of their own; Sam, the office manager, has the admin role.

1. **Give Robin a sign-in.** Sam invites Robin (**Settings → Users and invitations** → **Invite someone**) with the **View only** role for now; the permission set comes in step 6 (once it exists, the next salesperson can be invited with it straight away).
2. **Link Robin to a person.** On **Projects → People**, Sam adds Robin (name, and username **robin** under **OpenBook user**). This is how OpenBook knows which customers are Robin's.
3. **Give customers a responsible person or a territory.** For the customers Robin alone looks after, Sam opens each one and chooses Robin as **Responsible** in the **Projects and time** card. For the northern shops Robin shares with Kim, Sam adds a territory on **Sales → Sales territories** (**North**), chooses the shops under **Add customers** on its page (or on each customer's page, in the **Sales territory** card), and back on **Projects → People** ticks **North** under **Sales territories they cover** on both Robin and Kim. Either way works, and both together: Robin reaches a customer that is theirs by either.
4. **Make the permission set.** On **Settings → Users and invitations** → **Permission sets** → **New permission set**, Sam names it **Salespeople**, gives **Customers, items, sales and printing** the **Standard** level and **Reports** **View only**, leaves the other areas at **None**, and under **Customers** chooses **Only their own customers**.
5. **Hide cost and limit discounts.** On the same set, Sam ticks **Hide what items cost** under **Costs** and enters **10** as the **Discount limit (%)** under **Discounts**, then saves.
6. **Give Robin the set.** On the Users page, Sam chooses **Salespeople** in Robin's **Role** list and selects **Change**.

What Robin then sees:

- **Customers** lists only Robin's customers and the northern shops (with their sub-customers), and so do every picker, search, list of invoices, quotes, orders and payments, and the customer reports. Anyone else's customer, opened by its address, says it wasn't found. A customer Robin adds is Robin's.
- On a customer's page Robin sees its price level and territory but can't change them. Each line of a quote or order starts at the customer's own price, and **Pricing** isn't open to Robin.
- No purchase costs, average costs, stock value or margins anywhere, nor the reports about them.
- A quote with a line 15% below the customer's price saves as **Waiting for approval**: Sam approves it or sends it back on **Sales → Discount approvals** ([Approving discounts](04-sales.md#approving-discounts)), and only then can Robin send it or turn it into an invoice. An invoice Robin makes directly past 10% is refused.
- The profit and loss, balance sheet, dashboard and other reports about the whole business aren't open to Robin, and the page says why.

Later changes take effect at once: when Sam hands a customer to Kim (its **Responsible** person or territory) or takes **North** off Robin, Robin's next page shows the change, with nobody signed out. Changing the set itself (its levels, **Customers**, **Prices**, **Costs** or **Discounts**) signs out everyone who has it.

## Single sign-on

People can sign in with their Microsoft (Entra ID), Google or other OpenID Connect account instead of an OpenBook password. Administrators set it up on **Settings → Sign-in and two-factor** → **Single sign-on**:

1. At the provider, register OpenBook as a web application. Give it the **redirect address** the page shows (it ends in `/signin-oidc`). The provider gives you a **client (application) ID** and a **client secret**.
2. Back in OpenBook, choose the **Provider**. For Microsoft, enter your **directory (tenant) ID or domain**; for another provider, its **issuer address** (https). Enter the client ID and secret (the secret is stored encrypted and never shown again; leave it empty later to keep it), tick **Turn on single sign-on** and select **Save**.

The sign-in page then has a **Sign in with …** button (change its text with **Button text**). Only people OpenBook already knows get in:

- someone who signed in that way before;
- a user whose **Email** (on their user page) is the email the provider vouches for; their account is linked from then on;
- someone with a waiting invitation for that email: signing in accepts it and creates their user (they have no OpenBook password).

Anyone else is told to ask an admin for an invitation. Users can also link their account themselves: select their username in the top bar, then **Password and sessions**, then enter your password (and code, with two-factor on) and select **link your account** under **Single sign-on**. An administrator can **Unlink** an account on the user's page.

For Microsoft, the directory can be typed as its ID or its domain, and changing one for the other later doesn't break anyone's link. **organizations** lets in work or school accounts from any directory, **common** those and personal Microsoft accounts, **consumers** personal accounts only. Microsoft vouches for emails only with a named directory (not "organizations", "common" or "consumers"); Google always does. With the other choices, or another provider, people link their account themselves the first time (or are signed in by a link made before).

OpenBook's own two-factor code isn't asked for after single sign-on: the provider does its own checks. Inactive users and users whose access has ended are refused as usual.

**Single sign-on only**: tick it to make everyone but administrators use the provider; their passwords stop working here. Administrators keep their password (and two-factor) as a way in when the provider is down or set up wrongly. The same goes when the client secret can't be read on this computer (a backup restored without its keys folder): the sign-in page says so, and an administrator enters the secret again under **Settings → Sign-in and two-factor**.

### Working at the same time

If a page sits open while someone else changes that record, saving it says so and saves nothing, however long ago it was opened. Open the record again to see their change, then make yours. This covers correcting documents and payments, estimates and orders, recurring templates, customers, vendors and items.

Several people can work in the books at once. If two of you save a change to the same thing at the same moment (say, both receive a payment on one invoice, both post the same bank line, or both sell the last units of a product), OpenBook usually tries yours again with the other change included, so it still checks for overpayments, stock that's run out and anything already done. If it still can't save yours, you see "Someone else saved a change to this at the same moment, so nothing was saved. Try again." Reload the page to see what changed, then enter it again if it's still needed. Something that goes out in several steps, such as a run of recurring entries or an email already sent, may have got part of the way, so check before repeating it.

## Closing the books

Once a period is finished (a month you've reconciled, a year your accountant has filed taxes for), close it so nobody changes it by accident: **Settings → Closing date** (also **Accounts → Close the books**).

- **Close the books through**: the last date that's closed. Nothing dated on or before it can be entered, voided or changed. That includes applying credit on such a date; a company that reports on the cash basis also needs the period open to apply credit from a payment dated in it, because that income counts on the payment's date. Leave it empty to reopen every period.
- **Closing date password** (optional, at least 6 characters, separate from sign-in passwords): with one, someone who knows it can still change a closed period by typing it when OpenBook asks: in a box on the form, or at the top of the page after the first try, and then doing it again. Without one, closed periods can't be changed at all until the closing date is moved. Every change made with the password is recorded in the audit log.
- A closing date more than a year ahead shows a warning, in case the year was mistyped.
- Moving the closing date earlier, clearing it, or changing or removing the password needs the current closing password.
- After ten wrong closing passwords in 15 minutes, OpenBook says **Too many wrong closing date passwords. Try again in a few minutes.** to that person, here and on any form that asks for it, even for the right password. Wait out the 15 minutes and try again.

**Fiscal years** on the same page lists each year with its net income. Closing a year moves the closing date to its last day. No closing entries are posted: the balance sheet carries each past year's net income into retained earnings automatically.

## The audit log

**Settings → Audit log** lists every change to the books: who made it, when, and what changed, field by field. Employees, paychecks and other payroll records are listed only for people with payroll access. Filter by type of record, user and dates. The log can't be edited or deleted, even by an administrator. Most record pages have a **History** link that opens the log for just that record.

## Backups

If you use the single company file (not PostgreSQL), administrators back it up on the **Backup** page (**Settings → Backups**, or **Settings → Back up and restore** in the simple view's menu).

### Download a backup

Downloads a copy of the whole company file, attachments included, as a `.openbook.db` file. Keep copies somewhere other than the computer running OpenBook.

### Scheduled backups

Set OpenBook to back itself up:

- **How often**: daily or weekly, at an hour in the company's time zone (**Settings → Company details → Time zone**; the server's if none is set).
- **Keep the newest**: how many to keep; older scheduled backups are deleted.
- **Save to**: **A folder on this computer** (**A folder on the server** on OpenBook Server; give the full path, ideally a different drive or a synced folder), or **Online storage (Amazon S3 and similar)** such as Amazon S3, Backblaze B2, Cloudflare R2, Wasabi or MinIO. Only the boxes for the one you choose show (service URL, region, bucket, folder and an access key that can only put, list and delete in that bucket; the secret is stored encrypted).

**Save schedule**, then **Back up now** to check it works. The page shows the outcome of the last run. The first scheduled backup runs within 15 minutes of saving.

Each backup is checked the way a restore would check it before it's saved and before older ones are deleted, so a damaged company file can't push out your good copies. When a run fails, OpenBook tries again every hour, up to five times. Until one works, **Settings** shows the backup line as **Failing** and the home page's to-do list shows **Automatic backups aren't working**. The same happens when the last good backup is more than two periods old.

On **OpenBook Server for Windows** this is already on too, to the `Backups` folder in `C:\ProgramData\OpenBook`. That's on the same computer as the books, so choose online storage, or have the folder copied somewhere else.

On **OpenBook Desktop** this is already on: every day from noon to the `Backups` folder beside your company file (`Documents\OpenBook\Backups`), keeping 14. Backups only run while OpenBook is running; if the computer was off at noon, the next start makes one. That folder is on the same disk as your books, so a broken or stolen computer would take both. When the computer has OneDrive, Dropbox or Google Drive, the **Scheduled backups** section offers **Back up to OneDrive** (and the like): one click sends the backups to a folder called `OpenBook Backups` there, which the cloud app copies off the computer, and keeps the rest of the schedule as it was. Otherwise change the schedule's **Folder (full path)** to another drive. Until the backups go elsewhere, the home page's **Getting started** list shows **Keep backups off this computer** as not done. **Back up now** makes the first one straight away.

### Restoring on a new computer

A backup holds your books. It doesn't hold the key that unlocks passwords saved in them: the email password, bank and sales channel connections, vendors' and employees' bank account numbers, employees' Social Security numbers and two-factor sign-in. That key is in OpenBook's `keys` folder, on Desktop `%LOCALAPPDATA%\OpenBook\keys`, on Server for Windows `C:\ProgramData\OpenBook\keys`. **Copy that folder somewhere safe too**, and put it in the same place on the new computer before starting OpenBook. Without it the books are all there, but those saved details have to be entered again (until they are, a W-2 file isn't made: it names the employees whose numbers are missing).

Restoring happens on the Backup page, and a new copy of OpenBook only shows that page once a company exists: set up a throwaway company first, then restore over it.

### Restoring a backup

**Restore from a backup**: choose the backup file, type your password, tick the box confirming you want to replace the current data, and select **Restore backup**. OpenBook checks the file first (that it's an OpenBook company file, undamaged, and balances) and refuses it otherwise. Before replacing anything it saves a safety copy of the current books in a `backups` folder next to the company file, so a restore can itself be undone. Everyone else is signed out.

### With PostgreSQL

When the company is in PostgreSQL (usually OpenBook Server), the Backup page shows how to back it up with PostgreSQL's own tools instead of the download, schedule and restore buttons: the `pg_dump` command to schedule on the server and the `pg_restore` steps to bring a backup back, with your database's name filled in. **Export all data** works either way.

### Encrypted company files

The company file can be encrypted, so a stolen copy can't be read without the key. This is set up by whoever runs the OpenBook server (the `OpenBook:EncryptionKey` setting). Backups of an encrypted file are encrypted with the same key: keep the key safe, because without it neither the file nor its backups can be opened.

## Exporting all your data

**Backup → Export all data** downloads a ZIP with every table as a CSV file, every attachment, and a README describing each file and column. It's for taking your data elsewhere or analysing it in a spreadsheet; it isn't a backup you can restore. Passwords, keys and other secrets are left out, as are vendors' tax IDs.

## Desktop or Server

OpenBook comes in two installs of the same program:

- **OpenBook Desktop** runs on one computer. The company file is `Documents\OpenBook\openbook.db`, backups go to `Documents\OpenBook\Backups` every day, and OpenBook can only be reached from that computer's browser. Starting OpenBook opens it in your browser; starting it again while it runs just opens the browser again. It keeps running after you close the browser (so backups and other jobs can run), with an OpenBook icon in the system tray by the clock, until you quit it or sign out of Windows. Right-click the tray icon for **Open OpenBook**, **Back up now**, **Reset password…** (see [Forgotten password](01-getting-started.md#forgotten-password)) and **Quit OpenBook**. Quitting, there or with **Settings → System → Quit OpenBook**, backs up your books first (to the same place as the daily backups; the last five of these are kept), so closing OpenBook always leaves a fresh copy. If that backup doesn't work, the tray asks before quitting anyway. When a new version of OpenBook is out, it's downloaded in the background and the tray offers **Install OpenBook x.y.z** (so does **Settings → System → Updates**, which also has **Check now**). Installing backs up your books, closes OpenBook, updates it and starts it again by itself within a minute or two. It's installed on Windows from `OpenBook-Setup-x.y.z.exe` (for your Windows user, no administrator rights) and started from the Start menu; installing a newer version or uninstalling never touches the company file or its backups.
- **OpenBook Server** is for several people on several computers, who open it in their browsers. **Server for Windows** comes with the same installer (**Several people on our network**): one Windows computer in the office keeps the books in a single company file and stays on. With **Docker**, usually with PostgreSQL, whoever runs the server decides where the data lives and backs it up.

A company moved to a server with no time zone set follows the server's clock, so set one under **Settings → Company details** after moving. Backups made before a company file is encrypted stay unencrypted, and can only be restored once it's decrypted.

Whoever installs or looks after OpenBook will find the details in `docs/admin/desktop.md`, `docs/admin/windows-server.md` and `docs/admin/server.md` (HTTPS, keys, `pg_dump` backups, moving a company in).

Your books are the same either way. Some things only make sense when others can reach OpenBook (invitations to people on other computers, customer portal links, sending from the capture app on a phone, Stripe telling OpenBook about payments); on Desktop those pages say so, and everything still works on the computer itself.

Both can keep more than one company and switch between them: see [Several companies](35-companies.md).

### Moving to a server

When more people need the books, the company moves from OpenBook Desktop to OpenBook Server in one step.

**To Server for Windows, on the same computer:** quit OpenBook Desktop, run `OpenBook-Setup`, choose **Several people on our network**, and keep **Bring the company from OpenBook Desktop** ticked. The company file is checked like a restore and copied; people, passwords, two-factor sign-in and connections come along, and daily backups go to the server's own folder from then on. For another computer, whoever looks after the server uses the `bring-desktop-company` command (`docs/admin/windows-server.md`).

**To a server with PostgreSQL**, usually done by whoever looks after the server:

1. Quit OpenBook Desktop (**Quit OpenBook** on its tray icon, or **Settings → System → Quit OpenBook**), so nothing changes during the move.
2. Create an empty PostgreSQL database for the server.
3. Run the `move-to-postgres` command with the company file, the new database and both keys folders (the server guide, `docs/admin/server.md`, has the exact command). OpenBook copies the company file, checks it like a restore, copies everything into PostgreSQL and checks again: every journal entry balances, every account has the same balance, and the audit log is complete. If anything differs, nothing is moved.
4. Start OpenBook Server on the new database and sign in as before: users, passwords, two-factor sign-in, email, bank and payment connections all come along, because stored passwords and keys are re-encrypted for the server.

The desktop company file isn't changed. Keep it as a backup, but stop using it: changes made there afterwards don't reach the server. The move is recorded in the server's audit log.

## Reaching OpenBook from outside

On OpenBook Server for Windows, **OpenBook Server - Reach from outside** in the server computer's Start menu sets this up with Tailscale. Sign in to Windows as an administrator to start it. It explains each step in plain words: a free Tailscale account (use a work address), Tailscale on that computer, checking the computer's and the network's names before turning on HTTPS (they go into public lists of certificates), then **Connect OpenBook**. Tick **Customers also open invoice links, the customer portal, or pay online** on its first page if they do: only their pages are put on the internet, never the sign-in page. Its last step opens OpenBook at its new address.

The helper's first page asks **How should people reach OpenBook?** Choose **Cloudflare Tunnel: everyone uses only a web browser, at a web name you own** to have nobody install anything, or **Tailscale (with Funnel for customers)**. For Cloudflare, tick **Customers open invoice links or the customer portal, or pay online**, **Our own people sign in from home or on the road**, or both. Customers then open their links at a web address of your own such as `https://pay.smithbooks.com`, and your own people open OpenBook at one such as `https://books.smithbooks.com`. It uses a free Cloudflare account and a web name in it. OpenBook doesn't sell web names: get one yourself on Cloudflare's website (roughly $10 to $15 a year), preferably just for OpenBook rather than the one your website and email have, and wait until Cloudflare shows it as Active. Type it on the helper's **Your web name** page, press **Connect to Cloudflare**, choose the same name in Cloudflare's list and press **Authorize**, and OpenBook does the rest. Cloudflare could read what passes through it: customers' pages, and what your own people do from outside if you tick them. With Tailscale nobody in between can. Run the helper again to add or take away customers or your own people, to repair the connection, or to stop it.

At your own people's address OpenBook always asks for an approved device, because anyone on the internet can find its sign-in page there. To let someone in (yourself first):

1. They open the address, sign in with their password, and add a passkey. OpenBook says it waits for approval.
2. An administrator, in the office at OpenBook's usual address, checks it's theirs and approves it under **Settings → Sign-in and two-factor → Trusted devices**. Ask the person before approving. If nobody added it, remove it and reset their password: someone else knows it.
3. They reload the page. From then on that device signs them in.

Then finish in OpenBook, under **Settings → System → Reach from outside** (admins; it shows the steps for the way you chose, and with customers only, steps 1, 3 and 5 are yours):

1. **On the server computer**: the addresses the helper published: the one your own people open, and the one in customers' links.
2. **Use the new address**: use OpenBook at its Tailscale address (`https://…ts.net`) from now on, in the office too, with Tailscale running. Passkeys only work at the address they were made at.
3. **Customers' links**: **Use … in customers' links** puts the customers' address into "View invoice" links, the customer portal and payment pages. If you take payments online, the page says when **Settings → Online payments** still has another address, and your payment provider's webhook address needs changing too.
4. **Passkeys and approved devices**: add a passkey for yourself, approve it under **Settings → Sign-in and two-factor → Trusted devices**, then choose **Only approved devices, everywhere**. Approve each person's devices as they add passkeys.
5. **Check**: **Check the address** opens the customers' address from the server. For a Tailscale address it can only show that OpenBook answers there; the helper on the server checks that the internet can reach it.
6. **Each person who works away from the office**: invite them on Tailscale's Users page; they install Tailscale on their computer or phone, sign in, and open OpenBook at its Tailscale address.

To check it, change it or turn it off, run the helper again. For Docker or another server, whoever looks after it follows `docs/admin/remote-access.md`; the page's other steps work the same way.

## The System page

**Settings → System** (admins) shows how the server is set up: the OpenBook version, the database and where the company file is, the backups and log folders, and the company's time zone. On Server for Windows it also gives the address for other computers. On OpenBook Desktop it shows the company file, backups and log folders instead, with **Quit OpenBook**. Below that:

- **Reaching OpenBook from outside** (servers only): a link to **Reach from outside** (below); the public port, which answers only customers' links and payment webhooks; whether OpenBook believes the client addresses a proxy forwards; who may sign in (the trusted devices rule, with a link to change it); and the address in customers' links. **Check the address** opens that address from the server, as a customer's browser would, and says whether it came back to this OpenBook and by which port: the public port is what you want; the whole of OpenBook means the sign-in page faces whoever has the address. It also says when the address is on a private network, isn't found, doesn't answer, has a certificate browsers won't accept, or isn't HTTPS. Whoever looks after the server sets these up with the remote access guide (`docs/admin/remote-access.md`).
- **Background jobs**: the jobs OpenBook runs on its own (recurring documents, late fees and reminders, scheduled emails and reports, bank feeds, sales channels, scheduled backups, webhooks), each with when it last ran, whether it worked and its last failure. If automatic invoices or bank feeds seem to have stopped, look here first.
- **Alerts**: OpenBook emails the admins who have an email address (on **Settings → Users and invitations**, select the person) when a background job fails twice in a row, a scheduled backup fails, or the daily books check finds a problem, at most once a day for each. Email has to be set up (**Settings → Email**). This section lists the latest alerts, and says when one couldn't be sent and why.
- **Support file**: **Download support file** saves a ZIP to send with a bug report: the version and how OpenBook is set up (not where its folders are), the background jobs, the recent warnings and errors, and the log files of the last seven days. Email and network addresses, usernames typed at sign-in, passwords, API keys, tokens in links and the user's name in folder paths are taken out of every line. Names written into an error, such as a customer's or a bank connection's, stay in, so open the ZIP and read it before you send it. OpenBook doesn't send it anywhere: you choose where it goes. Issues on GitHub are public, so anyone can read a file attached there.
- **Recent warnings and errors** since OpenBook last started.

OpenBook also writes a log file for each day (`openbook-yyyymmdd.log`) to the log folder, keeping two weeks. By default the folder is called `logs`, next to the company file or the backups folder; whoever runs the server can choose another with the `OpenBook:LogDirectory` setting.
