# Sign-in and security — history

How the rules in `docs/dev/security.md` came about: milestone narrative, measurements and replaced decisions, moved out on 2026-12-06. The rules that hold are in that file; read this only when you need why.

## Sign-in (from the company section)

- The per-address sign-in throttle (`SignInThrottle`) dates from 2026-11-05.

## Security (L7)

- L7 was built in slices: 1 two-factor sign-in, 2 invitations, 3 permission sets, 4 single sign-on. `SignInSettings` moved out of TwoFactor.cs into its own file with single sign-on.
- L22 steps and dates: S1 customer scope, S2 customer filter, S3 what covers the whole business, S4 prices and S5 hide cost, S6 discount limit, S7 territories, all 2026-12-04; hiding list prices (S4) and prices in the line picker followed on 2026-12-06. Customer scope reached territories' customers from S7.
- Single sign-on issuer (C532, 2026-11-19): before, the configured authority was recorded as the issuer, so retyping a Microsoft tenant from domain to id stranded every link. `SsoOptionsSetup` then stopped the handler deleting `iss`, and `FormerIssuer` moves links recorded the old way.
- Single sign-on by hand: the challenge to Google's authorize endpoint was checked by hand. On 2026-11-19 a real Microsoft Entra app, with a personal account as a directory member: the tenant typed as a domain recorded `…/<tenant id>/v2.0|oid` and linked by email, retyped as the id it matched directly, and `common` accepted the consumer token and answered not-invited.
- Unreadable client secret (2026-11-24): a secret that couldn't be read used to throw while the `oidc` options were built, which happens on every request, so every request failed. It became `SsoClient.ClientSecret` null.

## Threat model fixes (2026-11-12)

- Passkeys were added on 2026-11-24.

## Trusted devices (2026-11-29)

- Built in slices, all done: 1 data and rule; 2 enforcement on every request and a session that may only add a passkey; 3 pages and API; 4 API key address lists and `OpenBook:TrustedProxies`; 5 docs (server guide, Reaching OpenBook from the internet; Windows server guide; threat model).
- MAC addresses and browser fingerprints were considered as allowlists and turned down.
