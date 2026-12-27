# Email: writing, previewing and sending

Invoices, estimates, credit memos, sales receipts, statements, purchase orders and donor letters can all be emailed from their pages. You write the message beside a live preview of what the customer will see, in the look of the document's design, and every email sent is kept on the record it was about.

Before OpenBook can send email itself, an administrator sets up **Settings → Email** (see [Sales](04-sales.md#sending-it)). Until then you can still write the email here and send it from your own email program: see [Sending from your own email program](#sending-from-your-own-email-program).

## The communications center

**Settings → Communications center** gathers everything that goes out to customers and vendors on one page, so you needn't hunt through **Settings** for it. A card for each part says how it's set now and opens its page: **Email** (how mail is sent), **Invoice and form designs** (how invoices, statements and orders look), **Email messages** (the wording of each email), **Text messages**, **Late fees and reminders**, and the **Print queue**. Under them, **What each email says** lists every kind of email with its subject and whether it's still the usual wording, each with **Change**, and **Sent lately** lists the latest 50 emails and texts sent from OpenBook, newest first: when, by email or text, what it was about (opening that document or customer), who it went to, its subject or message, and who sent it. Someone with a permission set sees only those about records they can open: without payroll no pay stubs or W-2s, and with only their own customers none of anyone else's.

The email, form design, email message and text message pages each have a **Communications center** button at the top to come back. The page needs the accountant role; parts only an admin can change (email and texts) are greyed out for others but still say how they're set.

## Sending through Microsoft 365 or Outlook.com

Microsoft is closing password sign-in for sending email. From the end of December 2026 it's switched off for existing organizations unless an administrator turns it back on, and new organizations don't have it. OpenBook signs in Microsoft's own way instead:

1. On **Settings → Email**, choose **Send with an SMTP server** and, under **Signs in with**, **Microsoft's sign-in**. Leave the server empty (it becomes `smtp.office365.com`; for Outlook.com enter `smtp-mail.outlook.com`) with port 587 and STARTTLS. Enter the **From address** and save.
2. Follow **Setting it up, step by step** under **Microsoft's sign-in** on the same page. Your Microsoft 365 administrator registers an app for OpenBook and copies two ids (and, on OpenBook Server, a client secret) into the form.
3. Press **Sign in at Microsoft**, sign in as the mailbox the email is sent from, and send a test message.

If the sign-in is withdrawn (a changed password can do that) or the app's client secret ends, sending stops with a message saying what to do. To send from a shared mailbox, enter its address as the **User name** and sign in as someone allowed to send as it.

## Writing an email

Open the document and select **Email**. The page has the message on the left and the **preview** on the right:

- **To**: filled in from the customer's (or vendor's, or donor's) email address. Several addresses are separated by commas. **Add Cc or Bcc** shows two more boxes; addresses the customer is set to have copied are already in **Cc**.
- **Subject** and **Message**: filled in from the wording for that kind of email (below). Change them as you like; the changes are for this email only.
- **Design**: shown when you have more than one design. It changes the email's look and the PDF together, for this email only.
- **Send the invoice**: for customers, **With the PDF attached**, **As a link to view it, nothing attached**, or **Both**. It starts at what the customer is set to get.
- **When** (invoices only): **Send now** or **Send later, on** a date and time in the company's time zone. An invoice voided, paid in full or written off by then isn't sent: the email is cancelled and the list says why.

The preview shows the **From**, **To**, **Cc** and **Subject** lines, the attachment's name, and the message as it will arrive. It changes as you type. **Attachment** (or the attachment's name) shows the PDF that goes with it, in the design chosen. Things to fix before sending (an address that isn't one, a link that can't be made) are listed under the preview.

**Send a test to me** sends exactly that email to your own address (the one on your user, else the address email is sent from), with "[Test]" before the subject. Nothing is marked as sent and its buttons don't work.

**Send** (or **Send or schedule** on invoices) sends it.

### Sending from your own email program

**Open in my email program** saves the email as a file (ending `.eml`) with the PDF attached, as it would go. Open it from your downloads: Outlook, Windows Mail, Apple Mail and Thunderbird show it ready to send, with the To, Cc, subject and message filled in, and you press **Send** there. It's the only way to send on the page while email isn't set up; once it is, the button stays beside **Send**. OpenBook doesn't know whether you sent it, so the document isn't marked as emailed and nothing is added to **What was sent**. Webmail such as Gmail can't open these files: use **Download the PDF** and attach it to a new email instead.

### Formatting

The buttons above the message add simple formatting, which is also what you would type:

- **B**: `**bold**`, **I**: `_italics_` (Ctrl+B and Ctrl+I in the message box).
- **Link**: `[text](https://example.com)` (Ctrl+K).
- **• List** and **1. List**: lines starting with `- ` or `1. `.

One line break in the message is one line break in the email. Only `https://`, `http://` and `mailto:` links are kept; pictures from other sites aren't loaded.

### Buttons in the email

- **Pay now**: on open invoices when online card payments are on ([Online payments](11-online-payments.md)).
- **View invoice** (estimate, credit memo, receipt): when the document goes as a link. The link opens the document as it is at that moment, without signing in.

Every email also has a plain-text copy for mail programs that don't show formatting, with the buttons written out as addresses.

## How emails look

Each design has an **Email look** (**Settings → Invoice and form designs**, open a design, **Email look**):

- **With the logo, over a band of the accent color** (the usual).
- **Simple**: the company name in the accent color, no logo.
- **Plain text only**.

The design's **Footer** closes every email, under your company's name, address, phone and email. An email uses the same design as its PDF: the customer's own design, else the design for that kind of document, else the default (see [Printed forms](27-printed-forms.md)).

## The wording of each email

**Settings → Email messages** lists every kind of email (invoice, estimate, credit memo, sales receipt, statement, purchase order, gift acknowledgment, giving statement, scheduled report, invitation, payment receipt) with its subject and whether it's still the usual wording. It needs the accountant role.

**Change** opens the wording beside a preview with sample values. Words in braces are filled in when an email is written: click one under **Fill in** to add it where the cursor is (hover over it to see what it means). For example an invoice can use `{customer}`, `{number}`, `{date}`, `{due}`, `{total}`, `{balance}`, `{terms}` and `{company}`. A word in braces the email doesn't know (a typing slip like `{amout}`) is pointed out under the preview and can't be saved.

A line whose fill-ins all come out blank is left out: the estimate's "It's valid until {valid_until}." disappears for an estimate without an end date.

**Preview in the look of** shows the wording in another design's look. **Save**, or **Go back to the usual wording**.

### Payment receipts

A customer payment's page has **Email receipt**: a thank-you that says how much was received, how it was paid (`{paid_by}`, "by check no. 1042"), a line per invoice it paid with what's still owed on each (`{applied}`), any amount kept as credit (`{credit}`) and the customer's balance afterwards. Nothing is attached: the message says it all. It's sent and kept in the payment's email history like any other.

Payment reminders are worded on **Sales → Collections → Settings** ([Collections](10-collections.md)), with the same formatting buttons, fill-ins and preview.

## Customers' email preferences

On a customer's page, **Email**:

- **Copy every email to**: up to five addresses (their accounts payable inbox, say), filled into **Cc** on every email to them, reminders and statements included.
- **Send their invoices, estimates, credit memos and receipts**: **With the PDF attached**, **As a link to view it**, or **Both**.

Links need the address customers open OpenBook at: an administrator enters it in **Settings → Email** (**Address customers open OpenBook at**, for example `https://books.example.com`; it must be reachable from the internet). Until then, emails to customers set to links carry the PDF instead, and the email page says so. On OpenBook Desktop, OpenBook is only on your computer, so links can't be opened by customers: leave the address empty (the page says so) and customers get the PDF.

## What was sent

Each document's page (and the customer's page, for statements) lists **Emails sent** (the [communications center](#the-communications-center) lists the latest from every document together): the subject, who it went to and when, and by whom. Open one to see its copies, what was attached and the message as sent. For an email sent as a link it shows whether it has been opened (first and last time), and **Turn the link off** stops that link working at once; sending the document again makes a new one.

Every send is also in the audit log (**Emailed**), and a changed wording is recorded there as well.

## Sending by text message

Invoices, estimates, credit memos and sales receipts can also go to the customer as a text message with a link to view the document (and, for an open invoice that can be paid online, a link to pay it). Texts go through your company's own Twilio account, which charges for each one.

### Setting it up

An administrator opens **Settings → Text messages** and enters, from the [Twilio Console](https://console.twilio.com):

- **Account SID** and **Auth token**, from **Account Info**. The token is stored encrypted and never shown again; enter a new one to change it, or tick **Remove the saved auth token**.
- **Send from**: one of your Twilio numbers that can send texts (written with + and the country code, or as you'd dial it at home), or a messaging service SID (it starts with MG).

**Send a test** sends a short text to the number you type, to check the settings. Texts carry a link, so they also need the address customers open OpenBook at (**Settings → Email**, see [Customers' email preferences](#customers-email-preferences)).

In the US, carriers block business texts from numbers that aren't registered: register yours for A2P 10DLC in the Twilio Console (**Messaging → Regulatory compliance**), or verify a toll-free number. Other countries have their own rules; Twilio's console lists them.

### The customer's agreement

A customer is texted only once someone has recorded that they agreed to get texts. On the customer's page, **Text messages**:

- **Mobile number**: the number texts go to. It starts with their phone number when that reads as a number texts can go to. Numbers from abroad start with + and the country code.
- **They agreed to get texts at this number**: tick it only once they've said yes (in writing is best). The card shows when it was recorded. Changing the number clears it: the new number needs agreeing to again.

Every text ends with "Reply STOP to opt out." A customer who replies STOP gets no more texts from your Twilio account; the next time OpenBook tries, Twilio refuses it, the tick is taken off the customer and the page says why. If they reply START later, tick it again.

A sub-customer billed with its parent is texted at the parent's number, as its emails go to the parent.

### Sending a text

Open the document and select **Text**. The page shows who it goes to and the message, filled in from the usual wording, with what the customer will get beside it. It changes as you type, and shows how long the text is: Twilio charges for each part, 160 characters long (70 when the text has an emoji or another character outside the usual text alphabet, such as a curly quote). The customer sees one message.

The message can use the same fill-ins as the email for that document ({customer}, {number}, {balance} and so on), plus **{link}**, which opens the document and must stay in, and on invoices **{pay_link}**. A line whose fill-ins are all empty is left out, so "Pay online: {pay_link}" disappears when the invoice can't be paid online. Changes are for this text only.

When something stops the text going (texts aren't set up, the customer hasn't agreed, they have no mobile number), the page lists it, links to the customer's text settings, and **Send text** is greyed out.

**Send text** sends it. The document's page lists it under **Texts sent**: the number, when and by whom, the message as sent (the link shows as "(link)"), Twilio's id for it, and whether the link has been opened, with **Turn the link off**. Every text is also in the audit log (**Texted**). Texting a document doesn't mark it as emailed.

## Sending to many at once

**Email statements** on the Print page ([Printed forms](27-printed-forms.md)) and **email every donor with an address** for giving statements ([Nonprofits](23-nonprofits.md)) send each one the usual wording for that kind of email, with their copies, in their own design (giving statements in the default design). Those without an email address are listed, not sent.
