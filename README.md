# AssetLogger — Phase 1

QR-based asset lifecycle & maintenance logging. A weatherproof label on every machine; a phone scan opens a URL (no app install); the technician logs the checklist, meter, photos and defects; the manager sees the compliance board. This repository is the Phase 1 build from the Technical Design v0.1.

```
src/AssetLogger.Domain          entities, invariants, domain services       — no dependencies, fully tested
src/AssetLogger.Contracts       DTOs shared with the clients
src/AssetLogger.Infrastructure  EF Core DbContext (tenant filters), R2 / local object store, hashing
src/AssetLogger.Api             ASP.NET Core minimal API (.NET 8): scan, auth, captures, assets, tags, templates, dashboard, reports
tests/AssetLogger.Domain.Tests  xUnit, 30 tests
db/migrations/0001_initial.sql  the schema, constraints, freeze triggers, append-only role grants
db/seed_dev.sql                 demo tenant (Serendib Grand Hotel), 6 assets, tags, a published template, schedules
clients/app                     React + Vite + TypeScript PWA — field capture (offline-first, Dexie + Workbox) and admin
deploy/                         docker-compose (Caddy + API + Postgres + migrate + backup), Dockerfile, Caddyfile
scripts/                        reset-dev-db.ps1 / reset-db.sh (recreate + seed the local DB), smoke.py (API smoke test)
```

## What has been verified, and what has not

| Piece | Verified how | Status |
|---|---|---|
| Domain layer | `dotnet build` with warnings-as-errors | ✅ compiles clean |
| Domain tests | all 30 executed (offline harness running the real test file) | ✅ 30 / 30 pass |
| Database schema + seed | applied to PostgreSQL 16 | ✅ applies clean |
| Schema guarantees | adversarial SQL: duplicate submission, second active tag, editing a published template, un-publishing, app-role UPDATE/DELETE on evidence, negative meter | ✅ all refused by the database |
| Client | `tsc --noEmit` (strict) + `vite build` | ✅ builds, 100 KB gzipped, service worker generated |
| Infrastructure + API | `dotnet build AssetLogger.sln` (0 warnings) + `scripts/smoke.py` against local PostgreSQL and the local blob store | ✅ builds; API smoke path passes |
| End-to-end (phone → API → Postgres → R2) | **not run** — R2 and a real device are untested | ⚠️ next iteration |

## Run it locally

Prerequisites: .NET 8 SDK, Node 22, PostgreSQL 16+ (or Docker), Python 3 (for the smoke script).

```bash
# 1. database — drops and recreates `assetlogger`, applies db/migrations/*.sql and db/seed_dev.sql,
#    and sets real hashes for admin@serendib.example / Admin123! (Admin), ruwan@serendib.example / PIN 2468 (Technician)
#    and chaminda@serendib.example / PIN 2468 (Supervisor: may register assets, like managers; technicians may not).
#    Destroys all data in that database; stop the API first (its connections are terminated otherwise).
powershell -ExecutionPolicy Bypass -File scripts/reset-dev-db.ps1
#    options: -Psql <path to psql.exe>  -DbHost  -Port  -User  -Password  -Database   (defaults: localhost:5432, postgres/postgres)

# 2. API — Properties/launchSettings.json runs it in Development on http://localhost:8080
#    (appsettings.Development.json: localhost Postgres, local blob store, Swagger at /swagger)
dotnet run --project src/AssetLogger.Api

# 3. client — the dev server proxies /api and /dev-blob to the API; /t/{token} is an app page, not an API route
cd clients/app && npm install && npm run dev      # http://localhost:5173
```

To have the API serve the built client itself (what the Docker image does via `wwwroot`), build it and point the web root at it:

```powershell
cd clients/app; npm run build; cd ../..
$env:ASPNETCORE_WEBROOT = "$PWD\clients\app\dist"; dotnet run --project src/AssetLogger.Api   # label URLs: http://localhost:8080/t/{token}
```

Without a built client, `http://localhost:8080/t/{token}` returns 404 from the API; use the Vite dev server on :5173 instead.

**Windows: seed encoding.** `db/seed_dev.sql` is UTF-8. On Windows `psql` defaults to the console code page (WIN1252), so loading the seed by hand stores `·` `—` `°` as `Â·` `â€”` `Â°` and the app shows them that way. `reset-dev-db.ps1` sets `PGCLIENTENCODING=UTF8` for you; if you run `psql -f` yourself, set it first (`$env:PGCLIENTENCODING = "UTF8"` in PowerShell, `export PGCLIENTENCODING=UTF8` in bash). A database loaded the wrong way has to be reloaded — re-run the reset script.

### API smoke test

With the API running:

```bash
python scripts/smoke.py                         # or: python scripts/smoke.py --base http://localhost:8080
```

It checks health, scan outcomes (resolved / unbound / 404), that `/t/{token}` is served as the SPA, PIN and password login, a capture on GEN-02 with a photo upload and confirmation, an idempotent replay of the same `submissionId` (same log, `alreadyExisted: true`, same `clientRef`), the `reading.decreasing` and `capture.mandatory` rejections, the dashboard, asset history and a role check. It prints PASS/FAIL per check and exits 1 on any failure. The `/t/{token}` check only passes when the API serves the built client (above).

It is safe to re-run: the meter it submits is the current reading + 50. Each run appends one real service log to GEN-02 (logs are append-only by design), so run `scripts/reset-dev-db.ps1` when you want the demo data back to its seeded state.

### Database guarantee tests

The evidence guarantees are enforced by the database itself, so they are tested underneath the API: `db/tests/guarantees.sql` attacks the schema as `assetlogger_app` (and, where a trigger is the guard, as the superuser) and expects every attack to be refused with the right error. It covers no UPDATE/DELETE on evidence (test guide L-04), frozen published templates (L-05), one active tag per asset (L-06), unique submissions and non-negative meters, plus controls showing the app role can still do its job. It runs inside a transaction that is rolled back, so it changes nothing; it needs a superuser and the seed loaded.

```bash
psql -h localhost -U postgres -d assetlogger -v ON_ERROR_STOP=1 -f db/tests/guarantees.sql   # PASS/FAIL per check; exit 3 on any FAIL
```

On Linux/macOS (and in CI) `scripts/reset-db.sh <database>` is the POSIX twin of `reset-dev-db.ps1`, and `db/migrate.sh` is the migration runner on its own (both read `PGHOST`/`PGUSER`/`PGPASSWORD`). CI runs the whole gate on every PR: build with warnings as errors, tests, client build, reset, migrations a second time (must apply nothing), the guarantee tests, then the API **connected as `assetlogger_app`** serving the built client, and `smoke.py` against it.

### Manual smoke path (browser)

Open `http://localhost:5173/t/GEN02demoTokenAbc123XYZq` → asset context → *Start 500-hour service* → sign in with `ruwan@serendib.example` / PIN `2468` → answer, enter a meter above the current reading (12 847 on a fresh seed), take a photo → hold to submit → `/queue`. Then `http://localhost:5173/admin` as `admin@serendib.example` / `Admin123!`.

Demo tokens: `GEN02demoTokenAbc123XYZq` (overdue generator), `CHL01demoTokenDef456UVWr` (chiller, due soon, under warranty), `LFT01demoTokenGhi789RSTs` (lift, compliant), `POOLdemoTokenUnbound0001` (blank pool tag → walk-around registration).

### Client without a backend
`VITE_MOCK=1 npm run dev` runs the whole client against an in-memory backend with the same DTOs, idempotency and meter validation. Any email, PIN `2468`, password `Admin123!`. Useful for UI work and demos.

### Turn the phone off and on
Load a tag once while online. Switch the phone to flight mode. Reopen the same URL → the cached context and template render. Complete the checklist and submit → it lands in the queue (`/queue`) with a `submission_id`. Back online → it syncs; a retransmission returns the original log (`alreadyExisted: true`), never a duplicate.

## Deploy (single VPS, ~$6–10 / month)

```bash
cd deploy && cp .env.example .env && $EDITOR .env      # domain, passwords, JWT key (openssl rand -hex 32), R2 keys
docker compose up -d --build
docker compose exec postgres psql -U postgres -d assetlogger -f /db/seed_dev.sql   # optional demo data
```
`migrate` applies any `db/migrations/*.sql` not yet in `schema_migration` before the API starts. The runner owns the bookkeeping: it creates `schema_migration` if needed and applies each file with `psql --single-transaction` together with the INSERT of its version, so a failed migration rolls back and leaves no record (`scripts/reset-dev-db.ps1` does the same). Migration files therefore contain no `BEGIN`/`COMMIT` and no `schema_migration` statements; the runner refuses a file with its own transaction control. the API connects as `assetlogger_app`, which has no UPDATE/DELETE on evidence tables. Caddy fetches the TLS certificate. Nightly `pg_dump` lands in the `backups` volume — point rclone at it for off-box copies.

Leaving `R2__AccountId` empty makes the API use the local-disk object store (`/data/blobs`), which is fine for a pilot; add R2 keys to switch without a code change.

## Architecture in one breath

- **Tags are not assets.** `qr_tag` has its own issue/revoke lifecycle; one active tag per asset is a partial unique index. Tokens are 128-bit random base62, never derived from anything.
- **Service logs are append-only.** No UPDATE grant for the app role. Corrections are new logs that reference `supersedes_log_id`. Three timestamps on every log: `captured_at` (device), `recorded_at` (server, authoritative), `synced_at`.
- **Templates freeze.** A published version is immutable, enforced by trigger; edits create the next version. Every historical answer stays interpretable against the exact question asked.
- **Offline sync is idempotent.** The phone generates `submission_id`; `UNIQUE(tenant_id, submission_id)` makes every retry safe. Photos go device → object storage via presigned PUT; the API never proxies bytes and verifies the SHA-256 the device declared.
- **Compliance is computed, never stored** (`ComplianceCalculator`), evaluated in the site's own time zone.
- **Tenant isolation is a predicate**: `tenant_id` on every table, EF Core global query filters, one `ITenantContext` per request.

## What's next (in order)

1. Compile & fix the API layer; run the smoke path end to end against R2.
2. Template authoring UI (API is done); registration packs moved into Registration-purpose templates.
3. Label sheet PDF (QRCoder PNGs are already produced per tag).
4. Playwright E2E for the capture loop incl. flight-mode.
5. Pilot with 3 sites — Phase 1 exit criterion: 4 weeks unsupervised, > 80 % capture rate.
6. Phase 2: schedules UI, work orders, defects → notifications, audit export, Business Central connector.
