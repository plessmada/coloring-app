# 004 — Account history

**Status** · Implemented on 2026-12-13. Approved by the user on 2026-12-13 with displayed and total counts.

## Goal and scope

A returning user can find a coloring page by its picture, original date and spoken description, then reopen, download or print the same stored PNG. History includes successful recordings submitted while signed in and guest results explicitly saved through [specification 003](003-email-sign-in-and-saving.md). It works for existing accounts and images as soon as the feature is available.

This is [roadmap stage 4](../roadmap.md). Guest history, search, filters, folders, renaming, deletion, sharing and regeneration are outside this scope. [Product requirements](../product.md) · [Architecture](../architecture.md) · [Engineering guidelines](../development-guidelines.md)

## User experience

1. After session restoration, show “Moje kolorowanki” beside the signed-in account controls. Open a dedicated `/history` screen. Provide “Wróć do tworzenia” and support browser Back. Preserve the current home result, including an unsaved guest page. Opening history never claims it. Keep the history action unavailable during microphone permission, recording, upload, processing and an active save. Preserve existing cancellation and job recovery behavior.
2. Load the newest 12 entries on each fresh visit. Show a responsive grid of portrait thumbnails, the original generation date and time in Polish using the browser's local time zone, and the recognized description. Display the transcript as plain text. A long description may be shortened on the card and must be readable in full in the preview. Keep controls keyboard-accessible and provide a descriptive accessible name for each entry.
3. Show the total beside “Moje kolorowanki” on first load, so users can see the size of their collection before scrolling. Below the grid, show “Wyświetlono 12 z 37” beside “Pokaż więcej”. Count distinct cards currently in the list, including cards with a missing thumbnail. Append one batch per activation and announce the updated count to screen readers. A failed request preserves both counts and offers retry. Keep the final count visible, for example “Wyświetlono 37 z 37”, and hide “Pokaż więcej” when there is no next cursor. For an empty account show zero in the heading and the empty state below.
4. Selecting a card opens the full image and description. Offer “Pobierz PNG”, “Drukuj” and “Wróć do historii”. Returning from preview, including via browser Back, restores the loaded cards, both counts, scroll position and focus to the selected card. Reuse the [existing result actions](002-guest-voice-to-coloring.md) and their access checks. Print only the selected full-size image on one portrait A4 page, even if another result is open on the hidden home screen.

### Empty, unavailable and expired states

- Announce loading. Only a successful empty first page shows “Nie masz jeszcze zapisanych kolorowanek” and an action returning to the recorder. On a service failure show “Nie udało się wczytać kolorowanek” with “Spróbuj ponownie”.
- If one thumbnail fails, keep the card and let the user try the original. If the original is unavailable, explain this in Polish, disable download and print, and allow return to the list. Other entries remain usable. A failed download or print check can be retried without leaving the preview.
- On a direct visit to `/history`, resolve the session before displaying private content. Offer the existing `/login` flow to signed-out visitors and load the signed-in account's history after verification. Cancellation returns home. Reauthentication from history carries no guest save intent.
- On logout, confirmed expiry or account change, clear history, selected image and transcript, discard outstanding responses and revoke any object URLs. Explicit logout returns home. Back navigation must not restore private data from a previous session. On a 401 or an unexpected loss of image access, recheck the session and distinguish an expired session from one missing file. Keep history in page memory only.

## API and data

At `1899c6f`, Flyway V4 already supplies generation ownership and an account index. The existing `AccountCookies.AppliesTo` and `no-store` middleware cover `/api/generations`. Keep the new read endpoints under this prefix. Both require a validated account session and return `401 sign_in_required` for anonymous, guest-only, expired or revoked sessions.

| Request | Contract |
| --- | --- |
| `GET /api/generations/history` with optional `?cursor=…` | Return 200 with `{ items, totalCount, nextCursor }`. Each item contains only `id`, `createdAt` (UTC ISO 8601), `transcript`, `thumbnailUrl` and `imageUrl`. URLs are relative. An empty account returns `{ items: [], totalCount: 0, nextCursor: null }`. |
| `GET /api/generations/{id}/thumbnail` | After checking the current account and successful status, return a 256 × 384 PNG derived in memory from the approved original. Use the existing uniform `404 generation_unavailable` for foreign, guest-owned, unsuccessful or missing results and missing files. |
| Existing `GET /api/generations/{id}/image` | Use the original PNG for full preview and `?download=true` for download. Reuse the current authorized status check before opening the print dialog. Preserve the existing guest result flow. |

- For the list and thumbnails, derive the owner exclusively from the validated account principal. Query `user_id = current account` and `status = 'Succeeded'` together. The existing `GenerationAccess.FindOwnedAsync` also accepts guest credentials, so it cannot by itself authorize a history thumbnail. A valid guest cookie alongside an account cookie must never expand the history.
- Compute `totalCount` over all rows matching the same account and success filters before applying the cursor or page limit. Read the count and page from a consistent database snapshot per request. Update both counts on each successful response. If another tab adds a result ahead of the cursor, the last page may show fewer cards than the new total. In that case offer “Odśwież historię” to reload from the beginning. A fresh visit includes newly completed or claimed results. Claiming preserves the original creation date and position.
- Query PostgreSQL in descending `(created_at, id)` order. Fetch at most 13 matching rows to return 12 entries and detect another page. If more rows exist, generate the opaque cursor from the last returned pair with full database timestamp precision. Otherwise return `nextCursor: null`. The next query selects only pairs strictly smaller than the cursor pair. Validate the cursor, return `400 invalid_cursor` for malformed values and reapply the account filter on every request. Newer inserts must not duplicate or displace older items during pagination. A fresh visit resets pagination.
- Return safe `ProblemDetails` for request failures, including `503 history_unavailable` for a temporary list failure. Keep private responses under `Cache-Control: no-store`. Exclude transcripts from logs and URLs. Keep prompts, keywords, file keys, account identifiers and credentials out of history responses.
- Use a read-only projection of existing rows. Load thumbnails lazily and limit concurrent image processing. Read originals through `PrivateGenerationFiles`. History creates no permanent derivative files, new generation rows or provider calls. No schema migration or backfill is planned.

## Acceptance and verification

| Scenario | Evidence required |
| --- | --- |
| Returning user (AC-06, AC-07, AC-09) | Save one of two guest pages, create another while signed in, then log out and sign back in. See exactly the two owned results once each, with their original dates, transcripts and matching thumbnails. Include a successful row created before stage 4. |
| Isolation (AC-13, AC-15) | Exercise two accounts, both cookies present, guest-only access, logout and expired sessions. Exclude all other owners and every non-success status. Check direct thumbnail, status, original and attachment requests. Verify a late response from the previous account cannot repopulate the UI. |
| Pagination and recovery | Against real PostgreSQL, cover 0, 12, 13 and 25 entries, identical timestamps, a newer insertion between pages, malformed cursors, repeated clicks and retry after a transient failure. Verify correct ordering and no missing or duplicate pre-existing entries. |
| History counts | With 25 owned successes, verify a total of 25 on every page and the sequence “Wyświetlono 12 z 25”, “Wyświetlono 24 z 25”, “Wyświetlono 25 z 25”. Check zero, a partial first page, retry, return from preview and a concurrent addition followed by refresh. Verify that guest, foreign and unsuccessful rows never affect either count. |
| Reuse (AC-02, AC-08) | Check thumbnail dimensions and that the list does not fetch every original. Compare downloaded bytes with the stored file. Check one-page print output with a different home result present. Assert unchanged provider call counts and generation data. Exercise a missing image independently of a list failure. |
| Navigation and layout (AC-11) | Check direct entry, empty history, keyboard focus, browser Back, returning to the recorder and a mobile viewport. Cover login cancellation, session expiry, account switch, and the existing recording stop/cancel and guest-save flows. |

Use xUnit with disposable PostgreSQL and private test files, Vitest and the existing Playwright host with controlled AI and email. Run the repository's build, style and test checks. Separately inspect desktop and mobile layouts and the browser's A4 print preview. Document the repeat-visit demonstration in the README and report any unverified checks.

## Approved decisions and implementation plan

The approved scope includes the dedicated history screen, displayed and total counts, batches of 12, ordering by the original submission time and on-demand thumbnails.

1. Implement the authorized list and pagination with PostgreSQL tests for visibility, totals, ordering and stable cursors.
2. Add the account-only thumbnail endpoint and verify access, image dimensions and missing-file handling.
3. Connect Angular navigation, list, preview and existing result actions. Verify session changes and browser navigation.
4. Run acceptance and regression checks, update local demonstration instructions and record verification results.

## Verification record

- PostgreSQL integration tests exercise accounts with 0, 1, 12, 13 and 25 saved entries, timestamp ties, a newer insertion, malformed cursors, scope isolation and recovery after a database timeout. They also verify the account-only PNG thumbnail, missing-file response and download of the unchanged original.
- Browser tests exercise the returning-user journey, both counts, retry, refresh after an addition, Back and Forward, scroll and keyboard focus restoration, account switching and session expiry. They compare original PNG bytes and check that opening history leaves the controlled provider's call counts unchanged.
- A separate Chrome review covered the desktop and narrow mobile layouts, a missing thumbnail and the native print preview. The preview contained one portrait page with the selected image and margins. Automated Chromium PDF checks verify the A4 dimensions and image-only output.
- Local verification passed with 82 xUnit tests, 23 Vitest tests and 30 Playwright scenarios across desktop and mobile Chromium. Locked dependency restoration, production builds, lint and formatting checks also passed.

Follow the [repeat-visit demonstration](../../README.md#try-account-history-on-a-return-visit) to verify the feature with locally saved images.
