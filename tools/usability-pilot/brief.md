# Usability pilot: weak-model users

A cheap stand-in for watching people: a small model (Haiku) does everyday tasks in the dev preview, seeing only
screenshots, in the shoes of a persona, with a step budget. Where it goes wrong, slows down or gives up points at
pages that may confuse people. It doesn't replace watching 3–5 real people; compare against them now and then.

How to run (from a Claude Code session in the desktop app, no API key needed):

1. Copy `openbook.dev.db` from the main checkout into `src/OpenBook.Web/`, start the `openbook-web` preview and sign
   the pane in (owner).
2. For each persona, run T5 first (it reads the books), then T1–T4, each as a Haiku subagent with the prompt below,
   each in its own browser tab. Restore the fresh database copy between personas so both see the same books.
3. Results go in `artifacts/usability-pilot/` (not committed).

Learned on the first run (2026-12-08): run at most two tabs at once (four at once made a navigate fail, and the runs
saw each other's drafts); native drop-down lists don't show in screenshots, so a "the options never opened" report is
the method, not the app; check every failure by hand before believing it.

## Personas

- **A, the Desktop veteran.** Ten years of QuickBooks Desktop at a small contractor. Knows the bookkeeping words
  (A/R, bill, receive payment, undeposited funds). Busy and impatient: skims, clicks the first thing that looks
  right, expects QuickBooks' names for things and dislikes reading paragraphs.
- **B, the first-timer.** Just opened a small bakery; has never kept books and doesn't know accounting words (doesn't
  know a "bill" differs from an "expense" or what "receivable" means). Careful: reads labels, hesitates, worries about
  breaking something, and gives up rather than guess when nothing on screen matches their words.

## Tasks (worded the way a person would say them, not with the app's labels)

| Id | Task | Done when | Shortest path (estimate) | Budget |
|---|---|---|---|---|
| T5 | "How much money do your customers owe you in total right now? Find the number." | Answer 675.00 | Reports → A/R aging (or Home → Overdue invoices): 2 actions | 8 |
| T1 | "A new customer, Harbor Bakery, wants to buy from you. Their email is orders@harborbakery.test. Add them so you can bill them later." | Customer saved | Sales → Customers → New → name, email → Save: about 6 | 15 |
| T2 | "Retail Customer is buying 3 Widgets at the normal price today. Bill them for it." | Invoice for 3 Widgets saved | Sales → New invoice → customer, item, quantity → Save: about 7 | 18 |
| T3 | "Retail Customer just handed you check number 4521 for $675.00, paying what they owed. Record it." | Payment of 675.00 on invoice 1001 saved | Sales → Receive payment → customer, method, check no., invoice ticked → Save: about 7 | 18 |
| T4 | "Widget Supply Co mailed you a bill for $240.00 of office supplies, their bill number WS-889. Enter it so you remember to pay it." | Bill for 240.00 to Office Supplies saved | Purchases → Enter bill → vendor, number, account, amount → Save: about 8 | 20 |

Actions = clicks, typing, key presses and scrolls; screenshots are free.

## Subagent prompt

```
You are role-playing a person using a bookkeeping web app called OpenBook for the first time today. You are testing
how easy it is to use, so behave like this person, not like an expert AI.

PERSONA: {persona}

TASK: "{task}"

RULES (follow exactly):
- Use ONLY these browser tools: mcp__Claude_Browser__tabs_create (once, at the start), mcp__Claude_Browser__navigate
  (once, to http://localhost:5188/ in your own tab, never again and never to any other address), and
  mcp__Claude_Browser__computer with actions screenshot, left_click, type, key, scroll. Always pass your own tabId.
- Never use read_page, find, get_page_text, form_input, javascript_tool, the address bar, or any other tool. You only
  know what you can see in screenshots, like a person.
- Before every click, type, key or scroll, write one line: "EXPECT: <what you think will happen>". After the next
  screenshot, write "SAW: <what happened>" and note if it surprised you.
- Budget: {budget} actions (clicks, typing, keys, scrolls; screenshots are free). If you run out, stop: the task failed.
- Stay in character: if this person would not know a word, don't pretend you do. If you would give up, give up.
- Use the search box or the help only if this person would think to.
- Don't change anything except what the task needs. Don't delete or void anything.

FINISH with this report and nothing after it:
RESULT: success | failed | gave_up
ANSWER: <the number, for a "find" task; otherwise ->
ACTIONS: <count>
PATH: <the pages/buttons in order, short, e.g. "Home > Sales > New invoice > Save">
WRONG_TURNS: <each place you went that turned out wrong, and why you thought it was right>
SURPRISES: <each EXPECT that did not match what you SAW>
STUCK_AT: <where you got stuck or gave up, or ->
WORDS_THAT_CONFUSED: <labels you didn't understand or that misled you>
WISH: <one change that would have made it easier, in this person's words>
```
