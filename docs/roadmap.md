# ColoringApp — Implementation Roadmap

Status: Approved sequence, scope, and completion criteria
Approval date: 2026-11-14
Flyway migration decision and repository status updated: 2026-11-15
Local development sequence approved: 2026-11-19
Target: Local university demonstration by the end of December 2026

Sources: [product.md](product.md), [architecture.md](architecture.md), [development-guidelines.md](development-guidelines.md), and [AGENTS.md](../AGENTS.md).

This roadmap defines implementation order and outcomes. It does not replace approved feature specifications or resolve open architectural decisions. Prepare detailed specs just before the relevant work, using the agreed advanced-model workflow. Later stages deliberately remain less detailed.

## Sequence and working rules

Local foundation → guest generation → accounts and claiming → history → local acceptance.

- Every stage includes its own tests, error handling, and documentation updates.
- A stage can consist of multiple small implementation tasks and commits.
- Resolve material prerequisites before starting dependent work. Independent work can continue while a prerequisite is being resolved.
- Substantial implementation requires an approved spec in `docs/specs/`; small changes may use agreed conversation scope.
- Specifications and substantive design revisions use an advanced reasoning model such as GPT-6 Astra. An appropriate model such as Sol or Luna may implement the approved scope.
- The user reviews code and explicitly authorizes commits and pushes. Roadmap or spec approval does not authorize Git publication.
- Approved pushes to `main` run GitHub Actions checks.
- Do not add deferred production features such as generation quotas, payments, or search to these stages.

## Stage 1 — Local foundation and CI

**Goal:** Establish a reproducible local application and a working verification pipeline.

**Scope:**

- Retain the existing .NET API project and create the Angular frontend within the agreed repository layout.
- Connect the frontend to the API and the backend to PostgreSQL running locally in Docker.
- Establish Flyway SQL migrations and run the same scripts locally and in database integration tests.
- Establish development configuration, stable compatible tool versions, formatting, linting, and the initial test setup.
- Add GitHub Actions checks for the projects implemented at this stage.
- Document prerequisites, local startup, and verification commands.

**Prerequisites:** Approve the [foundation specification](specs/001-project-foundation.md) and its tool baseline. The workspace now has a Git repository on `main` and a configured GitHub remote; hosted Actions execution remains to be verified after an explicitly authorized push. Commits and remote publication remain subject to user review and approval.

**Completion criteria:**

- The application starts using the documented instructions.
- Angular communicates with the API, and the backend can reach the local PostgreSQL instance.
- Flyway initializes an empty database, validates the applied migrations, and safely does nothing when rerun without new scripts.
- Initial meaningful checks run locally and in GitHub Actions and pass.
- Startup and verification use the local and disposable test environments documented in the README.

**Dependencies:** Approved design documents and foundation spec.

## Stage 2 — Guest voice-to-coloring flow

**Goal:** Deliver the product's main user journey without requiring an account.

**Scope:** Voice recording, temporary private audio storage, guest access, persistent generation jobs, background processing, the full OpenAI sequence, image verification, result storage, polling, preview, PNG download, and printing.

**Prerequisites:** Resolve the input formats and technical bounds, job deadlines and ownership, stale-job handling, guest-session details, moderation rules, provider-side retention, image dimensions, and cleanup/retention of failed attempts and rejected outputs. Confirm model access and evaluate the chosen models on representative inputs.

**Completion criteria:**

- A guest can record a permitted Polish description and obtain a previewable, downloadable, printable coloring page.
- Input and output policy rejections and technical failures produce the appropriate messages without exposing rejected images.
- Status and result access require the proper guest authorization and obey the 24-hour access policy.
- Successful guest generations retain the required text, keywords, and image indefinitely.
- Audio is deleted after terminal outcomes, and orphan cleanup is verified.
- Pending jobs survive restart; abandoned in-progress jobs fail safely without blindly repeating image generation.
- Automated tests exercise the important success, access-control, concurrency, and failure paths; real integrations are checked separately.

**Dependencies:** Stage 1 and approval of specification 002. Verify OpenAI access before enabling the real integration.

## Stage 3 — Accounts and saving the current result

**Goal:** Let users verify their email, sign in, and keep the coloring page that prompted registration.

**Scope:** Backend-managed accounts and email codes through a local mailbox, authenticated cookies, logout, and atomic assignment of an existing guest result to an account.

**Prerequisites:** Configure Mailpit and persistent local cookie keys as specified in [specification 003](specs/003-email-sign-in-and-saving.md).

**Completion criteria:**

- Email verification creates a new account or signs into the existing account, following the approved validity, attempt, and resend rules.
- A successful save flow assigns the exact existing guest generation to the authenticated account without regenerating it.
- Subsequent authenticated generation is associated with the account; the history UI follows in stage 4.
- Logout and fixed seven-day authenticated session expiry work as specified.
- Tests cover expiry, single consumption, authorization, concurrent verification/claiming, and failures.

**Dependencies:** Stage 2 and an approved authentication and claiming specification.

## Stage 4 — Account history

**Goal:** Make saved coloring pages useful on later visits.

**Scope:** Browse the current user's successful generations with thumbnails, dates, recognized descriptions and a count of displayed and total entries. Open, download and reprint stored images.

**Completion criteria:**

- A user sees only their own successful generations, including claimed guest results and later authenticated generations.
- The user can see how many coloring pages are displayed and how many are saved on the account.
- Results remain available after signing in again.
- Opening, downloading, and printing use stored images without another AI generation call.
- Empty history and relevant error/access states are handled.

**Dependencies:** Stage 3 and an approved history specification.

## Stage 5 — Local acceptance and demonstration

**Goal:** Verify the complete MVP flows locally and prepare the university demonstration.

**Scope:** End-to-end verification, real AI checks, desktop and mobile browser checks, microphone and local inbox testing, printing, defect correction, and startup and demo documentation.

**Completion criteria:**

- Verify the functional acceptance criteria in [product.md](product.md) in the local environment.
- Confirm real microphone use, Polish transcription, moderation, coloring-page quality, verification through the local inbox, and printing on the approved demonstration device. The user scoped the physical-device rehearsal to desktop Chrome on 2026-12-14. Playwright covers the narrow layout.
- Required automated checks pass; failures discovered during acceptance are resolved or explicitly discussed with the user before claiming completion.
- Documentation describes setup, the demonstration flow, and known limitations.

**Dependencies:** Stages 1–4. Tests are developed throughout those stages. This stage verifies the integrated result.

## Current implementation and next task

The foundation is implemented in commit `caccd62`. Review on 2026-11-16 confirmed successful backend and frontend builds, 9 backend tests, 9 frontend tests, and 4 Chromium scenarios. Hosted GitHub Actions verification remains pending in the available evidence, as recorded in [specification 001](specs/001-project-foundation.md).

The [stage 2 guest generation flow](specs/002-guest-voice-to-coloring.md) was implemented in `7c2824a`. The current backend uses the OpenAI .NET SDK and local private storage. [Stage 3 email sign-in and saving the current result](specs/003-email-sign-in-and-saving.md) was implemented in `084e342`, followed by the dedicated login screen and recording cancellation.

[Stage 4 account history](specs/004-account-history.md) was implemented in `50ef170` and verified locally on 2026-12-13 against the existing V4 data model. The user approved [specification 005 for local acceptance and the university demonstration](specs/005-local-acceptance-and-demo.md) on 2026-12-14. Local MVP acceptance passed all 15 criteria on 2026-12-14. The [README walkthrough](../README.md#university-demonstration) describes the desktop rehearsal and dependency recovery.

## Readiness and open decisions

The project-level documents provide the baseline for the next feature specification. They are not a complete implementation contract for every future feature. The open-decision table in [architecture.md](architecture.md) remains authoritative; each stage above identifies the prerequisites relevant to it.

Choose supported target browsers and concrete quality/timeout checks with the relevant feature specs. A Chromium CI run alone does not verify mobile microphone behavior or printing. Review current model availability during integration rather than assuming that design-time documentation proves account access.
