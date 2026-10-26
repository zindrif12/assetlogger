using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Templates;

namespace AssetLogger.Domain.Scheduling;

public enum TriggerType { Time, Meter, WhicheverFirst }
public enum ComplianceStatus { Unscheduled, Compliant, DueSoon, Overdue }

public sealed class MaintenanceSchedule : TenantEntity
{
    public Guid AssetId { get; private set; }
    public Guid TemplateId { get; private set; }
    public string Name { get; private set; } = "";
    public TriggerType Trigger { get; private set; }
    public int? IntervalDays { get; private set; }
    public MeterType MeterType { get; private set; } = MeterType.None;
    public decimal? MeterInterval { get; private set; }
    public int LeadTimeDays { get; private set; } = 7;
    public DateTimeOffset? LastCompletedAt { get; private set; }
    public decimal? LastCompletedMeter { get; private set; }
    public DateTimeOffset? NextDueAt { get; private set; }
    public decimal? NextDueMeter { get; private set; }
    public bool IsActive { get; private set; } = true;

    public const int MaxIntervalDays = 3650;          // ten years, the same horizon UsageProjector gives up at
    public const decimal MaxMeterInterval = 10_000_000m;
    public const decimal MaxMeter = 1_000_000_000m;   // far inside numeric(18,2); stops a typo from overflowing the column
    public const int MaxNameLength = 160;             // maintenance_schedule.name is varchar(160)

    private MaintenanceSchedule() { }

    public static bool UsesTime(TriggerType trigger) => trigger is TriggerType.Time or TriggerType.WhicheverFirst;
    public static bool UsesMeter(TriggerType trigger) => trigger is TriggerType.Meter or TriggerType.WhicheverFirst;

    /// <summary>Reads a trigger name from the API ("Time", "Meter", "WhicheverFirst"; case-insensitive). Numbers are not names.</summary>
    public static TriggerType ParseTrigger(string? value)
    {
        var name = Enum.GetNames<TriggerType>().FirstOrDefault(n => n.Equals(value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is null ? throw new DomainException("schedule.trigger", "Trigger must be Time, Meter or WhicheverFirst.") : Enum.Parse<TriggerType>(name);
    }

    /// <summary>The rules every schedule obeys, whether it is being created or edited. Returns the trimmed name.</summary>
    public static string Validate(string? name, TriggerType trigger, int? intervalDays, MeterType meterType, decimal? meterInterval, int leadTimeDays)
    {
        var trimmed = Guard.NotBlank(name, "Schedule name");
        Guard.True(trimmed.Length <= MaxNameLength, "validation.too_long", $"Schedule name can be at most {MaxNameLength} characters.");
        if (UsesTime(trigger)) Guard.True(intervalDays is > 0 and <= MaxIntervalDays, "schedule.interval_days", $"A time-based schedule needs an interval of 1–{MaxIntervalDays} days.");
        if (UsesMeter(trigger))
        {
            Guard.True(meterType != MeterType.None, "schedule.meter_type", "A meter-based schedule needs a meter type; this category has no meter.");
            Guard.True(meterInterval is > 0 and <= MaxMeterInterval, "schedule.meter_interval", $"A meter-based schedule needs a meter interval above 0 and at most {MaxMeterInterval:N0}.");
        }
        Guard.True(leadTimeDays is >= 0 and <= 90, "schedule.lead_time", "Lead time must be 0–90 days.");
        return trimmed;
    }

    public static MaintenanceSchedule Create(Guid tenantId, Guid assetId, Guid templateId, string name, TriggerType trigger,
        int? intervalDays = null, MeterType meterType = MeterType.None, decimal? meterInterval = null, int leadTimeDays = 7)
    {
        var trimmed = Validate(name, trigger, intervalDays, meterType, meterInterval, leadTimeDays);
        var s = new MaintenanceSchedule { Id = Uuid7.New(), TenantId = tenantId, AssetId = assetId };
        s.Apply(templateId, trimmed, trigger, intervalDays, meterType, meterInterval, leadTimeDays);
        return s;
    }

    // Fields the trigger does not use are dropped, so a Time schedule never carries a stale meter interval after an edit.
    private void Apply(Guid templateId, string name, TriggerType trigger, int? intervalDays, MeterType meterType, decimal? meterInterval, int leadTimeDays)
    {
        TemplateId = templateId; Name = name; Trigger = trigger; LeadTimeDays = leadTimeDays;
        IntervalDays = UsesTime(trigger) ? intervalDays : null;
        MeterInterval = UsesMeter(trigger) ? meterInterval : null;
        MeterType = UsesMeter(trigger) ? meterType : MeterType.None;
    }

    /// <summary>Establish the first due point from a known baseline (install/last service date and meter). The rate, when known, gives a meter schedule a projected date from day one.</summary>
    public void Baseline(DateTimeOffset completedAt, decimal? meterAtCompletion, decimal? usageRatePerDay = null)
    {
        if (meterAtCompletion is { } m) EnsureMeterInRange(m);
        Advance(completedAt, meterAtCompletion, usageRatePerDay);
    }

    /// <summary>
    /// Edit the schedule's configuration (not its asset: a schedule belongs to one machine) and recompute the next due point from the
    /// given baseline with the current usage rate. Same guards as <see cref="Create"/>; nothing changes if one of them fails.
    /// </summary>
    public void Reconfigure(Guid templateId, string name, TriggerType trigger, int? intervalDays, MeterType meterType, decimal? meterInterval, int leadTimeDays,
        DateTimeOffset completedAt, decimal? meterAtCompletion, decimal? usageRatePerDay)
    {
        Guard.True(IsActive, "schedule.inactive", "A deactivated schedule cannot be edited. Create a new one.");
        var trimmed = Validate(name, trigger, intervalDays, meterType, meterInterval, leadTimeDays);
        if (UsesMeter(trigger)) Guard.True(meterAtCompletion.HasValue, "schedule.meter_required", "A meter-based schedule needs a meter reading at completion.");
        if (meterAtCompletion is { } m) EnsureMeterInRange(m);
        Apply(templateId, trimmed, trigger, intervalDays, meterType, meterInterval, leadTimeDays);
        Advance(completedAt, meterAtCompletion, usageRatePerDay);
    }

    public static void EnsureMeterInRange(decimal meter) => Guard.True(meter is >= 0 and <= MaxMeter, "schedule.meter_baseline", $"The meter reading must be between 0 and {MaxMeter:N0}.");

    /// <summary>
    /// Called when a service log closes this schedule's work. Time trigger advances from the completion date;
    /// meter trigger advances from the meter at completion; WhicheverFirst sets both and the calculator picks the earlier.
    /// </summary>
    public void Advance(DateTimeOffset completedAt, decimal? meterAtCompletion, decimal? usageRatePerDay)
    {
        LastCompletedAt = completedAt; LastCompletedMeter = meterAtCompletion;
        NextDueAt = null; NextDueMeter = null;
        if (UsesTime(Trigger)) NextDueAt = completedAt.AddDays(IntervalDays!.Value);
        if (UsesMeter(Trigger))
        {
            Guard.True(meterAtCompletion.HasValue, "schedule.meter_required", "A meter-based schedule needs a meter reading at completion.");
            NextDueMeter = meterAtCompletion!.Value + MeterInterval!.Value;
            var projected = UsageProjector.ProjectDate(completedAt, meterAtCompletion.Value, NextDueMeter.Value, usageRatePerDay);
            if (projected.HasValue && (NextDueAt is null || projected < NextDueAt)) NextDueAt = projected;
        }
    }

    public void Deactivate() => IsActive = false;
}

/// <summary>Which checklist template a schedule may use: the one a technician is actually offered on the scan page for that category.</summary>
public static class ScheduleTemplateRule
{
    public static void EnsureEligible(ChecklistTemplate template, Guid assetCategoryId, bool hasPublishedVersion)
    {
        Guard.True(template.IsActive && template.Purpose == TemplatePurpose.Inspection && template.CategoryId == assetCategoryId, "schedule.template_mismatch",
            "A schedule needs an active inspection template for the asset's category; a schedule on any other template can never be closed.");
        Guard.True(hasPublishedVersion, "schedule.template_unpublished", "Publish the template first: technicians can only capture against a published version.");
    }
}

/// <summary>"Counting starts from" is a calendar date at the site, stored as the UTC instant that day begins there.</summary>
public static class ScheduleBaseline
{
    public static DateOnly Today(DateTimeOffset nowUtc, TimeZoneInfo siteZone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, siteZone).DateTime);

    public static DateTimeOffset StartOfDayUtc(DateOnly day, TimeZoneInfo siteZone)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        while (siteZone.IsInvalidTime(local)) local = local.AddMinutes(30);   // midnight skipped by a clock change: the day starts when the clock resumes
        var offset = siteZone.IsAmbiguousTime(local) ? siteZone.GetAmbiguousTimeOffsets(local).Max() : siteZone.GetUtcOffset(local);   // midnight repeated: the first one
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    /// <summary>The baseline instant for a chosen date, today at the site when none is given. A date after today at the site is refused.</summary>
    public static DateTimeOffset Resolve(DateOnly? lastCompletedOn, DateTimeOffset nowUtc, TimeZoneInfo siteZone)
    {
        var today = Today(nowUtc, siteZone);
        var day = lastCompletedOn ?? today;
        Guard.True(day <= today, "schedule.baseline_future", "Counting cannot start in the future.");
        return StartOfDayUtc(day, siteZone);
    }
}

/// <summary>Turns a meter target into a calendar date from the observed accumulation rate. Linear on purpose: honest, not clever.</summary>
public static class UsageProjector
{
    public static decimal? RatePerDay(IReadOnlyList<(DateTimeOffset at, decimal value)> readings)
    {
        var ordered = readings.OrderBy(r => r.at).ToList();
        if (ordered.Count < 2) return null;
        var first = ordered[0]; var last = ordered[^1];
        var days = (decimal)(last.at - first.at).TotalDays;
        if (days <= 0) return null;
        var delta = last.value - first.value;
        return delta <= 0 ? null : delta / days;
    }

    public static DateTimeOffset? ProjectDate(DateTimeOffset from, decimal currentMeter, decimal targetMeter, decimal? ratePerDay)
    {
        if (ratePerDay is null or <= 0) return null;
        var days = (double)((targetMeter - currentMeter) / ratePerDay.Value);
        if (days < 0) days = 0;
        if (days > 3650) return null; // beyond a decade: meaningless projection
        return from.AddDays(days);
    }
}

/// <summary>
/// Compliance status is COMPUTED at read time from schedules, the latest meter and the site's local date. Never stored (AD-07).
/// </summary>
public static class ComplianceCalculator
{
    public sealed record Input(IReadOnlyList<MaintenanceSchedule> Schedules, decimal? LatestMeter, DateTimeOffset NowUtc, TimeZoneInfo SiteZone);
    public sealed record Result(ComplianceStatus Status, MaintenanceSchedule? Driver, int? DaysUntilDue);

    public static Result Compute(Input input)
    {
        var active = input.Schedules.Where(s => s.IsActive).ToList();
        if (active.Count == 0) return new(ComplianceStatus.Unscheduled, null, null);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(input.NowUtc, input.SiteZone).DateTime);
        ComplianceStatus worst = ComplianceStatus.Compliant; MaintenanceSchedule? driver = null; int? days = null;

        foreach (var s in active)
        {
            ComplianceStatus st = ComplianceStatus.Compliant; int? d = null;
            if (s.NextDueAt is null && s.NextDueMeter is null) { st = ComplianceStatus.Unscheduled; }
            else
            {
                if (s.NextDueAt is { } due)
                {
                    var dueLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(due, input.SiteZone).DateTime);
                    d = dueLocal.DayNumber - today.DayNumber;
                    st = d < 0 ? ComplianceStatus.Overdue : d <= s.LeadTimeDays ? ComplianceStatus.DueSoon : ComplianceStatus.Compliant;
                }
                if (s.NextDueMeter is { } dueMeter && input.LatestMeter is { } meter)
                {
                    var byMeter = meter >= dueMeter ? ComplianceStatus.Overdue
                        : (dueMeter - meter) <= (s.MeterInterval ?? 0) * 0.1m ? ComplianceStatus.DueSoon : ComplianceStatus.Compliant;
                    if (byMeter > st) st = byMeter;
                }
            }
            if (st > worst || (st == worst && driver is null)) { worst = st; driver = s; days = d; }
        }
        return new(worst, driver, days);
    }
}
