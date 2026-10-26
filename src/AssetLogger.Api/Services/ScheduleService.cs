using AssetLogger.Contracts;
using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Scheduling;
using AssetLogger.Domain.Templates;
using AssetLogger.Domain.Tenancy;
using AssetLogger.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AssetLogger.Api.Services;

/// <summary>
/// Maintenance schedules (design note 0001, section 2). The rules live in the domain (<see cref="MaintenanceSchedule"/>, <see cref="ScheduleTemplateRule"/>,
/// <see cref="ScheduleBaseline"/>); this class loads what they need, commits, audits and maps the one unique index to a clear 422.
/// </summary>
public sealed class ScheduleService
{
    public const int BulkLimit = 1000;
    private const string ActiveUniqueIndex = "ux_schedule_asset_template_active";

    private readonly AssetLoggerDbContext _db; private readonly IClock _clock; private readonly ComplianceService _compliance; private readonly AuditService _audit;
    public ScheduleService(AssetLoggerDbContext db, IClock clock, ComplianceService compliance, AuditService audit)
    { _db = db; _clock = clock; _compliance = compliance; _audit = audit; }

    // ---- reads ----

    public async Task<IReadOnlyList<ScheduleDto>> ListAsync(Guid? assetId, Guid? categoryId, Guid? siteId, bool includeInactive, CancellationToken ct)
    {
        var q = _db.Schedules.AsQueryable();
        if (!includeInactive) q = q.Where(s => s.IsActive);
        if (assetId is { } a) q = q.Where(s => s.AssetId == a);
        if (categoryId is { } c) q = q.Where(s => _db.Assets.Any(x => x.Id == s.AssetId && x.CategoryId == c));
        if (siteId is { } st) q = q.Where(s => _db.Assets.Any(x => x.Id == s.AssetId && x.SiteId == st));
        var schedules = await q.ToListAsync(ct);
        if (schedules.Count == 0) return Array.Empty<ScheduleDto>();

        var assetIds = schedules.Select(s => s.AssetId).Distinct().ToList();
        var templateIds = schedules.Select(s => s.TemplateId).Distinct().ToList();
        var assets = await _db.Assets.Where(x => assetIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var sites = await _db.Sites.ToDictionaryAsync(x => x.Id, ct);
        var templates = await _db.Templates.Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var meters = await _compliance.LatestMetersAsync(assetIds, ct);
        var now = _clock.UtcNow;
        return schedules
            .Select(s => { var asset = assets[s.AssetId]; return ToDto(s, asset, sites[asset.SiteId], templates.GetValueOrDefault(s.TemplateId, "?"), meters.GetValueOrDefault(s.AssetId), now); })
            .OrderBy(d => d.AssetName, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What the schedule form needs: the category's meter type and eligible templates, and for one machine its site zone and latest meter.</summary>
    public async Task<ScheduleOptionsDto> OptionsAsync(Guid? assetId, Guid? categoryId, CancellationToken ct)
    {
        Guard.True(assetId.HasValue ^ categoryId.HasValue, "validation.required", "Give either assetId or categoryId.");
        Asset? asset = null; Site? site = null;
        if (assetId is { } aid)
        {
            asset = await _db.Assets.FirstOrDefaultAsync(x => x.Id == aid, ct) ?? throw new DomainException("asset.not_found", "Asset not found.");
            site = await _db.Sites.FirstAsync(x => x.Id == asset.SiteId, ct);
            categoryId = asset.CategoryId;
        }
        var category = await _db.Categories.FirstOrDefaultAsync(x => x.Id == categoryId, ct) ?? throw new DomainException("category.not_found", "Category not found.");
        var templates = await EligibleTemplatesAsync(category.Id, ct);
        var latest = asset is null ? null : (await _compliance.LatestMetersAsync(new[] { asset.Id }, ct)).GetValueOrDefault(asset.Id);
        return new ScheduleOptionsDto(category.Id, category.Name, category.MeterType.ToString(), asset?.Id, site?.TimeZoneId, latest, templates);
    }

    // ---- writes ----

    public async Task<ScheduleDto> CreateAsync(ScheduleRequestDto dto, Guid tenantId, Guid actor, CancellationToken ct)
    {
        var (asset, site, category) = await LoadAssetAsync(dto.AssetId, ct);
        var trigger = MaintenanceSchedule.ParseTrigger(dto.Trigger);
        var name = MaintenanceSchedule.Validate(dto.Name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays);
        var template = await EnsureTemplateAsync(dto.TemplateId, category.Id, ct);
        if (await HasActiveAsync(asset.Id, template.Id, exceptId: null, ct)) throw Duplicate();

        var now = _clock.UtcNow;
        var completedAt = ScheduleBaseline.Resolve(dto.LastCompletedOn, now, site.TimeZone);
        var latest = (await _compliance.LatestMetersAsync(new[] { asset.Id }, ct)).GetValueOrDefault(asset.Id);
        var meter = dto.LastCompletedMeter ?? latest;
        if (MaintenanceSchedule.UsesMeter(trigger)) Guard.True(meter.HasValue, "schedule.meter_required", "A meter-based schedule needs a meter reading to count from; enter the current reading.");

        var schedule = MaintenanceSchedule.Create(tenantId, asset.Id, template.Id, name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays);
        var rate = MaintenanceSchedule.UsesMeter(trigger) ? await _compliance.UsageRateAsync(asset.Id, null, ct) : null;
        schedule.Baseline(completedAt, meter, rate);

        _db.Schedules.Add(schedule);
        _audit.Record(tenantId, "maintenance_schedule", schedule.Id, "created", actor, Snapshot(schedule));
        await SaveAsync(ct);
        return ToDto(schedule, asset, site, template.Name, latest, now);
    }

    public async Task<ScheduleDto> UpdateAsync(Guid id, ScheduleRequestDto dto, Guid actor, CancellationToken ct)
    {
        var schedule = await _db.Schedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new DomainException("schedule.not_found", "Schedule not found.");
        Guard.True(dto.AssetId == schedule.AssetId, "schedule.asset_immutable", "A schedule belongs to one machine. Deactivate it and create a new one for another machine.");
        var (asset, site, category) = await LoadAssetAsync(schedule.AssetId, ct);
        var trigger = MaintenanceSchedule.ParseTrigger(dto.Trigger);
        Guard.True(schedule.IsActive, "schedule.inactive", "A deactivated schedule cannot be edited. Create a new one.");
        MaintenanceSchedule.Validate(dto.Name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays);
        var template = await EnsureTemplateAsync(dto.TemplateId, category.Id, ct);
        if (await HasActiveAsync(asset.Id, template.Id, exceptId: schedule.Id, ct)) throw Duplicate();

        // An edit that leaves the baseline out keeps the one on record; only a schedule that never had one starts counting today.
        var now = _clock.UtcNow;
        var completedAt = dto.LastCompletedOn is null && schedule.LastCompletedAt is { } kept ? kept : ScheduleBaseline.Resolve(dto.LastCompletedOn, now, site.TimeZone);
        var latest = (await _compliance.LatestMetersAsync(new[] { asset.Id }, ct)).GetValueOrDefault(asset.Id);
        var meter = dto.LastCompletedMeter ?? schedule.LastCompletedMeter ?? latest;
        var rate = MaintenanceSchedule.UsesMeter(trigger) ? await _compliance.UsageRateAsync(asset.Id, null, ct) : null;

        var before = Snapshot(schedule);
        schedule.Reconfigure(template.Id, dto.Name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays, completedAt, meter, rate);
        var after = Snapshot(schedule);
        var changed = after.Keys.Where(k => !Equals(before[k], after[k])).ToList();
        _audit.Record(schedule.TenantId, "maintenance_schedule", schedule.Id, "updated", actor,
            new { before = changed.ToDictionary(k => k, k => before[k]), after = changed.ToDictionary(k => k, k => after[k]) });
        await SaveAsync(ct);
        return ToDto(schedule, asset, site, template.Name, latest, now);
    }

    /// <summary>Idempotent: deactivating an inactive schedule is a no-op and leaves no second audit event.</summary>
    public async Task DeactivateAsync(Guid id, Guid actor, CancellationToken ct)
    {
        var schedule = await _db.Schedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new DomainException("schedule.not_found", "Schedule not found.");
        if (!schedule.IsActive) return;
        schedule.Deactivate();
        _audit.Record(schedule.TenantId, "maintenance_schedule", schedule.Id, "deactivated", actor);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>One rule for every machine in a category. A dry run reports what a commit would do and writes nothing.</summary>
    public async Task<BulkScheduleResultDto> BulkAsync(BulkScheduleRequestDto dto, Guid tenantId, Guid actor, CancellationToken ct)
    {
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == dto.CategoryId, ct) ?? throw new DomainException("category.not_found", "Category not found.");
        if (dto.SiteId is { } sid && !await _db.Sites.AnyAsync(s => s.Id == sid, ct)) throw new DomainException("site.not_found", "Site not found.");
        var trigger = MaintenanceSchedule.ParseTrigger(dto.Trigger);
        var name = MaintenanceSchedule.Validate(dto.Name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays);
        var template = await EnsureTemplateAsync(dto.TemplateId, category.Id, ct);

        var assetsQ = _db.Assets.Where(a => a.CategoryId == category.Id && a.Status != AssetStatus.Retired);
        if (dto.SiteId is { } site) assetsQ = assetsQ.Where(a => a.SiteId == site);
        var assets = await assetsQ.OrderBy(a => a.Name).Take(BulkLimit + 1).ToListAsync(ct);
        Guard.True(assets.Count <= BulkLimit, "validation.required", $"More than {BulkLimit:N0} assets match; narrow the request by site.");

        var ids = assets.Select(a => a.Id).ToList();
        var sites = await _db.Sites.ToDictionaryAsync(s => s.Id, ct);
        var meters = await _compliance.LatestMetersAsync(ids, ct);
        var covered = (await _db.Schedules.Where(s => s.IsActive && s.TemplateId == template.Id && ids.Contains(s.AssetId)).Select(s => s.AssetId).ToListAsync(ct)).ToHashSet();
        var now = _clock.UtcNow;

        var items = new List<BulkScheduleItemDto>(); var toAdd = new List<MaintenanceSchedule>();
        foreach (var asset in assets)
        {
            if (covered.Contains(asset.Id)) { items.Add(new(asset.Id, asset.Name, "exists", "An active schedule on this template already exists.")); continue; }
            var meter = meters.GetValueOrDefault(asset.Id);
            if (MaintenanceSchedule.UsesMeter(trigger) && meter is null) { items.Add(new(asset.Id, asset.Name, "meter_required", "No meter reading yet, so counting cannot start. Record a reading first.")); continue; }
            var completedAt = ScheduleBaseline.Resolve(dto.LastCompletedOn, now, sites[asset.SiteId].TimeZone);
            var schedule = MaintenanceSchedule.Create(tenantId, asset.Id, template.Id, name, trigger, dto.IntervalDays, category.MeterType, dto.MeterInterval, dto.LeadTimeDays);
            var rate = MaintenanceSchedule.UsesMeter(trigger) ? await _compliance.UsageRateAsync(asset.Id, null, ct) : null;
            schedule.Baseline(completedAt, meter, rate);
            toAdd.Add(schedule);
            items.Add(new(asset.Id, asset.Name, "created", null));
        }

        var skipped = items.Count - toAdd.Count;
        if (!dto.DryRun && toAdd.Count > 0)
        {
            _db.Schedules.AddRange(toAdd);
            foreach (var s in toAdd) _audit.Record(tenantId, "maintenance_schedule", s.Id, "created", actor, Snapshot(s));
            _audit.Record(tenantId, "maintenance_schedule", Guid.Empty, "bulk_applied", actor, new { categoryId = category.Id, siteId = dto.SiteId, templateId = template.Id, created = toAdd.Count, skipped });
            try { await _db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (IsDuplicate(e))
            { throw new DomainException("schedule.duplicate", "Another schedule on this template was created while this ran. Nothing was saved; run the dry run again."); }
        }
        return new BulkScheduleResultDto(toAdd.Count, skipped, items, dto.DryRun);
    }

    // ---- helpers ----

    private async Task<(Asset Asset, Site Site, AssetCategory Category)> LoadAssetAsync(Guid assetId, CancellationToken ct)
    {
        var asset = await _db.Assets.FirstOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new DomainException("asset.not_found", "Asset not found.");
        Guard.True(asset.Status != AssetStatus.Retired, "asset.retired", "A retired asset cannot be scheduled.");
        var site = await _db.Sites.FirstAsync(s => s.Id == asset.SiteId, ct);
        var category = await _db.Categories.FirstAsync(c => c.Id == asset.CategoryId, ct);
        return (asset, site, category);
    }

    private async Task<ChecklistTemplate> EnsureTemplateAsync(Guid templateId, Guid categoryId, CancellationToken ct)
    {
        var template = await _db.Templates.FirstOrDefaultAsync(t => t.Id == templateId, ct) ?? throw new DomainException("template.not_found", "Template not found.");
        var published = await _db.TemplateVersions.AnyAsync(v => v.TemplateId == templateId && v.PublishedAt != null, ct);
        ScheduleTemplateRule.EnsureEligible(template, categoryId, published);
        return template;
    }

    /// <summary>The same templates <see cref="ScheduleTemplateRule"/> accepts: active, inspection, this category, with a published version.</summary>
    private async Task<IReadOnlyList<ScheduleTemplateOptionDto>> EligibleTemplatesAsync(Guid categoryId, CancellationToken ct)
    {
        var templates = await _db.Templates.Where(t => t.CategoryId == categoryId && t.IsActive && t.Purpose == TemplatePurpose.Inspection).OrderBy(t => t.Name).ToListAsync(ct);
        var ids = templates.Select(t => t.Id).ToList();
        var published = await _db.TemplateVersions.Where(v => ids.Contains(v.TemplateId) && v.PublishedAt != null)
            .GroupBy(v => v.TemplateId).Select(g => new { TemplateId = g.Key, Version = g.Max(v => v.Version) }).ToDictionaryAsync(x => x.TemplateId, x => x.Version, ct);
        return templates.Where(t => published.ContainsKey(t.Id)).Select(t => new ScheduleTemplateOptionDto(t.Id, t.Name, published[t.Id])).ToList();
    }

    private Task<bool> HasActiveAsync(Guid assetId, Guid templateId, Guid? exceptId, CancellationToken ct)
        => _db.Schedules.AnyAsync(s => s.IsActive && s.AssetId == assetId && s.TemplateId == templateId && s.Id != exceptId, ct);

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (IsDuplicate(e)) { throw Duplicate(); }   // lost a race to another request
    }

    private static DomainException Duplicate() => new("schedule.duplicate", "This machine already has an active schedule on that template. Edit it instead.");
    private static bool IsDuplicate(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ActiveUniqueIndex };

    private static Dictionary<string, object?> Snapshot(MaintenanceSchedule s) => new()
    {
        ["assetId"] = s.AssetId, ["templateId"] = s.TemplateId, ["name"] = s.Name, ["trigger"] = s.Trigger.ToString(), ["intervalDays"] = s.IntervalDays,
        ["meterType"] = s.MeterType.ToString(), ["meterInterval"] = s.MeterInterval, ["leadTimeDays"] = s.LeadTimeDays,
        ["lastCompletedAt"] = s.LastCompletedAt, ["lastCompletedMeter"] = s.LastCompletedMeter, ["nextDueAt"] = s.NextDueAt, ["nextDueMeter"] = s.NextDueMeter,
    };

    private static ScheduleDto ToDto(MaintenanceSchedule s, Asset asset, Site site, string templateName, decimal? latestMeter, DateTimeOffset now)
        => new(s.Id, s.AssetId, asset.Name, site.Name, s.TemplateId, templateName, s.Name, s.Trigger.ToString(), s.IntervalDays, s.MeterType.ToString(), s.MeterInterval, s.LeadTimeDays,
            s.LastCompletedAt, s.LastCompletedMeter, s.NextDueAt, s.NextDueMeter, s.IsActive,
            ComplianceService.ToDto(ComplianceCalculator.Compute(new(new[] { s }, latestMeter, now, site.TimeZone))));
}
