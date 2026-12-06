# Simple view, navigation, pickers and accessibility — history

How the rules in `docs/dev/ui.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Simple view (L14)

- Built in slices: the centers were slice 2, the simpler forms (`<MoreOptions>`) slice 3, setup, reports and dashboard slice 4.
- The sales receipt form took a `?customer=` preset when the centers' "New transaction" links were added.

## Usability pass (2026-11-02)

- `<FormAccess>` reached every record page's own forms on 2026-11-13 (detail pages' void, return and undo forms, edit pages, toggles, the recurring lists, budgets).
- `ViewPreference.Mode` became nullable when the menu style was added, so choosing only a menu style doesn't pin a view.
- Area icons were added on 2026-11-21. The reason for icon plus text came from research on menus.

## Pickers

- Typing (2026-11-11): the picker's box was `value="@_text"` with `@oninput`. Each keystroke's render wrote that keystroke's text back into the box, so characters typed meanwhile were lost. The browser tests found it at full typing speed; the box was then bound.

## Accessibility (2026-11-13)

- `EveryRecordKind` was added on 2026-11-14; with it the crawl reached all 345 pages (as of 2026-11-13/14).
- The rules listed under "Rules from the checks' findings" are what the first run found, and how each was fixed: empty `<th>` over button and checkbox columns, import pages' file boxes without a label, search boxes and navs without their own `aria-label`, a "not found" page with no title or `<h1>`, white `button.danger` text failing contrast on the dark theme's light red, the form designer's unused columns muted with `opacity`, small link buttons under 24px and the audit log's record cell wrapping.
- `.split-grid` and `dl.facts` columns used to be forced wider by a long path or a scrolling table, before `minmax(0, 1fr)`.

## Line grids (L20 E3, 2026-11-30)

- `BankLinesEditor` and the settlement page's lines became line grids on 2026-12-04.
- The "Add line" button was removed when the waiting blank line came in.

## Lists 100 at a time (L20 E7, 2026-12-01)

- `page=` replaced `skip=` on the journal, registers and audit log; `ShowMore` and `?count=` were removed.
