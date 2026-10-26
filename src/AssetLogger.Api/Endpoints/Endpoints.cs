using System.Security.Cryptography;
using System.Text;
using AssetLogger.Api.Services;
using AssetLogger.Contracts;
using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Captures;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Scheduling;
using AssetLogger.Domain.Templates;
using AssetLogger.Domain.Tenancy;
using AssetLogger.Infrastructure.Persistence;
using AssetLogger.Infrastructure.Storage;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QRCoder;

namespace AssetLogger.Api.Endpoints;

// =====================================================================
// PUBLIC SCAN — anonymous, rate-limited, resolves the tag itself (no tenant in a JWT yet).
// The printed label URL /t/{token} is an SPA page (served by the fallback); the page calls this JSON route.
// =====================================================================
public static class ScanEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/scan/{token}", async (string token, AssetLoggerDbContext db, TenantContext tenant, ComplianceService compliance, IObjectStore store, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            // Tags are looked up without the tenant filter (we don't know the tenant yet), then the tenant is resolved from the tag.
            var tag = await db.Tags.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Token == token, ct);
            var srcHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(http.Connection.RemoteIpAddress?.ToString() ?? "")))[..32];
            if (tag is null) { db.ScanEvents.Add(new ScanEvent { Outcome = ScanOutcome.NotFound, SourceHash = srcHash }); await db.SaveChangesAsync(ct); return Results.NotFound(new ScanContextDto("not_found", null, null, null, Array.Empty<DocumentDto>(), null, null, null, "This code isn't recognised.")); }
            tenant.Resolve(tag.TenantId);
            var t = await db.Tenants.FirstAsync(x => x.Id == tag.TenantId, ct);
            if (!t.IsActive) return Results.Json(new ScanContextDto("suspended", null, null, null, Array.Empty<DocumentDto>(), null, null, null, "This organisation's account is suspended."), statusCode: 410);
            if (!tag.IsActive) { db.ScanEvents.Add(new ScanEvent { TenantId = tag.TenantId, TagId = tag.Id, AssetId = tag.AssetId, Outcome = ScanOutcome.Revoked, SourceHash = srcHash }); await db.SaveChangesAsync(ct);
                return Results.Json(new ScanContextDto("revoked", null, null, null, Array.Empty<DocumentDto>(), null, null, null, "This label was replaced. Search for the asset instead."), statusCode: 410); }
            if (!tag.IsBound) { db.ScanEvents.Add(new ScanEvent { TenantId = tag.TenantId, TagId = tag.Id, Outcome = ScanOutcome.Unbound, SourceHash = srcHash }); await db.SaveChangesAsync(ct);
                return Results.Ok(new ScanContextDto("unbound", null, null, null, Array.Empty<DocumentDto>(), null, null, null, tag.Id.ToString())); }   // message carries the tag id for the registration flow

            var asset = await db.Assets.FirstAsync(a => a.Id == tag.AssetId, ct);
            var site = await db.Sites.FirstAsync(s => s.Id == asset.SiteId, ct);
            var cat = await db.Categories.FirstAsync(c => c.Id == asset.CategoryId, ct);
            var comp = await compliance.ForAssetAsync(asset, site, ct);
            var latest = await compliance.LatestMeterAsync(asset.Id, ct);
            var lastLog = await db.ServiceLogs.Where(l => l.AssetId == asset.Id).OrderByDescending(l => l.RecordedAt).FirstOrDefaultAsync(ct);
            var lastBy = lastLog is null ? null : (await db.Users.FirstOrDefaultAsync(u => u.Id == lastLog.TechnicianUserId, ct))?.FullName;
            // Template: the latest published version bound to this category (Phase 1: one inspection template per category).
            var tmpl = await db.Templates.Where(x => x.CategoryId == asset.CategoryId && x.IsActive && x.Purpose == TemplatePurpose.Inspection).FirstOrDefaultAsync(ct);
            var version = tmpl is null ? null : await db.TemplateVersions.Where(v => v.TemplateId == tmpl.Id && v.PublishedAt != null).OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);
            var docs = await db.Documents.Where(d => d.AssetId == asset.Id || d.CategoryId == asset.CategoryId).ToListAsync(ct);
            var docDtos = new List<DocumentDto>();
            foreach (var d in docs) docDtos.Add(new DocumentDto(d.Id, d.Title, d.ContentType, d.SizeBytes, d.OfflineNominated, (await store.PresignDownloadAsync(d.BlobKey, TimeSpan.FromHours(6), ct)).ToString()));

            db.ScanEvents.Add(new ScanEvent { TenantId = tag.TenantId, TagId = tag.Id, AssetId = asset.Id, Outcome = ScanOutcome.Resolved, SourceHash = srcHash });
            await db.SaveChangesAsync(ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, site.TimeZone).DateTime);
            return Results.Ok(new ScanContextDto("resolved",
                new AssetSummaryDto(asset.Id, asset.Name, asset.Location, site.Name, cat.Name, asset.Make, asset.Model, asset.SerialNumber, asset.CompletenessPercent(), lastLog?.RecordedAt, lastBy, asset.IsUnderWarranty(today), asset.WarrantyExpiry, asset.Status.ToString()),
                ComplianceService.ToDto(comp), version?.ToDto(tmpl!.Name), docDtos, latest?.Value, latest?.MeterType.ToString(), (int)CaptureService.MaxPlausibleIncrease, null));
        }).RequireRateLimiting("scan").AllowAnonymous().WithTags("Scan");
    }
}

// =====================================================================
// AUTH — password session for managers; PIN for technicians
// =====================================================================
public static class AuthEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/auth").RequireRateLimiting("auth").WithTags("Auth");
        g.MapPost("/session", async (LoginRequest req, AssetLoggerDbContext db, IPasswordHasher hasher, TokenService tokens, CancellationToken ct) =>
        {
            var u = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Email == req.Email.ToLowerInvariant() && x.IsActive, ct);
            if (u?.PasswordHash is null || !hasher.Verify(req.Password, u.PasswordHash)) return Results.Unauthorized();
            return Results.Ok(tokens.Issue(u));
        }).AllowAnonymous();
        g.MapPost("/pin", async (PinRequest req, AssetLoggerDbContext db, IPasswordHasher hasher, TokenService tokens, CancellationToken ct) =>
        {
            var u = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Email == req.Email.ToLowerInvariant() && x.IsActive, ct);
            if (u?.PinHash is null || !u.CanCapture || !hasher.Verify(req.Pin, u.PinHash)) return Results.Unauthorized();
            return Results.Ok(tokens.Issue(u));
        }).AllowAnonymous();
        g.MapGet("/me", (HttpContext http) => Results.Ok(new { userId = http.User.UserId(), tenantId = http.User.TenantId(), name = http.User.FindFirst("name")?.Value, role = http.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value })).RequireAuthorization("read");
    }
}

// =====================================================================
// USERS — Admin-managed accounts (design note 0001, section 1). No credential is ever returned, logged or audited.
// =====================================================================
public static class UserEndpoints
{
    private const string EmailConstraint = "app_user_tenant_id_email_key";

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/users").RequireAuthorization("configure").WithTags("Users");

        g.MapGet("", async (AssetLoggerDbContext db, bool? includeInactive, CancellationToken ct) =>
        {
            var q = db.Users.AsQueryable();
            if (includeInactive != true) q = q.Where(u => u.IsActive);
            return Results.Ok((await q.OrderBy(u => u.FullName).ThenBy(u => u.Email).ToListAsync(ct)).Select(ToDto).ToList());
        });

        g.MapPost("", async (CreateUserDto dto, AssetLoggerDbContext db, IPasswordHasher hasher, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId();
            var user = AppUser.Create(tenantId, dto.FullName, dto.Email, ParseRole(dto.Role), dto.Phone);
            if (await db.Users.AnyAsync(u => u.Email == user.Email, ct)) throw DuplicateEmail();   // Create lower-cases the email
            if (!string.IsNullOrEmpty(dto.Password)) { CredentialPolicy.ValidatePassword(dto.Password); user.SetPasswordHash(hasher.Hash(dto.Password)); }
            if (!string.IsNullOrEmpty(dto.Pin)) { CredentialPolicy.ValidatePin(dto.Pin); user.SetPinHash(hasher.Hash(dto.Pin)); }
            user.EnsureCanSignIn();
            db.Users.Add(user);
            audit.Record(tenantId, "app_user", user.Id, "created", http.User.UserId(), new { role = user.Role.ToString(), hasPassword = user.HasPassword, hasPin = user.HasPin });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicateEmail(e)) { throw DuplicateEmail(); }   // lost a race to another Admin creating the same email
            return Results.Created($"/api/v1/users/{user.Id}", ToDto(user));
        });

        g.MapPut("/{id:guid}", async (Guid id, UpdateUserDto dto, AssetLoggerDbContext db, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId(); var actor = http.User.UserId(); var role = ParseRole(dto.Role);
            var user = await WithAdminLock(db, tenantId, async () =>
            {
                var u = await Find(db, id, ct);
                var (name, phone, from) = (u.FullName, u.Phone, u.Role);
                if (role != from)
                {
                    if (id == actor) throw new DomainException("user.self", "You cannot change your own role.");
                    if (u.IsActive && from == Role.Admin) await EnsureAnotherActiveAdmin(db, id, ct);
                }
                u.Rename(dto.FullName, dto.Phone);
                u.ChangeRole(role);
                if (name != u.FullName || phone != u.Phone)
                    audit.Record(tenantId, "app_user", id, "updated", actor, new { before = new { fullName = name, phone }, after = new { fullName = u.FullName, phone = u.Phone } });
                if (from != u.Role)
                    audit.Record(tenantId, "app_user", id, "role_changed", actor, new { from = from.ToString(), to = u.Role.ToString() });
                await db.SaveChangesAsync(ct);
                return u;
            }, ct);
            return Results.Ok(ToDto(user));
        });

        g.MapPost("/{id:guid}/pin", async (Guid id, SetPinDto dto, AssetLoggerDbContext db, IPasswordHasher hasher, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var user = await Find(db, id, ct);
            CredentialPolicy.ValidatePin(dto.Pin);
            user.SetPinHash(hasher.Hash(dto.Pin));
            audit.Record(user.TenantId, "app_user", id, "pin_set", http.User.UserId());
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/{id:guid}/password", async (Guid id, SetPasswordDto dto, AssetLoggerDbContext db, IPasswordHasher hasher, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var user = await Find(db, id, ct);
            CredentialPolicy.ValidatePassword(dto.Password);
            user.SetPasswordHash(hasher.Hash(dto.Password));
            audit.Record(user.TenantId, "app_user", id, "password_set", http.User.UserId());
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/{id:guid}/deactivate", async (Guid id, AssetLoggerDbContext db, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId(); var actor = http.User.UserId();
            await WithAdminLock(db, tenantId, async () =>
            {
                var u = await Find(db, id, ct);
                if (id == actor) throw new DomainException("user.self", "You cannot deactivate yourself.");
                if (!u.IsActive) return u;   // idempotent
                if (u.Role == Role.Admin) await EnsureAnotherActiveAdmin(db, id, ct);
                u.Deactivate();
                audit.Record(tenantId, "app_user", id, "deactivated", actor);
                await db.SaveChangesAsync(ct);
                return u;
            }, ct);
            return Results.NoContent();
        });

        g.MapPost("/{id:guid}/reactivate", async (Guid id, AssetLoggerDbContext db, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var user = await Find(db, id, ct);
            if (user.IsActive) return Results.NoContent();   // idempotent
            user.Reactivate();
            audit.Record(user.TenantId, "app_user", id, "reactivated", http.User.UserId());
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static UserDto ToDto(AppUser u) => new(u.Id, u.FullName, u.Email, u.Phone, u.Role.ToString(), u.IsActive, u.HasPassword, u.HasPin);

    private static async Task<AppUser> Find(AssetLoggerDbContext db, Guid id, CancellationToken ct)
        => await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new DomainException("user.not_found", "User not found.");   // the tenant filter hides other tenants' users

    private static DomainException DuplicateEmail() => new("user.duplicate_email", "A user with this email already exists.");
    private static bool IsDuplicateEmail(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: EmailConstraint };

    /// <summary>The role is the enum name in any case. Numbers and comma lists are refused: Enum.TryParse would accept "3" and "Admin,Technician".</summary>
    private static Role ParseRole(string? value)
        => value?.Trim() is { Length: > 0 } v && v.All(char.IsLetter) && Enum.TryParse<Role>(v, ignoreCase: true, out var r) && Enum.IsDefined(r)
            ? r : throw new DomainException("validation.required", "Choose a valid role.");

    private static async Task EnsureAnotherActiveAdmin(AssetLoggerDbContext db, Guid except, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Role == Role.Admin && u.IsActive && u.Id != except, ct))
            throw new DomainException("user.last_admin", "The organisation must keep at least one active Admin.");
    }

    /// <summary>
    /// "Count the other active Admins, then demote one" is a check-then-act: two Admins demoting each other at once would each see that
    /// another Admin remains. A transaction-scoped advisory lock per tenant serialises those writes; it is released with the transaction.
    /// As in CaptureService, the execution strategy owns the transaction, so each attempt starts from a clean change tracker.
    /// </summary>
    private static async Task<T> WithAdminLock<T>(AssetLoggerDbContext db, Guid tenantId, Func<Task<T>> body, CancellationToken ct)
    {
        T result = default!;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended({0}, 0))", new object[] { "app_user_admins:" + tenantId }, ct);
            result = await body();
            await tx.CommitAsync(ct);
        });
        return result;
    }
}

// =====================================================================
// CAPTURES — idempotent submission + attachment confirmation
// =====================================================================
public static class CaptureEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/captures").RequireAuthorization("capture").WithTags("Captures");
        g.MapPost("", async (CaptureRequestDto dto, HttpContext http, CaptureService svc, CancellationToken ct) =>
        {
            var (result, problems) = await svc.SubmitAsync(dto, http.User.UserId(), http.User.TenantId(), ct);
            if (result is null) return Results.Json(new { title = "Capture rejected", status = 422, problems }, statusCode: 422);
            return result.AlreadyExisted ? Results.Ok(result) : Results.Created($"/api/v1/captures/{result.LogId}", result);
        });
        g.MapPost("/{logId:guid}/attachments/confirm", async (Guid logId, ConfirmAttachmentDto dto, CaptureService svc, CancellationToken ct) =>
        { await svc.ConfirmAttachmentAsync(logId, dto, ct); return Results.NoContent(); });
    }
}

// =====================================================================
// ASSETS — registry, import (dry-run), history, documents, meta
// =====================================================================
public static class AssetEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1").WithTags("Assets");

        g.MapGet("/meta", async (AssetLoggerDbContext db, CancellationToken ct) => Results.Ok(new
        {
            sites = await db.Sites.Select(s => new SiteDto(s.Id, s.Name, s.TimeZoneId)).ToListAsync(ct),
            categories = await db.Categories.Select(c => new CategoryDto(c.Id, c.Name, c.MeterType.ToString())).ToListAsync(ct)
        })).RequireAuthorization("read");

        g.MapGet("/assets", async (AssetLoggerDbContext db, ComplianceService compliance, IClock clock, string? q, CancellationToken ct) =>
        {
            var query = db.Assets.Where(a => a.Status != AssetStatus.Retired);
            if (!string.IsNullOrWhiteSpace(q)) { var s = q.Trim().ToLower(); query = query.Where(a => a.Name.ToLower().Contains(s) || (a.SerialNumber != null && a.SerialNumber.ToLower().Contains(s))); }
            var assets = await query.OrderBy(a => a.Name).Take(500).ToListAsync(ct);
            return Results.Ok(await AssetRows(db, compliance, clock, assets, ct));
        }).RequireAuthorization("read");

        g.MapPost("/assets", async (CreateAssetDto dto, AssetLoggerDbContext db, AuditService audit, IClock clock, HttpContext http, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId();
            var asset = Asset.Register(tenantId, dto.SiteId, dto.CategoryId, dto.Name).WithIdentity(dto.Make, dto.Model, dto.SerialNumber).WithLocation(dto.Location)
                .WithDates(dto.InstallDate, dto.WarrantyExpiry).WithCriticality(Enum.Parse<Criticality>(dto.Criticality, true)).WithParent(dto.ParentAssetId);
            if (asset.SerialNumber is { } serial && await SerialExistsAsync(db, serial, ct)) throw DuplicateSerial(serial);
            db.Assets.Add(asset);
            if (dto.InitialMeter is { } meter)
            {
                var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == dto.CategoryId, ct) ?? throw new DomainException("category.not_found", "Category not found.");
                db.Readings.Add(MeterReading.Initial(asset, category, meter, http.User.UserId(), clock));
            }
            if (dto.BindTagId is { } tagId)
            {
                var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == tagId, ct) ?? throw new DomainException("tag.not_found", "Tag not found.");
                tag.Bind(asset.Id);
            }
            audit.Record(tenantId, "asset", asset.Id, "created", http.User.UserId(), dto);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (IsDuplicateSerial(ex)) { throw DuplicateSerial(asset.SerialNumber!); }   // lost a race to another registration
            return Results.Created($"/api/v1/assets/{asset.Id}", new { asset.Id });
        }).RequireAuthorization("register");

        // CSV import with dry-run. Columns: name,site,category,location,make,model,serial,criticality,install_date,warranty_expiry
        g.MapPost("/assets/import", async (HttpRequest req, AssetLoggerDbContext db, AuditService audit, HttpContext http, bool dryRun, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId();
            using var reader = new StreamReader(req.Body);
            var header = (await reader.ReadLineAsync(ct))?.Split(',').Select(h => h.Trim().ToLowerInvariant()).ToList() ?? new();
            int Col(string n) => header.IndexOf(n);
            if (Col("name") < 0 || Col("site") < 0 || Col("category") < 0) return Results.BadRequest(new ImportResultDto(0, 0, new[] { "Header must include name, site, category." }, dryRun));
            var sites = await db.Sites.ToDictionaryAsync(s => s.Name.ToLower(), ct); var cats = await db.Categories.ToDictionaryAsync(c => c.Name.ToLower(), ct);
            var existingSerials = (await db.Assets.Where(a => a.SerialNumber != null).Select(a => a.SerialNumber!).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fileSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int created = 0, skipped = 0, line = 1; var errors = new List<string>(); var toAdd = new List<Asset>(); var duplicateSerial = false;
            string? row;
            while ((row = await reader.ReadLineAsync(ct)) is not null)
            {
                line++; if (string.IsNullOrWhiteSpace(row)) continue;
                var c = row.Split(','); string? V(string n) { var i = Col(n); return i >= 0 && i < c.Length ? c[i].Trim().Trim('"') : null; }
                try
                {
                    if (!sites.TryGetValue((V("site") ?? "").ToLower(), out var site)) { errors.Add($"line {line}: unknown site '{V("site")}'"); skipped++; continue; }
                    if (!cats.TryGetValue((V("category") ?? "").ToLower(), out var cat)) { errors.Add($"line {line}: unknown category '{V("category")}'"); skipped++; continue; }
                    var serial = string.IsNullOrWhiteSpace(V("serial")) ? null : V("serial");   // a blank cell is "no serial" (NULL), not ""
                    if (serial is not null && existingSerials.Contains(serial)) { errors.Add($"line {line}: serial '{serial}' already exists"); duplicateSerial = true; skipped++; continue; }
                    if (serial is not null && !fileSerials.Add(serial)) { errors.Add($"line {line}: serial '{serial}' appears more than once in this file"); duplicateSerial = true; skipped++; continue; }
                    var a = Asset.Register(tenantId, site.Id, cat.Id, V("name") ?? "").WithIdentity(V("make"), V("model"), serial).WithLocation(V("location"))
                        .WithDates(DateOnly.TryParse(V("install_date"), out var idt) ? idt : null, DateOnly.TryParse(V("warranty_expiry"), out var wdt) ? wdt : null)
                        .WithCriticality(Enum.TryParse<Criticality>(V("criticality"), true, out var cr) ? cr : Criticality.Medium);
                    toAdd.Add(a); created++;
                }
                catch (DomainException e) { errors.Add($"line {line}: {e.Message}"); skipped++; }
            }
            // A committing import with a serial conflict is refused as a whole (the dry run above lists the lines).
            if (!dryRun && duplicateSerial)
                return Results.Json(new { type = "about:blank", title = "Duplicate serial number", status = 422, code = "asset.duplicate_serial",
                    detail = "Serial numbers must be unique in your organisation. Nothing was imported.", errors }, statusCode: 422);
            if (!dryRun && errors.Count == 0)
            {
                db.Assets.AddRange(toAdd); audit.Record(tenantId, "asset", Guid.Empty, "imported", http.User.UserId(), new { created });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException ex) when (IsDuplicateSerial(ex))
                { throw new DomainException("asset.duplicate_serial", "A serial number in this file was registered by someone else during the import. Nothing was imported; run a dry run to see which."); }
            }
            return Results.Ok(new ImportResultDto(created, skipped, errors, dryRun || errors.Count > 0));
        }).RequireAuthorization("manage");

        g.MapGet("/assets/{id:guid}/history", async (Guid id, AssetLoggerDbContext db, IObjectStore store, CancellationToken ct) =>
        {
            var logs = await db.ServiceLogs.Where(l => l.AssetId == id).OrderByDescending(l => l.RecordedAt).Take(200).ToListAsync(ct);
            var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            var versions = await db.TemplateVersions.Where(v => logs.Select(l => l.TemplateVersionId).Contains(v.Id)).ToListAsync(ct);
            var tmplNames = await db.Templates.ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            var items = versions.SelectMany(v => v.Items).ToDictionary(i => i.Id);
            var result = new List<HistoryEntryDto>();
            foreach (var l in logs)
            {
                var v = versions.First(x => x.Id == l.TemplateVersionId);
                var atts = new List<HistoryAttachmentDto>();
                foreach (var a in l.Attachments) atts.Add(new(a.Id, (await store.PresignDownloadAsync(a.BlobKey, TimeSpan.FromMinutes(30), ct)).ToString(), a.Sha256, a.CapturedAt, a.Received));
                result.Add(new HistoryEntryDto(l.Id, l.RecordedAt, l.CapturedAt, users.GetValueOrDefault(l.TechnicianUserId, "?"), tmplNames.GetValueOrDefault(v.TemplateId, "?"), v.Version, l.SupersedesLogId,
                    l.Responses.Select(r => new HistoryResponseDto(items[r.ChecklistItemId].Prompt, items[r.ChecklistItemId].Type.ToString().ToLower(), r.ValueBool, r.ValueNumeric, r.ValueText, r.OutOfTolerance)).ToList(),
                    l.Readings.Select(r => new CaptureReadingDto(r.MeterType.ToString(), r.Value)).ToList(), atts, l.Notes));
            }
            return Results.Ok(result);
        }).RequireAuthorization("read");

        g.MapPost("/assets/{id:guid}/documents", async (Guid id, HttpRequest req, AssetLoggerDbContext db, IObjectStore store, HttpContext http, string title, bool offline, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId(); var key = $"t/{tenantId:N}/docs/{Uuid7.New():N}";
            await store.PutAsync(key, req.Body, req.ContentType ?? "application/octet-stream", ct);
            var doc = AssetDocument.Create(tenantId, title, key, req.ContentType ?? "application/octet-stream", req.ContentLength ?? 0, id, null, offline);
            db.Documents.Add(doc); await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/assets/{id}/documents/{doc.Id}", new { doc.Id });
        }).RequireAuthorization("manage");
    }

    // Serial numbers are unique per tenant (ux_asset_serial). Checked up front, ignoring case as the import always has, for a
    // clear 422; the index still settles a race between two registrations, and that violation maps to the same 422.
    private static Task<bool> SerialExistsAsync(AssetLoggerDbContext db, string serial, CancellationToken ct)
        => db.Assets.AnyAsync(a => a.SerialNumber != null && a.SerialNumber.ToLower() == serial.ToLower(), ct);
    private static DomainException DuplicateSerial(string serial) => new("asset.duplicate_serial", $"An asset with serial number '{serial}' already exists.");
    private static bool IsDuplicateSerial(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_asset_serial" };

    internal static async Task<List<AssetListItemDto>> AssetRows(AssetLoggerDbContext db, ComplianceService compliance, IClock clock, List<Asset> assets, CancellationToken ct)
    {
        var sites = await db.Sites.ToDictionaryAsync(s => s.Id, ct); var cats = await db.Categories.ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var comp = await compliance.ForAllAsync(assets, sites, ct);
        var ids = assets.Select(a => a.Id).ToList();
        var lastService = await db.ServiceLogs.Where(l => ids.Contains(l.AssetId)).GroupBy(l => l.AssetId).Select(g => new { AssetId = g.Key, At = g.Max(l => l.RecordedAt) }).ToDictionaryAsync(x => x.AssetId, x => x.At, ct);
        var tags = await db.Tags.Where(t => t.AssetId != null && ids.Contains(t.AssetId.Value) && t.RevokedAt == null).ToDictionaryAsync(t => t.AssetId!.Value, t => t.ShortCode, ct);
        return assets.Select(a =>
        {
            var c = comp[a.Id]; var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, sites[a.SiteId].TimeZone).DateTime);
            return new AssetListItemDto(a.Id, a.Name, sites[a.SiteId].Name, cats[a.CategoryId], a.Status.ToString(), c.Status.ToString(), a.Location, a.SerialNumber,
                lastService.TryGetValue(a.Id, out var ls) ? ls : null, c.Driver?.NextDueAt, a.CompletenessPercent(), tags.GetValueOrDefault(a.Id), a.IsUnderWarranty(today));
        }).ToList();
    }
}

// =====================================================================
// TAGS — batch issue (pool or bound), revoke/reissue, QR PNGs
// =====================================================================
public static class TagEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/tags").RequireAuthorization("manage").WithTags("Tags");
        g.MapPost("/batches", async (TagBatchRequestDto dto, AssetLoggerDbContext db, IClock clock, IConfiguration cfg, HttpContext http, AuditService audit, CancellationToken ct) =>
        {
            var tenantId = http.User.TenantId();
            var batch = LabelBatch.Create(tenantId, dto.AssetId is null ? dto.Quantity : 1, http.User.UserId(), clock);
            db.LabelBatches.Add(batch);
            var tags = new List<QrTag>();
            for (int i = 0; i < batch.Quantity; i++) tags.Add(QrTag.Issue(tenantId, clock, dto.AssetId, batch.Id));
            db.Tags.AddRange(tags);
            audit.Record(tenantId, "label_batch", batch.Id, "issued", http.User.UserId(), new { batch.Quantity, dto.AssetId });
            await db.SaveChangesAsync(ct);
            var baseUrl = (cfg["PublicBaseUrl"] ?? "http://localhost:8080").TrimEnd('/');
            return Results.Ok(new { batchId = batch.Id, tags = tags.Select(t => ToDto(t, baseUrl)).ToList() });
        });
        g.MapPost("/{id:guid}/revoke", async (Guid id, AssetLoggerDbContext db, IClock clock, IConfiguration cfg, HttpContext http, AuditService audit, bool reissue, CancellationToken ct) =>
        {
            var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new DomainException("tag.not_found", "Tag not found.");
            tag.Revoke(clock); QrTag? fresh = null;
            if (reissue && tag.AssetId is { } assetId) { fresh = QrTag.Issue(tag.TenantId, clock, assetId); db.Tags.Add(fresh); }
            audit.Record(tag.TenantId, "qr_tag", tag.Id, "revoked", http.User.UserId(), new { reissued = fresh?.Id });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { revoked = tag.Id, replacement = fresh is null ? null : ToDto(fresh, (cfg["PublicBaseUrl"] ?? "http://localhost:8080").TrimEnd('/')) });
        });
        g.MapGet("", async (AssetLoggerDbContext db, IConfiguration cfg, bool? unbound, CancellationToken ct) =>
        {
            var q = db.Tags.Where(t => t.RevokedAt == null); if (unbound == true) q = q.Where(t => t.AssetId == null);
            var baseUrl = (cfg["PublicBaseUrl"] ?? "http://localhost:8080").TrimEnd('/');
            return Results.Ok((await q.OrderByDescending(t => t.IssuedAt).Take(200).ToListAsync(ct)).Select(t => ToDto(t, baseUrl)));
        });
    }
    private static TagDto ToDto(QrTag t, string baseUrl)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode($"{baseUrl}/t/{t.Token}", QRCodeGenerator.ECCLevel.H);   // ECC level H: survives ~30% damage
        var png = new PngByteQRCode(data).GetGraphic(8);
        return new TagDto(t.Id, t.Token, t.ShortCode, $"{baseUrl}/t/{t.Token}", t.AssetId, t.IsActive, Convert.ToBase64String(png));
    }
}

// =====================================================================
// TEMPLATES — author, add items, publish (immutable thereafter), new version
// =====================================================================
public static class TemplateEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/templates").RequireAuthorization("configure").WithTags("Templates");
        g.MapGet("", async (AssetLoggerDbContext db, CancellationToken ct) =>
        {
            var tmpls = await db.Templates.Where(t => t.IsActive).ToListAsync(ct);
            var versions = await db.TemplateVersions.ToListAsync(ct);
            return Results.Ok(tmpls.Select(t => new
            {
                t.Id, t.Name, t.CategoryId, purpose = t.Purpose.ToString(),
                versions = versions.Where(v => v.TemplateId == t.Id).OrderBy(v => v.Version).Select(v => new { dto = v.ToDto(t.Name), published = v.IsPublished, frozen = v.IsFrozen }).ToList()
            }));
        });
        g.MapPost("", async (CreateTemplateDto dto, AssetLoggerDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var t = ChecklistTemplate.Create(http.User.TenantId(), dto.Name, dto.CategoryId, Enum.Parse<TemplatePurpose>(dto.Purpose, true));
            var v = ChecklistTemplateVersion.Draft(t.TenantId, t.Id, 1);
            db.Templates.Add(t); db.TemplateVersions.Add(v); await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/templates/{t.Id}", new { templateId = t.Id, versionId = v.Id });
        });
        g.MapPost("/versions/{versionId:guid}/items", async (Guid versionId, AddItemDto dto, AssetLoggerDbContext db, CancellationToken ct) =>
        {
            var v = await db.TemplateVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw new DomainException("template.not_found", "Version not found.");
            var item = v.AddItem(dto.Prompt, Enum.Parse<ResponseType>(dto.Type, true), dto.Mandatory, dto.Min, dto.Max, dto.MapsTo, dto.Choices);
            await db.SaveChangesAsync(ct); return Results.Created($"/api/v1/templates/versions/{versionId}/items/{item.Id}", new { item.Id, item.Sequence });
        });
        g.MapPost("/versions/{versionId:guid}/publish", async (Guid versionId, AssetLoggerDbContext db, IClock clock, AuditService audit, HttpContext http, CancellationToken ct) =>
        {
            var v = await db.TemplateVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw new DomainException("template.not_found", "Version not found.");
            v.Publish(clock); audit.Record(v.TenantId, "template_version", v.Id, "published", http.User.UserId(), new { v.Version });
            await db.SaveChangesAsync(ct); return Results.NoContent();
        });
        g.MapPost("/versions/{versionId:guid}/next", async (Guid versionId, AssetLoggerDbContext db, CancellationToken ct) =>
        {
            var v = await db.TemplateVersions.FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw new DomainException("template.not_found", "Version not found.");
            var next = v.NextDraft(); db.TemplateVersions.Add(next); await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/templates/versions/{next.Id}", new { versionId = next.Id, next.Version });
        });
    }
}

// =====================================================================
// DASHBOARD — the manager's one screen
// =====================================================================
public static class DashboardEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/dashboard", async (AssetLoggerDbContext db, ITenantContext tenant, ComplianceService compliance, IClock clock, CancellationToken ct) =>
        {
            var assets = await db.Assets.Where(a => a.Status != AssetStatus.Retired).OrderBy(a => a.Name).ToListAsync(ct);
            var rows = await AssetEndpoints.AssetRows(db, compliance, clock, assets, ct);
            var weekAgo = clock.UtcNow.AddDays(-7);
            // scan_event is not a TenantEntity (not-found scans have no tenant), so the global filter does not apply: scope it explicitly.
            var scans = await db.ScanEvents.CountAsync(s => s.TenantId == tenant.TenantId && s.ScannedAt >= weekAgo, ct);
            var captures = await db.ServiceLogs.CountAsync(l => l.RecordedAt >= weekAgo, ct);
            var tagged = await db.Tags.Where(t => t.AssetId != null && t.RevokedAt == null).Select(t => t.AssetId).Distinct().CountAsync(ct);
            var sites = await db.Sites.ToDictionaryAsync(s => s.Id, ct);
            var warranty = assets.Where(a => a.IsUnderWarranty(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, sites[a.SiteId].TimeZone).DateTime)) && a.Status == AssetStatus.Down)
                .Select(a => new WarrantyAlertDto(a.Id, a.Name, a.WarrantyExpiry!.Value, "Asset is down and still under warranty — consider a claim before paying for a repair.")).ToList();
            return Results.Ok(new DashboardDto(tagged, assets.Count,
                rows.Count(r => r.Compliance == "DueSoon"), rows.Count(r => r.Compliance == "Overdue"), rows.Count(r => r.Compliance == "Unscheduled"),
                null, scans, captures, rows, warranty));
        }).RequireAuthorization("read").WithTags("Dashboard");
    }
}

// =====================================================================
// REPORTS — history to Excel (OpenXML)
// =====================================================================
public static class ReportEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/reports/history.xlsx", async (AssetLoggerDbContext db, CancellationToken ct) =>
        {
            var logs = await db.ServiceLogs.OrderByDescending(l => l.RecordedAt).Take(5000).ToListAsync(ct);
            var assets = await db.Assets.ToDictionaryAsync(a => a.Id, a => a.Name, ct); var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            var ms = new MemoryStream();
            using (var doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
            {
                var wb = doc.AddWorkbookPart(); wb.Workbook = new Workbook();
                var ws = wb.AddNewPart<WorksheetPart>(); var sheetData = new SheetData(); ws.Worksheet = new Worksheet(sheetData);
                wb.Workbook.AppendChild(new Sheets(new Sheet { Id = wb.GetIdOfPart(ws), SheetId = 1, Name = "Service history" }));
                Row R(params object?[] cells) { var r = new Row(); foreach (var c in cells) r.Append(new Cell { DataType = CellValues.String, CellValue = new CellValue(c?.ToString() ?? "") }); return r; }
                sheetData.Append(R("Recorded (UTC)", "Captured (device)", "Asset", "Technician", "Template version", "Meter", "Responses", "Photos", "Supersedes", "Notes"));
                foreach (var l in logs)
                    sheetData.Append(R(l.RecordedAt.ToString("u"), l.CapturedAt.ToString("u"), assets.GetValueOrDefault(l.AssetId), users.GetValueOrDefault(l.TechnicianUserId), l.TemplateVersionId,
                        l.Readings.FirstOrDefault()?.Value, l.Responses.Count, l.Attachments.Count(a => a.Received), l.SupersedesLogId, l.Notes));
                wb.Workbook.Save();
            }
            ms.Position = 0;
            return Results.File(ms, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"service-history-{DateTime.UtcNow:yyyyMMdd}.xlsx");
        }).RequireAuthorization("read").WithTags("Reports");
    }
}

// =====================================================================
// DEV BLOBS — local object store used when no R2 is configured (never enabled in production)
// =====================================================================
public static class DevBlobEndpoints
{
    public static void Map(WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return;
        app.MapPut("/dev-blob/{**key}", async (string key, HttpRequest req, IObjectStore store, CancellationToken ct) =>
        { await store.PutAsync(key, req.Body, req.ContentType ?? "application/octet-stream", ct); return Results.Ok(); }).AllowAnonymous();
        app.MapGet("/dev-blob/{**key}", (string key, IObjectStore store) => store is LocalObjectStore l ? Results.Stream(l.Open(key)) : Results.NotFound()).AllowAnonymous();
    }
}
