# Design note 0001 — User management and schedules

Status: **contract agreed for build** · Author: Tech Lead · Date: 26 Oct 2026
Covers pilot blockers **1 User management** (issue #5; API #15, screen #16) and **2 Schedules** (issue #6; API #17, screens #18) from the Scope & Delivery Plan ("Remaining work to be pilot-ready"). The checklist template editor (blocker 3, issue #7) follows and is not covered here.

This note is the contract between the API and the UI. Backend and frontend build in parallel against it: the backend owns `Contracts/Dtos.cs` and the endpoints; the frontend owns `clients/app/src/api/types.ts`, `mock.ts`, `client.ts` and the screens. The DTO names and field names below are exact. If either side needs to change the contract, change this file in the same PR and tell the other side before merging.

House rules that apply (CLAUDE.md): Domain has no package references and holds the rules, with tests; tenant filter always on (no `IgnoreQueryFilters` here); new migration = new numbered file, no `BEGIN`/`COMMIT`; enums are smallint, append-only; timestamps UTC; compliance computed, never stored, in site-local time; DTO change = `Dtos.cs` + `types.ts` + `mock.ts`.

Errors use the existing shape: a `DomainException(code, message)` becomes a 422 problem with `code`. New codes are listed per endpoint.

---

## 1. User management

### What exists
- `app_user` (0001): `full_name`, `email` (unique per tenant), `phone`, `role` smallint (0 Admin, 1 OpsManager, 2 Supervisor, 3 Technician, 4 Contractor, 5 Auditor), `password_hash`, `pin_hash`, `is_active`. The app role has `SELECT, INSERT, UPDATE` and no `DELETE`. **No migration is needed for #1.**
- `AppUser.Create`, `SetPasswordHash`, `SetPinHash`, `Deactivate`. Sign-in already refuses inactive users (`/auth/session`, `/auth/pin`). `IPasswordHasher` is PBKDF2.
- Sessions are 15-minute JWTs (`Jwt:Minutes`) carrying the role claim; there is no refresh token.

### Scope decisions (Phase 1)
- **"Invite" = an Admin creates the user with an initial credential and hands it over in person.** No email is sent: there is no mail infrastructure until Phase 2 notifications. (Raised with MausBot; change this note if the decision differs.)
- **Users are managed by Admins only** (`configure` policy). The plan's role table gives "users" to the tenant administrator.
- **Email is the sign-in identity and cannot be changed** after creation. A wrong email means deactivating and creating a new user.
- **Reactivate is included.** Email is unique per tenant, so without it a mistaken deactivation could only be fixed in the database.
- **Deactivation and role changes take effect at the next sign-in, at most 15 minutes later**, when the current JWT expires. Phase 1 accepts this window; a per-request "is the user still active" check is a follow-up if wanted.
- Each role has a primary credential:
  - Admin, OpsManager and Auditor need a **password**.
  - Supervisor, Technician and Contractor need a **PIN**.
  - Anyone may hold both. A user cannot be created with, or moved to, a role whose primary credential they don't have.

### Domain (`AssetLogger.Domain/Tenancy`)
Add to `AppUser`. Keep each method small and pure, with tests in `DomainTests.cs`:
- `Rename(string fullName, string? phone)`: name not blank, at most 200 characters; phone at most 30 characters or null.
- `ChangeRole(Role role)`.
- `Reactivate()`.
- `static Role[] PasswordRoles` / `PinRoles`, or a `RequiresPassword(Role)` / `RequiresPin(Role)` pair, and `EnsureCanSignIn()`. It throws `user.credential_required` when the primary credential for the current role is missing.
- `CredentialPolicy` (static, pure) holds the credential rules. Hashing stays in Infrastructure.
  - `ValidatePassword(string)`: at least 8 characters, otherwise `user.password_weak`.
  - `ValidatePin(string)`: 4–6 digits only, otherwise `user.pin_format`. Reject all-same digits (`1111`) and straight runs (`1234`, `9876`) with `user.pin_weak`.
  - The seed PIN `2468` is valid.

Rules enforced in the endpoint, which has the data. The acting user is `http.User.UserId()`.
- `user.self`: an Admin cannot change their own role or deactivate themselves.
- `user.last_admin`: the tenant must keep at least one active Admin. Count active Admins before demoting or deactivating one.
- `user.duplicate_email`: check case-insensitively up front for a clear 422. Also map the unique-violation race on `app_user`'s `(tenant_id, email)` constraint to the same code, as `ux_asset_serial` does. Read the constraint's real name from the database; the default is `app_user_tenant_id_email_key`.
- `user.not_found`: the id isn't in this tenant. The query filter makes other tenants' users invisible, so this also covers them.

### API — `/api/v1/users`, policy `configure`, tag `Users`
| Method & path | Body | Returns | Errors |
|---|---|---|---|
| `GET /api/v1/users?includeInactive=false` | — | `200 UserDto[]` ordered by name | — |
| `POST /api/v1/users` | `CreateUserDto` | `201 UserDto` | `validation.required`, `user.duplicate_email`, `user.credential_required`, `user.password_weak`, `user.pin_format`, `user.pin_weak` |
| `PUT /api/v1/users/{id}` | `UpdateUserDto` | `200 UserDto` | `user.not_found`, `user.self`, `user.last_admin`, `user.credential_required` |
| `POST /api/v1/users/{id}/pin` | `SetPinDto` | `204` | `user.not_found`, `user.pin_format`, `user.pin_weak` |
| `POST /api/v1/users/{id}/password` | `SetPasswordDto` | `204` | `user.not_found`, `user.password_weak` |
| `POST /api/v1/users/{id}/deactivate` | — | `204` | `user.not_found`, `user.self`, `user.last_admin` |
| `POST /api/v1/users/{id}/reactivate` | — | `204` | `user.not_found`, `user.credential_required` |

Deactivate and reactivate are idempotent: repeating either returns 204.

```csharp
// Contracts/Dtos.cs
public sealed record UserDto(Guid Id, string FullName, string Email, string? Phone, string Role, bool IsActive, bool HasPassword, bool HasPin);
public sealed record CreateUserDto(string FullName, string Email, string? Phone, string Role, string? Password, string? Pin);
public sealed record UpdateUserDto(string FullName, string? Phone, string Role);
public sealed record SetPinDto(string Pin);
public sealed record SetPasswordDto(string Password);
```
```ts
// clients/app/src/api/types.ts
export type Role = "Admin" | "OpsManager" | "Supervisor" | "Technician" | "Contractor" | "Auditor";
export interface UserDto { id: string; fullName: string; email: string; phone: string | null; role: Role; isActive: boolean; hasPassword: boolean; hasPin: boolean }
export interface CreateUserDto { fullName: string; email: string; phone: string | null; role: Role; password: string | null; pin: string | null }
export interface UpdateUserDto { fullName: string; phone: string | null; role: Role }
```
- `role` is the enum name, parsed case-insensitively. An unknown role returns `validation.required`.
- **Never return or log a hash, PIN or password.**

### Audit
Every write calls `audit.Record(tenantId, "app_user", user.Id, action, actor, payload)` with one of these actions: `created`, `updated`, `role_changed`, `pin_set`, `password_set`, `deactivated`, `reactivated`.
- The payload never contains a credential. `role_changed` records `{ from, to }`; `created` records `{ role, hasPassword, hasPin }`.

### Screen — `/admin/users` (Admins only; the nav link is hidden for other roles)
- **List:** name, email, role, an "active / inactive" pill, and "PIN set" / "password set" chips. It has an "Show inactive" toggle.
- **Add user form:**
  - Name, email, optional phone, and role select.
  - The credential field follows the role: PIN for Supervisor/Technician/Contractor, password for Admin/OpsManager/Auditor, and "also set a PIN" as an option for managers.
  - After saving, show the PIN or password once with "hand this to the person; it won't be shown again". Never store it in local storage or IndexedDB.
- **Row actions:**
  - Edit (name, phone, role).
  - Reset PIN and Set password.
  - Deactivate with a confirmation that says past work stays attributed to the person.
  - Reactivate.
- Show 422 messages inline by `code`. Build against `mock.ts` first (`VITE_MOCK=1`); the mock must apply the same rules (duplicate email, last admin, self, PIN format).

### Tests and checks
- **Domain tests:**
  - `CredentialPolicy` accepts and rejects the PIN and password examples above.
  - `ChangeRole` / `EnsureCanSignIn` throw `user.credential_required`.
  - `Reactivate` works.
  - Deactivating keeps the user's identity fields.
- **smoke.py additions:**
  1. The Admin creates a technician with a PIN.
  2. That PIN signs in (`/auth/pin` returns 200).
  3. Reset the PIN: the old PIN returns 401 and the new one 200.
  4. Deactivate: `/auth/pin` returns 401.
  5. A technician token on `GET /api/v1/users` gets 403.
  6. Demoting the last Admin returns 422 `user.last_admin`.
  7. A duplicate email in different case returns 422 `user.duplicate_email`.
  - Use a unique email per run (for example a timestamp suffix) so smoke stays re-runnable.
- **Test guide:** C-01…C-05 must pass with a user created on the screen instead of the seed. L-01…L-06 role checks are unchanged. Deactivation implements the plan's "Deactivation keeps history" row: the history drawer still shows the deactivated technician's name on their past logs.

---

## 2. Schedules

### What exists
- `maintenance_schedule` (0001): every field the screen needs. The app role has `UPDATE`.
- `MaintenanceSchedule.Create` validates `schedule.interval_days`, `schedule.meter_interval`, `schedule.meter_type` and `schedule.lead_time` (0–90). `Baseline` and `Advance` (with `UsageProjector`) set the next due point. `Deactivate` exists. There is no edit.
- `CaptureService` advances every active schedule on the asset whose `TemplateId` equals the captured version's template.
- `ComplianceCalculator` computes the status in the site's zone: due-soon is the lead time for dates and 10 % of the interval for meters.
- The scan page offers **the category's active Inspection template**.

### Rules — what makes a schedule valid
1. **The template must be the one a technician will actually be offered:**
   - active;
   - `Purpose == Inspection`;
   - `CategoryId == asset.CategoryId`;
   - has at least one published version.
   Otherwise return `schedule.template_mismatch` or `schedule.template_unpublished`.
   Reason: a schedule is only closed by a capture on its template. A schedule on any other template can never be advanced and would stay Overdue for ever. (The seed has exactly this problem: the chiller and lift schedules use the Generator template. A follow-up fixes the seed, not this note.)
2. **The meter type comes from the asset's category; the client never sends it.** If a Meter or WhicheverFirst trigger is used on a category with `MeterType.None`, return `schedule.meter_type`.
3. **Baseline (where counting starts):**
   - `lastCompletedOn` is a date in the **site's time zone**, meaning start of that day, site-local, stored as UTC. It defaults to today at the site and may not be in the future (`schedule.baseline_future`).
   - `lastCompletedMeter` defaults to the asset's latest meter reading. A meter trigger with neither gives `schedule.meter_required`; the UI asks for the current reading.
4. **The next due point is computed by `Advance(baseline, meter, rate)`,** with the usage rate taken from recent readings, as `CaptureService` does, so meter schedules get a projected date from day one. `Baseline` passes a null rate; either give it a rate parameter or call `Advance`, whichever keeps the domain tidier. Factor the rate lookup out of `CaptureService` into a small shared method rather than copying it.
5. **One active schedule per asset and template** (`schedule.duplicate`). Two would both advance on one capture, which is never what anyone means. The database enforces it (migration below). Map the unique violation to the same 422, as `ux_asset_serial` does.
6. **Editing:**
   - **Can change:** template (same rules), name, trigger, intervals and lead time.
   - **Cannot change:** the asset. Deactivate and create instead.
   - Add `MaintenanceSchedule.Reconfigure(...)`, which re-runs the same guards as `Create` (factor them into one private `Validate`). It then recomputes the next due point from `LastCompletedAt` / `LastCompletedMeter` with the current rate.
   - The baseline may also be corrected on edit, for onboarding from paper records.
   - Schedules are configuration, not evidence: updating them is allowed. The audit event keeps the previous values.
7. **Deactivate only, no delete.** No reactivate either: create a new schedule. The unique index only covers active rows.
8. **Compliance is never stored.** `ScheduleDto.compliance` is computed per request with `ComplianceCalculator` in the site zone.

### Migration — `db/migrations/0002_schedule_one_active_per_template.sql`
Numbering: this one is `0002`, as in #17's title. Rigel's `0003_close_guarantee_gaps.sql` (#27 / PR #32: frozen-template triggers, `meter_reset` check) takes `0003`. Two files with the same prefix would be recorded once and the second skipped for ever; `db/migrate.sh` and CI refuse that. If anything else takes `0002` before #17 merges, use the next free number at PR time and update this line in the same PR. The two files touch different tables, so their order does not matter beyond the number.
```sql
-- One active schedule per asset and checklist template: a capture on a template advances every active schedule that uses it.
CREATE UNIQUE INDEX ux_schedule_asset_template_active ON maintenance_schedule (tenant_id, asset_id, template_id) WHERE is_active;
```
- No `BEGIN`/`COMMIT` and no `schema_migration` statement; the runner owns both.
- The current seed satisfies it: three schedules on three different assets.
- Run the gate's reset to prove it applies, and apply it twice to prove the runner skips it.

### API — `/api/v1/schedules`, tag `Schedules`
- Reads use the `read` policy. Writes use `manage` (Admin and OpsManager): the plan's role table says the operations manager "configures schedules".

| Method & path | Body | Returns | Errors |
|---|---|---|---|
| `GET /api/v1/schedules?assetId=&categoryId=&siteId=&includeInactive=false` | — | `200 ScheduleDto[]` | — |
| `GET /api/v1/schedules/options?assetId=` or `?categoryId=` | — | `200 ScheduleOptionsDto` | `asset.not_found`, `category.not_found`, `validation.required` (neither or both given) |
| `POST /api/v1/schedules` | `ScheduleRequestDto` | `201 ScheduleDto` | `asset.not_found`, `template.not_found`, `schedule.*` above, `validation.required` |
| `PUT /api/v1/schedules/{id}` | `ScheduleRequestDto` (`assetId` must match) | `200 ScheduleDto` | `schedule.not_found`, `schedule.asset_immutable`, `schedule.*` |
| `POST /api/v1/schedules/{id}/deactivate` | — | `204` (idempotent) | `schedule.not_found` |
| `POST /api/v1/schedules/bulk` | `BulkScheduleRequestDto` | `200 BulkScheduleResultDto` | `category.not_found`, `template.not_found`, `schedule.template_*`, `schedule.*` field rules |

```csharp
// Contracts/Dtos.cs
public sealed record ScheduleDto(Guid Id, Guid AssetId, string AssetName, string SiteName, Guid TemplateId, string TemplateName, string Name,
    string Trigger, int? IntervalDays, string MeterType, decimal? MeterInterval, int LeadTimeDays,
    DateTimeOffset? LastCompletedAt, decimal? LastCompletedMeter, DateTimeOffset? NextDueAt, decimal? NextDueMeter, bool IsActive, ComplianceDto Compliance);
public sealed record ScheduleRequestDto(Guid AssetId, Guid TemplateId, string Name, string Trigger, int? IntervalDays, decimal? MeterInterval,
    int LeadTimeDays, DateOnly? LastCompletedOn, decimal? LastCompletedMeter);
public sealed record BulkScheduleRequestDto(Guid CategoryId, Guid? SiteId, Guid TemplateId, string Name, string Trigger, int? IntervalDays,
    decimal? MeterInterval, int LeadTimeDays, DateOnly? LastCompletedOn, bool DryRun);
public sealed record BulkScheduleItemDto(Guid AssetId, string AssetName, string Outcome, string? Message);   // Outcome: "created" | "exists" | "meter_required"
public sealed record BulkScheduleResultDto(int Created, int Skipped, IReadOnlyList<BulkScheduleItemDto> Items, bool DryRun);
public sealed record ScheduleTemplateOptionDto(Guid Id, string Name, int PublishedVersion);
public sealed record ScheduleOptionsDto(Guid CategoryId, string CategoryName, string MeterType, Guid? AssetId, string? SiteTimeZoneId,
    decimal? LatestMeter, IReadOnlyList<ScheduleTemplateOptionDto> Templates);
```
```ts
// clients/app/src/api/types.ts
export type Trigger = "Time" | "Meter" | "WhicheverFirst";
export interface ScheduleDto { id: string; assetId: string; assetName: string; siteName: string; templateId: string; templateName: string; name: string; trigger: Trigger; intervalDays: number | null; meterType: string; meterInterval: number | null; leadTimeDays: number; lastCompletedAt: string | null; lastCompletedMeter: number | null; nextDueAt: string | null; nextDueMeter: number | null; isActive: boolean; compliance: ComplianceDto }
export interface ScheduleRequestDto { assetId: string; templateId: string; name: string; trigger: Trigger; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number; lastCompletedOn: string | null; lastCompletedMeter: number | null }
export interface BulkScheduleRequestDto { categoryId: string; siteId: string | null; templateId: string; name: string; trigger: Trigger; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number; lastCompletedOn: string | null; dryRun: boolean }
export interface BulkScheduleItemDto { assetId: string; assetName: string; outcome: "created" | "exists" | "meter_required"; message: string | null }
export interface BulkScheduleResultDto { created: number; skipped: number; items: BulkScheduleItemDto[]; dryRun: boolean }
export interface ScheduleTemplateOptionDto { id: string; name: string; publishedVersion: number }
export interface ScheduleOptionsDto { categoryId: string; categoryName: string; meterType: string; assetId: string | null; siteTimeZoneId: string | null; latestMeter: number | null; templates: ScheduleTemplateOptionDto[] }
```
- `lastCompletedOn` is `YYYY-MM-DD`.
- The `trigger` and `meterType` strings are the enum names, as `CategoryDto.MeterType` already is.

**Form options** (`GET /api/v1/schedules/options`, `read` policy). Added by the #18 screens PR, because the form needs facts that no existing endpoint returns in one call:
- Give exactly one of `assetId` or `categoryId`. With `assetId` the category is the asset's, and `assetId`, `siteTimeZoneId` (the IANA zone of the asset's site) and `latestMeter` are filled. With `categoryId` those three are `null`.
- `meterType` is the category's enum name (`None`, `Hours`, …). The form uses it to show or hide the meter fields and to label the unit; the client never sends it.
- `templates` is the rule 1 list, in name order: active, `Inspection`, the category's own, and with a published version. `publishedVersion` is the latest published version number. The form offers nothing else, so rule 1 errors are a safety net, not the normal path.
- `siteTimeZoneId` lets the form default "Counting starts from" to today at the site and reject a future date before the server does (`schedule.baseline_future`).

**Bulk apply** ("one rule applied to every machine in a category"):
- It considers every non-retired asset in the category, optionally limited to one site. The cap is 1,000; above that, return `validation.required` with "narrow by site".
- Per asset, it reports one of:
  - `created`;
  - `exists`: an active schedule on this template is already there, so it is skipped;
  - `meter_required`: a meter trigger and no reading, so it is skipped.
- Each asset's baseline meter is its own latest reading. There is no per-asset meter input in bulk.
- `dryRun: true` writes nothing and returns the same list, like the CSV import's dry run.
- A committing run adds the `created` ones in one `SaveChanges`. A unique violation from a race means nothing is saved; return 422 `schedule.duplicate` and tell the user to re-run the dry run.
- Field-rule errors (interval, lead time, template) apply to the whole request and fail it before any asset is considered.

### Audit
- Writes call `audit.Record(tenantId, "maintenance_schedule", id, action, actor, payload)` with one of these actions: `created`, `updated`, `deactivated`.
- `updated` records `{ before, after }` for the changed fields.
- A bulk commit also records one `bulk_applied` event with `entityId = Guid.Empty`, as the import does, and payload `{ categoryId, siteId, templateId, created, skipped }`.

### Screens
- **Asset drawer → "Schedules" section:**
  - Lists the asset's schedules with their compliance pill and next due date or meter.
  - "Add schedule" (manage roles only).
  - Edit and Deactivate per row.
- **`/admin/schedules`:**
  - All schedules, filterable by site, category and compliance.
  - "Apply to a category" opens the bulk flow: choose category, then template (only that category's eligible templates), then rule. Show the **dry-run table** (created / exists / meter required), then confirm.
- **Form:**
  - The trigger radio shows only the fields that trigger needs.
  - The meter type is displayed from the category (read-only).
  - "Counting starts from" defaults to today.
  - The current meter is prefilled from the asset's latest reading.
  - Lead time defaults to 7.
  - Plain-language preview: "Next due 14 Jan 2027 or at 13,347 hours, whichever comes first".
- Supervisors, technicians and auditors see schedules read-only.
- Build against `mock.ts` first. The mock must apply the template-category and duplicate rules.

### Tests and checks
- **Domain tests:**
  - `Reconfigure` re-validates and recomputes the next due point for each trigger.
  - Changing the interval from 90 to 30 days moves `NextDueAt` back.
  - Meter → Time clears `NextDueMeter`.
  - The baseline in the site zone gives the right UTC instant across a non-UTC zone.
- **smoke.py additions:**
  1. Create and publish a Pump inspection template through the templates API (the J-01…J-03 path), then create a time schedule on Pool pump 3, which is Unscheduled. The dashboard's `unscheduled` count drops by one.
  2. A duplicate gives 422 `schedule.duplicate`.
  3. A template from another category gives 422 `schedule.template_mismatch`.
  4. The bulk dry run writes nothing; the bulk commit creates the listed rows.
  5. A technician on `POST /schedules` gets 403.
- **Test guide:** D-11, where a capture advances the whichever-first schedule, must still pass. G-01…G-04 dashboard counts must match the schedules created on the screen. Rigel adds test-guide rows for the new screens.

---

## Sequencing
1. **Day 0 (this note):** contract fixed.
2. **Backend — each in its own PR against its issue:**
   1. Users API.
   2. Schedules API with migration 0002.
   - Each PR ships domain tests and smoke checks with it.
3. **Frontend — each in its own PR against its issue, built on `mock.ts` in parallel:**
   1. Users screen.
   2. Schedules screens.
   - When the API PR lands, switch from the mock to the real API and run the gate.
4. **DTO triple:** whoever merges second reconciles any drift between `Dtos.cs` and `types.ts` / `mock.ts`. The frontend PR includes the `types.ts` / `mock.ts` half; the backend PR includes `Dtos.cs`.
5. **Template editor (blocker 3, #7):** follows on the same pattern. It also unblocks the seed fix for per-category templates.

Requirement references: the plan's NFR IDs are used where they apply:
- NFR-15: tenant isolation in the data layer.
- NFR-19/20: credentials only as salted hashes.
- NFR-22–24: append-only evidence and UTC.

FR numbers live in the Requirements Specification v0.2, which is not in the repository. The plan's feature rows used instead are:
- Section 12, "Deactivation keeps history".
- Section 6, "Maintenance schedules", "Automatic advancement", "Usage-rate forecasting", "Site-local time" and "Bulk schedule application".
