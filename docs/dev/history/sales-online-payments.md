# Getting paid online — history

How the rules in `docs/dev/sales-online-payments.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Getting paid online (L3, slice 4)

- This section was part of `docs/dev/sales.md` until 2026-12-06, when it moved to its own file. L3 slice 4 started with Stripe payment links, the customer portal and receipt OCR.
- Estimates in the portal: added 2026-11-03.
- PayPal and Square: added 2026-11-19 beside Stripe.
- Square was checked live in Square's sandbox on 2026-11-26.
- Refunds from OpenBook, saved cards and automatic payment (Stripe only), and closing open links on a key removal or a `Sandbox` switch (`CloseAllAsync`): added 2026-11-24.
