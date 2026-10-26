using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AssetLogger.Contracts;
using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Captures;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Scheduling;
using AssetLogger.Domain.Templates;
using AssetLogger.Domain.Tenancy;
using AssetLogger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace AssetLogger.Api.Services;

/// <summary>Computes compliance at read time (AD-07). One set-based query for the dashboard, one lookup for a scan.</summary>
public sealed class ComplianceService
{
    private readonly AssetLoggerDbContext _db; private readonly IClock _clock;
    public ComplianceService(AssetLoggerDbContext db, IClock clock) { _db = db; _clock = clock; }

    public async Task<ComplianceCalculator.Result> ForAssetAsync(Asset asset, Site site, CancellationToken ct)
    {
        var schedules = await _db.Schedules.Where(s => s.AssetId == asset.Id && s.IsActive).ToListAsync(ct);
        var latest = await LatestMeterAsync(asset.Id, ct);
        return ComplianceCalculator.Compute(new(schedules, latest?.Value, _clock.UtcNow, site.TimeZone));
    }

    public async Task<MeterReading?> LatestMeterAsync(Guid assetId, CancellationToken ct)
        => await _db.Readings.Where(r => r.AssetId == assetId).OrderByDescending(r => r.ReadAt).FirstOrDefaultAsync(ct);

    /// <summary>Latest reading per asset via a correlated max — translates to plain SQL on every EF Core 8 provider.</summary>
    public async Task<Dictionary<Guid, decimal?>> LatestMetersAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
        => await _db.Readings
            .Where(r => assetIds.Contains(r.AssetId) && r.ReadAt == _db.Readings.Where(x => x.AssetId == r.AssetId).Max(x => x.ReadAt))
            .Select(r => new { r.AssetId, Value = (decimal?)r.Value })
            .ToDictionaryAsync(x => x.AssetId, x => x.Value, ct);

    /// <summary>The asset's observed usage per day from its last 8 readings, plus an optional extra point (the capture being committed).</summary>
    public async Task<decimal?> UsageRateAsync(Guid assetId, (DateTimeOffset At, decimal Value)? extra, CancellationToken ct)
    {
        var recent = await _db.Readings.Where(r => r.AssetId == assetId).OrderByDescending(r => r.ReadAt).Take(8).Select(r => new { r.ReadAt, r.Value }).ToListAsync(ct);
        var pts = recent.Select(r => (r.ReadAt, r.Value)).ToList();
        if (extra is { } e) pts.Add((e.At, e.Value));
        return UsageProjector.RatePerDay(pts);
    }

    public async Task<Dictionary<Guid, ComplianceCalculator.Result>> ForAllAsync(IReadOnlyList<Asset> assets, Dictionary<Guid, Site> sites, CancellationToken ct)
    {
        var ids = assets.Select(a => a.Id).ToList();
        var schedules = await _db.Schedules.Where(s => ids.Contains(s.AssetId) && s.IsActive).ToListAsync(ct);
        var latest = await LatestMetersAsync(ids, ct);
        var byAsset = schedules.GroupBy(s => s.AssetId).ToDictionary(g => g.Key, g => (IReadOnlyList<MaintenanceSchedule>)g.ToList());
        var now = _clock.UtcNow;
        return assets.ToDictionary(a => a.Id, a => ComplianceCalculator.Compute(new(
            byAsset.TryGetValue(a.Id, out var s) ? s : Array.Empty<MaintenanceSchedule>(),
            latest.TryGetValue(a.Id, out var m) ? m : null, now, sites[a.SiteId].TimeZone)));
    }

    public static ComplianceDto ToDto(ComplianceCalculator.Result r)
        => new(r.Status.ToString(), r.Driver?.Name, r.DaysUntilDue, r.Driver?.NextDueAt, r.Driver?.NextDueMeter);
}

/// <summary>Idempotent capture: builds the log through the domain factory and relies on UNIQUE(tenant_id, submission_id).</summary>
public sealed class CaptureService
{
    private readonly AssetLoggerDbContext _db; private readonly IClock _clock; private readonly IObjectStore _store; private readonly ComplianceService _compliance; private readonly AuditService _audit;
    public const decimal MaxPlausibleIncrease = 600m; // meter units per service interval before a warning; configurable per category in Phase 2
    public CaptureService(AssetLoggerDbContext db, IClock clock, IObjectStore store, ComplianceService compliance, AuditService audit)
    { _db = db; _clock = clock; _store = store; _compliance = compliance; _audit = audit; }

    public async Task<(CaptureResultDto? Result, IReadOnlyList<ProblemItemDto> Problems)> SubmitAsync(CaptureRequestDto dto, Guid technicianId, Guid tenantId, CancellationToken ct)
    {
        // 1. Idempotency short-circuit: a retransmission returns the original.
        var existing = await _db.ServiceLogs.FirstOrDefaultAsync(l => l.SubmissionId == dto.SubmissionId, ct);
        if (existing is not null) return (await ResultFor(existing, alreadyExisted: true, ct, dto.Attachments), Array.Empty<ProblemItemDto>());

        var asset = await _db.Assets.FirstOrDefaultAsync(a => a.Id == dto.AssetId, ct) ?? throw new DomainException("asset.not_found", "Asset not found.");
        var version = await _db.TemplateVersions.FirstOrDefaultAsync(v => v.Id == dto.TemplateVersionId, ct) ?? throw new DomainException("template.not_found", "Template version not found.");
        var latest = await _compliance.LatestMeterAsync(asset.Id, ct);
        var reset = latest is null ? null : await _db.Resets.Where(r => r.AssetId == asset.Id && r.ResetAt > latest.ReadAt).OrderByDescending(r => r.ResetAt).FirstOrDefaultAsync(ct);

        var req = new CaptureRequest(dto.AssetId, technicianId, dto.TemplateVersionId, dto.SubmissionId, dto.CapturedAt,
            dto.Responses.Select(r => new ResponseInput(r.ItemId, r.Bool, r.Numeric, r.Text)).ToList(),
            dto.Readings.Select(r => new ReadingInput(Enum.Parse<MeterType>(r.MeterType, true), r.Value)).ToList(),
            dto.Attachments.Select(a => new AttachmentInput(a.ItemId, a.ContentType, a.SizeBytes, a.Sha256, a.CapturedAt)).ToList(),
            dto.Notes, dto.SupersedesLogId, dto.CorrelationId);

        var (log, problems) = CaptureFactory.Build(req, tenantId, version, asset, latest?.Value, reset, MaxPlausibleIncrease, _clock);
        if (log is null) return (null, problems.Select(p => new ProblemItemDto(p.Code, p.Message, p.ItemId)).ToList());

        // 2. Commit the log and its children in one transaction; advance schedules that this template closes.
        //    The retrying execution strategy owns the transaction, so the whole unit is replayed on a transient failure:
        //    each attempt starts from a clean change tracker, and changes are accepted only after the commit.
        var strategy = _db.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                _db.ChangeTracker.Clear();
                await using var tx = await _db.Database.BeginTransactionAsync(ct);
                _db.ServiceLogs.Add(log);
                var meterAtCompletion = log.Readings.OrderByDescending(r => r.ReadAt).Select(r => (decimal?)r.Value).FirstOrDefault();
                var schedules = await _db.Schedules.Where(s => s.AssetId == asset.Id && s.TemplateId == version.TemplateId && s.IsActive).ToListAsync(ct);
                decimal? rate = null;
                if (schedules.Any(s => MaintenanceSchedule.UsesMeter(s.Trigger)))
                    rate = await _compliance.UsageRateAsync(asset.Id, meterAtCompletion is { } m ? (log.CapturedAt, m) : null, ct);
                foreach (var s in schedules) s.Advance(log.CapturedAt, meterAtCompletion ?? s.LastCompletedMeter, rate);
                _audit.Record(tenantId, "service_log", log.Id, "committed", technicianId, new { log.SubmissionId, log.CorrelationId, responses = log.Responses.Count, readings = log.Readings.Count, attachments = log.Attachments.Count });
                await _db.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
                await tx.CommitAsync(ct);
            });
            _db.ChangeTracker.AcceptAllChanges();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" } pg && pg.ConstraintName == "ux_service_log_submission")
        {
            // 3. Lost the race with our own retry: return the row that won. (The transaction was rolled back when it was disposed.)
            _db.ChangeTracker.Clear();
            var won = await _db.ServiceLogs.FirstAsync(l => l.SubmissionId == dto.SubmissionId, ct);
            return (await ResultFor(won, alreadyExisted: true, ct, dto.Attachments), Array.Empty<ProblemItemDto>());
        }
        return (await ResultFor(log, alreadyExisted: false, ct, dto.Attachments), Array.Empty<ProblemItemDto>());
    }

    public async Task ConfirmAttachmentAsync(Guid logId, ConfirmAttachmentDto dto, CancellationToken ct)
    {
        var log = await _db.ServiceLogs.FirstOrDefaultAsync(l => l.Id == logId, ct) ?? throw new DomainException("log.not_found", "Service log not found.");
        var att = log.Attachments.FirstOrDefault(a => a.Id == dto.AttachmentId) ?? throw new DomainException("attachment.not_found", "Attachment not found.");
        if (!await _store.ExistsAsync(att.BlobKey, ct)) throw new DomainException("attachment.missing", "Object not found in storage; upload first.");
        att.MarkReceived(dto.Sha256);
        await _db.SaveChangesAsync(ct);
    }

    private async Task<CaptureResultDto> ResultFor(ServiceLog log, bool alreadyExisted, CancellationToken ct, IReadOnlyList<CaptureAttachmentDto>? declared = null)
    {
        var uploads = new List<UploadSlotDto>();
        foreach (var a in log.Attachments.Where(a => !a.Received))
        {
            var clientRef = declared?.FirstOrDefault(d => string.Equals(d.Sha256, a.Sha256, StringComparison.OrdinalIgnoreCase))?.ClientRef ?? Guid.Empty;
            var url = await _store.PresignUploadAsync(a.BlobKey, a.ContentType, a.SizeBytes, TimeSpan.FromMinutes(15), ct);
            uploads.Add(new UploadSlotDto(clientRef, a.Id, url.ToString(), a.BlobKey));
        }
        var asset = await _db.Assets.FirstAsync(a => a.Id == log.AssetId, ct);
        var site = await _db.Sites.FirstAsync(s => s.Id == asset.SiteId, ct);
        var compliance = await _compliance.ForAssetAsync(asset, site, ct);
        return new CaptureResultDto(log.Id, alreadyExisted, log.RecordedAt, uploads, ComplianceService.ToDto(compliance));
    }
}

public sealed class AuditService
{
    private readonly AssetLoggerDbContext _db;
    public AuditService(AssetLoggerDbContext db) => _db = db;
    public void Record(Guid tenantId, string entityType, Guid entityId, string action, Guid? actor, object? payload = null)
        => _db.AuditEvents.Add(new AuditEvent { TenantId = tenantId, EntityType = entityType, EntityId = entityId, Action = action, ActorUserId = actor, Payload = payload is null ? null : JsonSerializer.Serialize(payload) });
}

public sealed class TokenService
{
    private readonly string _key; private readonly string _issuer; private readonly TimeSpan _ttl;
    public TokenService(IConfiguration cfg) { _key = cfg["Jwt:Key"]!; _issuer = cfg["Jwt:Issuer"] ?? "assetlogger"; _ttl = TimeSpan.FromMinutes(int.TryParse(cfg["Jwt:Minutes"], out var m) ? m : 15); }
    public SessionDto Issue(AppUser u)
    {
        var expires = DateTimeOffset.UtcNow.Add(_ttl);
        var claims = new[] { new Claim(JwtRegisteredClaimNames.Sub, u.Id.ToString()), new Claim("tid", u.TenantId.ToString()), new Claim(ClaimTypes.Role, u.Role.ToString()), new Claim("name", u.FullName) };
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_key)), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(_issuer, null, claims, expires: expires.UtcDateTime, signingCredentials: creds);
        return new SessionDto(new JwtSecurityTokenHandler().WriteToken(jwt), expires, u.Id, u.FullName, u.Role.ToString(), u.TenantId);
    }
}

public static class Principal
{
    public static Guid UserId(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? p.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static Guid TenantId(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue("tid")!);
}

public static class Mapping
{
    public static TemplateVersionDto ToDto(this ChecklistTemplateVersion v, string name)
        => new(v.Id, v.TemplateId, name, v.Version, v.Items.Select(i => new TemplateItemDto(i.Id, i.Sequence, i.Prompt, i.Type.ToString().ToLowerInvariant(), i.IsMandatory, i.Min, i.Max, i.Choices, i.MapsTo)).ToList());
}
