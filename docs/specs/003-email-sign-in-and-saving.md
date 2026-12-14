# 003 — Email sign-in and saving the current coloring page

**Status** · Implemented on 2026-12-13. Approved by the user on 2026-11-21.

## Goal and scope

A guest can choose “Zachowaj tę kolorowankę na swoim koncie”, verify an email address, and keep the exact page already on screen. The same sign-in flow is available from the home screen. Future recordings made while signed in belong to that account from submission. This covers stage 3 of the [roadmap](../roadmap.md), including the account ownership needed for stage 4. Browsing history, production email and cloud deployment are outside this slice.

At `b956652`, the [guest flow](002-guest-voice-to-coloring.md) already supports recording, status, preview, PNG download and print. Submission always creates or reuses a guest session. Status and image reads share `GuestGenerationReader`. The database has a nullable `user_id` and a required `guest_session_id`, and Flyway migrations V1–V3 already exist. Reuse the current generation endpoints, worker and stored images. [Product requirements](../product.md) · [Architecture](../architecture.md) · [Engineering guidelines](../development-guidelines.md)

## User experience

1. “Zaloguj się” in the top-right corner opens the dedicated login and registration screen at `/login`. The save action below a successful guest preview opens the same screen and keeps the current generation ID in page memory. Cancel and browser Back return to the originating screen. Signing in from the header alone leaves guest pages unassigned.
2. Show the destination address and a single code input that supports paste and leading zeroes. Offer “Wyślij kod ponownie” after 60 seconds and “Zmień adres”. Explain invalid input, incorrect or expired codes, exhausted attempts and temporary delivery errors in Polish. Preserve the preview so the user can return to it after a recoverable failure. Neither the sign-in form nor account controls appear on the printed page.
3. Successful verification signs the user in. In the save flow, immediately claim the selected result and show “Kolorowanka zapisana na Twoim koncie” only after the server confirms ownership. A transient claim failure leaves the user signed in and offers “Ponów zapis”. Expired guest access instead shows “Dostęp do tej kolorowanki wygasł”. A fresh login never bulk-imports other guest results.
4. Restore signed-in state when the app opens. Show the verified address and “Wyloguj się” in the top-right corner of the home screen. Logout clears account-only previews, pending save intent and cached account state. Guest recording remains available. Expiry during an account-owned job offers sign-in again to reopen that job with the same account.

## API contract

Use the existing same-origin Angular proxy. Responses involving identity, challenges or private results use `Cache-Control: no-store`. All browser mutations, including anonymous code requests, verification, logout, claim and recording submission, require the existing exact `Frontend:Origin` check and reject missing or mismatched origins with 403. Auth endpoints return JSON or `ProblemDetails` instead of login redirects.

| Request | Result |
| --- | --- |
| `POST /api/auth/challenges` with `{ email }` | Request or resend through one endpoint. On accepted local delivery return 202 with `challengeId`, `expiresAt` and `resendAt` in UTC. Same contract for new and known addresses. Invalid email returns 400, cooldown returns 429 with `Retry-After`, and delivery failure returns 503. |
| `POST /api/auth/verify` with `{ challengeId, code }` | On success set the account cookie and return 200 with the verified email. Return stable codes for invalid, expired/superseded or exhausted challenges. A replay cannot issue another session. |
| `GET /api/auth/session` | Return 200 with `{ authenticated: false }` or `{ authenticated: true, email }`. Read-only. |
| `POST /api/auth/logout` | Invalidate the current account session, expire its cookie, and return 204. Safe to repeat. |
| `POST /api/generations/{id}/claim` | Require sign-in (401 otherwise). Return 204 for a successful claim or a retry by the same owner. Return the existing uniform unavailable response (404) for every other ineligible result. |

## Codes, delivery and sessions

- Accept a single valid mailbox address with a dotted DNS domain. Trim surrounding whitespace and use one case-insensitive lookup key for both challenges and accounts. Preserve the verified display address. Do not collapse provider-specific aliases. Enforce uniqueness in PostgreSQL.
- Generate a uniform six-digit code with a cryptographic RNG, valid for 10 minutes. Store a keyed verifier bound to the challenge ID, using a backend-only random key in .NET User Secrets and a constant-time comparison. The application must keep addresses, plaintext codes, verifiers and credentials out of logs, URLs and test artifacts. The code appears only in the delivered message and transient verification input.
- Serialize issuance per normalized address across backend processes, including the first request. Limit issuance to one per 60 seconds, including after the fifth incorrect attempt. A resend gets a fresh ID and immediately supersedes the previous code. Persist challenge state before SMTP delivery. On failed or ambiguous delivery invalidate that specific challenge, return a retryable error, and preserve the cooldown. A late delivery callback must never reactivate a superseded challenge.
- Use a transaction and database time to check the current challenge, expiry, remaining attempts and consumption. Count wrong guesses atomically. The fifth wrong guess closes the challenge. A valid code atomically consumes it, creates or reuses the account, and creates one session. Issue the cookie only after commit. If the success response is lost, the user can request a fresh code and sign into the same account. Expired challenge data can be removed after the cooldown ends.
- Use ASP.NET Core cookie authentication with a dedicated host-only `HttpOnly`, `Secure`, `SameSite=Strict` account cookie scoped to `/api`. Use a persistent ticket with a fixed seven-day expiry and sliding renewal disabled. Reference a server-side session ID and validate it on account requests so logout also invalidates replay of that ticket. Keep the 24-hour `coloring_guest` cookie independent. Persist Data Protection keys in a private per-user directory outside Git, the web root and generation storage, with a stable application name. Isolate key rings and verifier secrets in tests. Verify secure-cookie round trips on the documented Chromium localhost setup and HTTPS phone origin.
- Use **Mailpit** as the local development mailbox. Add a pinned official Compose image with SMTP on loopback port 1025 and its inbox on loopback port 8025. Configure a local sender, disable external forwarding and use an ephemeral mailbox for the demonstration. README instructions should let a reviewer submit a test address, open the local inbox and copy the code. Automated tests inject an in-memory mail adapter. A mailbox outage affects sign-in, while health and guest generation remain usable. [Mailpit Docker documentation](https://mailpit.axllent.org/docs/install/docker/)

## Persistence and ownership

- Add Flyway V4 and corresponding EF mappings for accounts, challenges and account sessions. Add the account FK to the existing `user_id`. Allow a nullable guest FK and enforce exactly one owner per generation, including pending and failed jobs. Existing V3 rows, including those with expired guest tokens, remain attached to their original guest session. Preserve generation IDs, files and metadata on upgrade. Keep deletion restricted for referenced owners.
- Choose the owner on the server when accepting a recording. A valid account takes precedence and creates an account-owned job without creating a guest session. Anonymous submissions retain the 002 path. Share the status/image ownership rule across preview, download and print: the account owner can read its own row, or a valid guest credential can read a still-unclaimed row assigned to that guest. Possession of an ID alone grants no access.
- Claim with one conditional database update, checking successful status, the unassigned account field, and the submitting guest's matching unexpired digest at update time. Set `user_id` from the authenticated principal and clear `guest_session_id` together. If no row changed, confirm same-account ownership before acknowledging a retry. Two different accounts racing for one page can never both acquire it. Preserve access to other results of that guest. Claiming performs no file writes and calls no AI provider.

## Acceptance and verification

| Scenario | Required evidence |
| --- | --- |
| Registration and returning login | No account before verification. Different casing of the same verified address resolves to one account. Concurrent valid verification consumes the challenge once. Test wrong codes, fifth attempt, exact expiry, resend boundaries, delayed/failed delivery and concurrent issuance against PostgreSQL. |
| Save the current page (AC-07, AC-09, AC-13) | Generate two different guest results. Save one through the CTA on a new account and repeat with a returning account. Assert original generation ID, PNG bytes/key, transcript, prompt, keywords and creation time survive. Assert the other page is unassigned and provider call counts do not change on claim or retry. |
| Access and ownership (stage 3 part of AC-06) | Cover pending and successful account jobs, two browser sessions, both cookies present, an expired or foreign guest, unsuccessful jobs, same-owner replay and competing claims. Former guest credentials and other accounts cannot fetch the claimed result via status, inline PNG or attachment. |
| Account session (AC-15) | Cookie survives browser and backend restart with persistent keys, expires exactly seven days after verification despite activity, and loses access immediately after logout, including with a saved copy of the old cookie. Missing/foreign origins cannot mutate state. |
| Upgrade and UI (AC-11) | Exercise fresh Flyway migration and upgrade from populated V3. Use xUnit/PostgreSQL, Vitest and existing Playwright host with controlled AI/mail. Cover standalone login and CTA, keyboard/mobile layout, claim retry, cancellation and logout. Separately verify an actual email via local Mailpit. Run the repository's existing build, formatting and test commands. |

## Approved decisions and implementation plan

The approved choices are a six-digit code, case-insensitive email identity, a loopback-only Mailpit inbox and a claim immediately after sign-in whose failure can be retried independently. The existing 10-minute validity, five attempts, 60-second cooldown, 24-hour guest access and seven-day account session come from earlier approvals. The history list and its acceptance criteria follow in stage 4.

1. Add V4, EF mappings and local mail/secret/key configuration. Verify a populated upgrade.
2. Implement challenge issuance, verification, session lookup and logout. Test delivery failures and database races.
3. Extend generation ownership, reads and atomic claim. Verify guest regressions and account isolation.
4. Connect the Polish UI, add browser scenarios, document the local demo, and report acceptance results for review.
