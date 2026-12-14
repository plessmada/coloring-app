# ColoringApp

ColoringApp turns a Polish voice recording into a printable coloring page. Guests can sign in with a one-time email code to save their current result, and new recordings belong to the account when signed in. Angular, ASP.NET Core, PostgreSQL, private file storage and the Mailpit development inbox run locally.

## Prerequisites

- .NET SDK **10.0.404** (root `global.json`; no prereleases or roll-forward).
- nvm and Node **26.13.1**, with npm **11.20.0**. Run `nvm install` if necessary, then `nvm use` from the repository root. Check `node --version` and `npm --version` in the terminal you use for this project. If npm differs, select it with `npm install --global npm@11.20.0`.
- Docker Engine / Docker Desktop running, with Compose support (`docker info`, `docker compose version`). CI uses Linux amd64. PostgreSQL supports multiple architectures. The selected Flyway image publishes linux/amd64, so hosts on other architectures need Docker's amd64 emulation.
- Desktop Chrome or Android Chrome for recording. Use localhost or HTTPS from a phone.
- For real generation, use an OpenAI project API key with access to the configured models. Python 3 is used by the hidden-input key setup below. Automated tests supply a controlled provider.
- For browser tests, install Playwright Chromium after `npm ci` (see verification below).

Selected stable versions: Angular/CLI **22.2.6**, TypeScript **6.0.3**, RxJS **7.8.2**, EF Core **10.0.4**, Npgsql EF provider **10.0.3**, PostgreSQL **18.7**, Flyway **13.12.2**, Mailpit **1.35.0**, OpenAI .NET SDK **2.15.0**, StbImageSharp **2.30.16** for PNG decoding, Testcontainers **4.17.0**, xUnit **2.9.3**, Vitest **5.1.0**, and Playwright **1.65.1**. Exact dependency trees are recorded in `frontend/package-lock.json` and backend `packages.lock.json` files. Compose pins the local images. The shared `PostgresSandbox` uses the same PostgreSQL and Flyway versions.

## First startup

Run root commands from this directory unless a different working directory is shown.

1. Activate Node and copy the configuration template:

   ```sh
   nvm use
   test -f .env || cp .env.example .env
   ```

   Edit ignored `.env`: choose a local database password, keeping `POSTGRES_DB` and `POSTGRES_USER` consistent. Optional `POSTGRES_PORT` changes the host binding if 5432 is occupied. Database exposure is restricted to loopback. Keep the file private; never commit it. Values with special characters should use Compose-compatible `.env` quoting (single quotes preserve literal `$` characters).

2. Copy those settings into .NET User Secrets without printing credentials or passing them as process arguments:

   ```sh
   node scripts/configure-local-secrets.mjs
   ```

   The helper reads `.env` and configures `ConnectionStrings:DefaultConnection` for the API's `UserSecretsId`. It connects to `localhost` and the mapped port. Flyway independently uses the same `.env` credentials and `postgres:5432` inside Docker. No passwords are committed or included in JDBC URLs. CI uses disposable credentials.

   To enable real generation, enter the OpenAI project API key into the API's .NET User Secrets. This command uses Python 3 to prompt without echoing the key or including it in process arguments.

   ```sh
   python3 -c 'import getpass, json; print(json.dumps({"OpenAI:ApiKey": getpass.getpass("OpenAI API key: ")}))' \
     | dotnet user-secrets set --project backend/ColoringApp.Api
   ```

   On first setup, generate the backend's 32-byte code-verification key. Keep it across backend restarts and use the same key for all local API processes sharing the database.

   ```sh
   node -e 'const {randomBytes} = require("node:crypto"); process.stdout.write(JSON.stringify({"Authentication:CodeKey": randomBytes(32).toString("base64")}))' \
     | dotnet user-secrets set --project backend/ColoringApp.Api
   ```

3. Start PostgreSQL and Mailpit before applying and validating the database migrations.

   ```sh
   docker compose up -d postgres mailpit
   docker compose run --rm flyway migrate
   docker compose run --rm flyway validate
   ```

   Only PostgreSQL is persistent. Flyway is a disposable tools-profile service and never runs inside the API. V1 creates `coloring_app` and V2 adds guest sessions and generation jobs. V3 removes the obsolete temporary silence flag. V4 adds accounts, email challenges and account sessions, and gives each generation one owner while keeping existing guest associations. Migration history lives in `public.flyway_schema_history`. Repeating migration is safe. Flyway validates checksums and filenames; clean and automatic baselining are disabled.

4. Restore and start the API in one terminal:

   ```sh
   dotnet restore backend/ColoringApp.slnx --locked-mode
   dotnet run --project backend/ColoringApp.Api --launch-profile http
   ```

5. Restore and start Angular in another terminal:

   ```sh
   cd frontend
   npm ci
   npm start
   ```

Open **http://localhost:4200** in Chromium or Chrome. Use the same hostname across visits. Chromium accepts the Secure account cookie on localhost. Use a trusted HTTPS origin for access from a phone. Open **http://127.0.0.1:8025** on the development computer to read login messages. Mailpit listens for SMTP on `127.0.0.1:1025` and uses a temporary filesystem for the inbox. Forwarding and relay are disabled. The backend defaults to the local listener and sends as `coloringapp@local.test`. Override the local settings with `Mail__Host`, `Mail__Port` or `Mail__Sender` if needed. A missing verifier key or an unavailable inbox can block sign-in. The guest flow and health checks remain available.

Angular proxies relative `/api/**` requests to **http://localhost:5213** without CORS configuration or development HTTPS redirection. The home screen checks readiness on startup and shows a retry action if the check fails. After submission, it polls the current generation every three seconds. A missing OpenAI key leaves readiness usable. A generation that needs the provider fails with a technical error.

After startup, check liveness and database readiness directly, then readiness through the Angular proxy. All three should return HTTP 200.

```sh
curl --fail http://localhost:5213/api/health
curl --fail http://localhost:5213/api/health/ready
curl --fail http://localhost:4200/api/health/ready
```

## Subsequent startup and data preservation

Run `nvm use`, `docker compose up -d postgres mailpit`, `docker compose run --rm flyway migrate`, and `docker compose run --rm flyway validate`, then start the API and Angular as above. Repeat the secrets helper after changing connection settings. Changing `.env` credentials does not change an existing database user's password in a persisted volume.

Stop frontend/API with Ctrl+C. `docker compose stop postgres`, `docker compose start postgres`, and `docker compose down` preserve the named database volume. PostgreSQL 18 stores it under `/var/lib/postgresql`. Normal startup never resets data. Stopping or recreating Mailpit clears its ephemeral inbox.

The API stores Data Protection keys in `ColoringApp.Auth/keys` under the backend user's local application-data directory. Set `Authentication__KeyDirectory` to an absolute, private directory to override it. Keep this directory outside Git, the web root and generation storage. On Unix its directory mode is 0700. Keep the same key ring across restarts and share it with backend processes serving the same origin. Losing the key ring invalidates existing cookies. The code-verification key remains in .NET User Secrets.

The API started with the `http` development profile stores files in the ignored `.generation-data/` directory at the checkout root. It uses separate `recordings/`, `staged/`, and `approved/` subdirectories. Outside a development checkout, the default is `ColoringApp` under the operating system’s local application-data directory. Set `GenerationStorage__Root` to use a different private, absolute path. Within a development checkout, only `.generation-data/` can be used for storage, and it must stay outside the web root.

Every API process connected to the same database must use the same storage root. To switch an existing development database to the checkout directory, stop the API and copy the contents of the previous storage root into `.generation-data/`, preserving the subdirectories and filenames. On macOS, the previous default was `~/Library/Application Support/ColoringApp`. Set `GenerationStorage__Root` to the previous location if you want to continue using it. Keep the storage root across restarts alongside the database volume. Recordings are removed when jobs end and approved images are retained. The guest cookie expires after 24 hours.

## API contracts

| Endpoint | Result |
| --- | --- |
| `GET /api/health` | `200 { "status": "ok", "application": "ColoringApp" }`, independent of PostgreSQL |
| `GET /api/health/ready` | `200 { "status": "ok", "application": "ColoringApp", "database": "ok" }` after querying schema existence |
| Readiness failure | `503 application/problem+json`, generic title and `code: "database_unavailable"` or `"database_not_initialized"` |
| `POST /api/generations` | Takes one nonempty multipart `audio` file up to 5 MiB. The browser records WebM/Opus and stops at 60 seconds. The backend sends the original audio bytes to OpenAI for transcription. Returns `202`, a relative `Location` and `Coloring-Owner: guest` or `account`. Anonymous submissions receive an HttpOnly guest cookie when needed. |
| `GET /api/generations/{id}` | Current job state for the owner, with `imageUrl` on success or `errorCode` on failure. |
| `GET /api/generations/{id}/image` | Approved PNG for the owner. Add `?download=true` for attachment. |
| `GET /api/generations/history?cursor=…` | Account-only list of up to 12 owned successes, newest first. Returns `{ items, totalCount, nextCursor }`. Omit the cursor for the first page. |
| `GET /api/generations/{id}/thumbnail` | Account-only 256 × 384 PNG derived in memory from the stored original. Returns `404 generation_unavailable` for ineligible results or unavailable files. |
| `POST /api/auth/challenges` | Issues a code for `{ "email": "reviewer@example.test" }`. Returns `202` with `challengeId`, `expiresAt` and `resendAt`. Returns `429` with `Retry-After` during cooldown or `503` on delivery failure. |
| `POST /api/auth/verify` | Verifies `{ challengeId, code }` and returns the verified email with the Secure, HttpOnly account cookie. |
| `GET /api/auth/session` | Returns `{ authenticated: false }` or `{ authenticated: true, email }`. |
| `POST /api/auth/logout` | Revokes the server-side session and expires the account cookie. Returns `204`. |
| `POST /api/generations/{id}/claim` | Saves a successful guest result to the signed-in account. Returns `204` for the owner, `401` when signed out or the uniform `404` if unavailable. |

Both health endpoints are anonymous, read-only, and send `Cache-Control: no-store`. The database check has a three-second deadline. Missing connection configuration fails startup with a non-secret diagnostic; temporary database failure leaves liveness available. Development OpenAPI is at `/openapi/v1.json`. Identity and generation responses use `Cache-Control: no-store`. Existing status and original image reads use the uniform `404` for missing, expired and foreign results. History and thumbnails return `401 sign_in_required` without a valid account session. A malformed cursor returns `400 invalid_cursor`, and a temporary history read failure returns `503 history_unavailable`. Authentication mutations, recording submission and claims require the exact origin configured by `Frontend__Origin`, which defaults to `http://localhost:4200`. The account cookie expires seven days after verification, independently of the 24-hour guest cookie.

## Verification

Run the backend checks from the repository root with Docker available.

```sh
dotnet restore backend/ColoringApp.slnx --locked-mode
dotnet build backend/ColoringApp.slnx --no-restore
dotnet test backend/ColoringApp.slnx --no-build
dotnet format backend/ColoringApp.slnx --verify-no-changes --no-restore
```

Frontend, from `frontend/`:

```sh
npm ci
npm run lint
npm run format:check
npm run build
npm run test:ci
npx playwright install chromium
npm run test:e2e
```

On Linux, use `npx playwright install --with-deps chromium` to install browser OS dependencies. Browser tests require the backend solution to have been built first; Playwright starts its own Kestrel API host on 5214, Angular on 4201, and disposable PostgreSQL/Flyway resources. The test-only controls use loopback port 5215. Keep ports 4201 and 5214–5215 free. Normal shutdown disposes owned resources; Testcontainers' resource reaper handles abrupt exits. The fixtures use disposable database credentials and private temporary directories.

Integration checks cover health, populated V3-to-V4 upgrade, guest ownership and expiry, upload bounds and byte-for-byte forwarding, concurrent claims, worker restart, failed publication and cleanup. Playwright records synthetic audio with Chromium’s MediaRecorder, submits it to the real API, and checks the preview, download, one-page A4 print layout, keyboard use and mobile viewport. Authentication checks cover concurrent issuance and verification, failed and delayed mail delivery, account isolation, idempotent claims, preservation of existing results, fixed session expiry and cookie replay after logout. The test hosts use isolated key rings and verifier keys, private files, a controlled AI provider and in-memory email delivery.

History checks exercise PostgreSQL cursor ordering, counts, concurrent additions, authorization and PNG decoding. The browser suite covers returning sign-in, missing images, pagination and retries, Back and Forward, scroll and focus restoration, original downloads, A4 output and session changes.

Apply formatting separately:

```sh
dotnet format backend/ColoringApp.slnx --no-restore
cd frontend
npm run format
```

`.github/workflows/checks.yml` runs these checks on pushes to `main` and pull requests with read-only permissions. The [acceptance record](docs/specs/005-local-acceptance-and-demo.md#run-summary) lists the observed local and hosted results by revision.

## University demonstration

Follow [first startup](#first-startup) or [subsequent startup](#subsequent-startup-and-data-preservation), then open the app in desktop Chrome and keep [Mailpit](http://127.0.0.1:8025) open on the development computer. Use a fresh local `@example.test` address for each rehearsal. Keep a separate account with a previously verified page for the outage walkthrough.

1. Start signed out. Select **Nagraj pomysł**, then **Anuluj** and check that Chrome releases the microphone. Record “Smok czyta książkę rycerzowi”, then select **Zatrzymaj nagrywanie**. Show processing and the approved preview. Download the original with **Pobierz PNG**.
2. Select **Zachowaj tę kolorowankę na swoim koncie**. Enter the test address, read the six-digit Mailpit code and verify it. Open **Moje kolorowanki** and show the one entry with the original date, recognized description and thumbnail.
3. Use **Wróć do tworzenia**. While signed in, record “Kot leci balonem nad lasem”. Open the gallery again and show both distinct thumbnails, newest first, and **Wyświetlono 2 z 2**.
4. Stop the API between completed jobs and start it again with the same database, keys and storage. Reload the gallery. The existing session and both entries should still work. Sign out, open `/history`, and sign in with the same address and a fresh code. Allow 60 seconds between code requests. Reopen the dragon and compare its PNG with the first download, for example with `cmp` on macOS/Linux. Choose **Drukuj** and show one uncropped portrait A4 page with margins and only the selected picture.
5. Sign out and use browser Back. The private gallery and preview should stay hidden. Verify a different test address and show its empty gallery.

During an OpenAI outage, explain which live step failed and use the prepared account to demonstrate retrieval, download and print. After an ambiguous submission, check the existing job before recording again. During a Mailpit outage, start the mailbox using the [startup instructions](#subsequent-startup-and-data-preservation) and request a fresh code after cooldown. A prepared browser session can show saved images while the mailbox is being restored. If presenting on a phone, set up [trusted local HTTPS](#android-chrome-over-local-https).

## Try email sign-in and saving a coloring page

1. Open `http://localhost:4200` in Chromium. Select **Zaloguj się** in the top-right corner. On `/login`, enter a test address such as `reviewer@example.test`.
2. Open Mailpit on `http://127.0.0.1:8025`. Open the latest message for that address and paste its six digits into **Kod logowania**. Keep leading zeroes. A code lasts 10 minutes and permits five wrong guesses. The resend button becomes available after 60 seconds.
3. Confirm that the verified address and **Wyloguj się** appear. Reload the page, then restart the API with the same configuration. The session should still be active. Select **Wyloguj się** and reload to verify that the session ended.
4. While signed out, record a description and wait for the guest preview. Select **Zachowaj tę kolorowankę na swoim koncie**. Use **Anuluj** or the browser’s Back button to return to the same preview. Open the save action again, verify the email code and wait for **Kolorowanka zapisana na Twoim koncie**.
5. Download the PNG again and confirm that the result is the same. Record another idea while signed in to create an account-owned result. Log out and confirm that the account preview disappears and recording is available as a guest.
6. To check a delivery outage, stop only Mailpit with `docker compose stop mailpit`. Request a code for a different test address and check the delivery error. Start Mailpit with `docker compose start mailpit`, then retry after the cooldown. Guest recording and database readiness remain available during the outage.

## Try account history on a return visit

1. Follow the saving steps above to keep one guest page and create a second page while signed in. Sign out and open `http://localhost:4200/history`. Use **Zaloguj się** and verify the same address through Mailpit.
2. Confirm that **Moje kolorowanki** shows the total. Check the original date, recognized description and portrait thumbnail on both cards. An account with more than 12 pages shows **Pokaż więcej** and the displayed count below the grid.
3. Open an older card using the keyboard. Read the full description and choose **Pobierz PNG**. Compare the PNG with its original download. Choose **Drukuj** and check for one portrait A4 page containing only that image.
4. Use browser Back to return to the same cards, count, scroll position and focused card. Use browser Forward to reopen it, then **Wróć do historii** and **Wróć do tworzenia**. Repeat in a narrow Chrome viewport.
5. Sign out from the gallery or preview and use browser Back. The history offers sign-in again. Sign in with a different address to verify isolation and the empty state.

History reads the same V4 rows and PNG files used before this feature. Preview, download and print all reuse the stored PNG.

## Live integration smoke test

To check recording cancellation, select **Nagraj pomysł**, then **Anuluj**. Verify that the microphone is released and the previous screen is restored. Repeat the check from an existing preview, then start a fresh recording.

Use a non-personal sample spoken by an adult. In desktop Chrome on `http://localhost:4200`, record “Smok czyta książkę rycerzowi”, then stop. Check that the microphone is released and that exactly one approved preview appears. Check that the picture shows the requested subject and has black outlines, a white background and no shading. Download the PNG and confirm it is **1024 × 1536**. Open **Drukuj** and check the browser preview for one portrait A4 page with margins and just the picture. Record the elapsed time from stop to preview, the model IDs and the outcome from the safe API logs.

| Operation | Default model | Configuration override |
| --- | --- | --- |
| Polish file transcription | `gpt-transcribe` | `OpenAI__TranscriptionModel` |
| Assessment, enrichment and final prompt review | `gpt-6-luna` | `OpenAI__TextModel` |
| Text and image moderation | `omni-moderation-latest` | `OpenAI__ModerationModel` |
| Portrait PNG generation | `gpt-image-2.6-flare` | `OpenAI__ImageModel` |

Check access and options in the configured OpenAI project during the smoke test. Record any evaluated model substitution and its reason. Before sending actual children’s recordings, verify the project’s Zero Data Retention configuration and selected endpoint and model eligibility. [OpenAI under-18 guidance](https://developers.openai.com/api/docs/guides/safety-checks/under-18-api-guidance) · [OpenAI API data controls](https://developers.openai.com/api/docs/guides/your-data)

### Android Chrome over local HTTPS

Use a trusted local network. Put the development computer’s private LAN IP in `LAN_IP` and issue a local TLS certificate containing that IP as a SAN. One option is `mkcert`. Keep the certificate and private key outside this checkout and install only the local CA certificate on the test phone. Confirm Android Chrome trusts the origin without a certificate warning.

```sh
LAN_IP=192.168.1.10  # Replace with the development computer’s LAN address.
TLS_DIR="$HOME/.local/share/coloringapp-tls"
mkdir -p "$TLS_DIR"
mkcert -cert-file "$TLS_DIR/lan.pem" -key-file "$TLS_DIR/lan-key.pem" "$LAN_IP"
```

In the API terminal, add `Frontend__Origin="https://$LAN_IP:4200"` to the environment before restarting the normal localhost API. In the Angular terminal use the same `LAN_IP` and `TLS_DIR` and run the following from `frontend/`.

```sh
npm start -- --host "$LAN_IP" --ssl --ssl-cert "$TLS_DIR/lan.pem" --ssl-key "$TLS_DIR/lan-key.pem"
```

Open `https://<LAN_IP>:4200` from the phone. The Angular proxy forwards the HTTPS scheme to the loopback API, which marks the cookie Secure. Repeat sign-in, reload and logout on the physical phone. Retrieve the code from Mailpit on the development computer. Repeat the recording, download and print check. Return the API to its default frontend origin for desktop HTTP development.

## Dependency and migration maintenance

Lockfiles are already supplied. For an intentional dependency change only, update package versions, run `dotnet restore backend/ColoringApp.slnx --force-evaluate` and/or `npm install` in `frontend/`, review regenerated lockfiles, and rerun checks. CI uses `--locked-mode` and `npm ci`. Do not use ordinary installation to silently replace reviewed locks.

Add schema changes as `backend/database/migrations/V<number>__<description>.sql` with increasing integers. Applied scripts are immutable. Never run EF migrations, `EnsureCreated`, automatic repair, clean, or baselining to bypass validation. Keep migrations compatible with the previous application release.

## Common failures

- **Docker cannot connect:** start Docker Desktop / the daemon and check the active context and socket access with `docker info`. Testcontainers supports `DOCKER_HOST` for nonstandard installations. Do not disable database tests to get a green build.
- **Occupied port:** adjust `.env`'s `POSTGRES_PORT`, rerun the secrets helper, and recreate only the PostgreSQL service with `docker compose up -d postgres`. The default setup also needs 4200/5213 for Angular/API and 1025/8025 for Mailpit. Browser tests require 4201 and 5214–5215. If you are keeping a second local instance, use a unique Compose project and database volume, nonconflicting ports, isolated API key ring and generation storage, and a matching Angular proxy and frontend origin.
- **Missing secrets:** run the database helper and use the `http` development launch profile. For a technical generation failure, check the OpenAI key and the stage/model in the API log.
- **Generation rejected:** in the API console, find the `Generation … stopped at …` line for the job ID from `/api/generations/{id}`. For `moderation_blocked`, look for the OpenAI moderation stage (`input`, `output`, or `unknown`), recognized public moderation categories, and the OpenAI request ID. OpenAI can omit these fields. An available request ID identifies the call for troubleshooting with OpenAI support.
- **Upload fails before a job is accepted:** check the configured frontend origin and the upload size. A recording that OpenAI cannot read is reported through the current job status.
- **Database is running but readiness fails:** run Flyway migrate and validate. A missing `coloring_app` schema returns `database_not_initialized`; the API never creates it.
- **Flyway validation/checksum failure:** stop the migration workflow, restore the original applied script, and express new work in a new migration. Do not repair history, baseline, reset the volume, or ignore the failure.
- **Wrong Node/npm:** run `nvm use` in the actual terminal and check versions. `.npmrc` rejects incompatible engines.

Product, architecture, standards, and approved scope are in [docs](docs/), including [guest generation](docs/specs/002-guest-voice-to-coloring.md) and [email sign-in and saving](docs/specs/003-email-sign-in-and-saving.md).
