using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Common;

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

    private MaintenanceSchedule() { }

    public static MaintenanceSchedule Create(Guid tenantId, Guid assetId, Guid templateId, string name, TriggerType trigger,
        int? intervalDays = null, MeterType meterType = MeterType.None, decimal? meterInterval = null, int leadTimeDays = 7)
    {
        if (trigger is TriggerType.Time or TriggerType.WhicheverFirst) Guard.True(intervalDays is > 0, "schedule.interval_days", "A time-based schedule needs an interval in days.");
        if (trigger is TriggerType.Meter or TriggerType.WhicheverFirst) { Guard.True(meterInterval is > 0, "schedule.meter_interval", "A meter-based schedule needs a meter interval."); Guard.True(meterType != MeterType.None, "schedule.meter_type", "A meter-based schedule needs a meter type."); }
        Guard.True(leadTimeDays is >= 0 and <= 90, "schedule.lead_time", "Lead time must be 0–90 days.");
        return new MaintenanceSchedule { Id = Uuid7.New(), TenantId = tenantId, AssetId = assetId, TemplateId = templateId, Name = Guard.NotBlank(name, "Schedule name"),
            Trigger = trigger, IntervalDays = intervalDays, MeterType = meterType, MeterInterval = meterInterval, LeadTimeDays = leadTimeDays };
    }

    /// <summary>Establish the first due point from a known baseline (install/last service date and meter).</summary>
    public void Baseline(DateTimeOffset completedAt, decimal? meterAtCompletion) => Advance(completedAt, meterAtCompletion, null);

    /// <summary>
    /// Called when a service log closes this schedule's work. Time trigger advances from the completion date;
    /// meter trigger advances from the meter at completion; WhicheverFirst sets both and the calculator picks the earlier.
    /// </summary>
    public void Advance(DateTimeOffset completedAt, decimal? meterAtCompletion, decimal? usageRatePerDay)
    {
        LastCompletedAt = completedAt; LastCompletedMeter = meterAtCompletion;
        NextDueAt = null; NextDueMeter = null;
        if (Trigger is TriggerType.Time or TriggerType.WhicheverFirst) NextDueAt = completedAt.AddDays(IntervalDays!.Value);
        if (Trigger is TriggerType.Meter or TriggerType.WhicheverFirst)
        {
            Guard.True(meterAtCompletion.HasValue, "schedule.meter_required", "A meter-based schedule needs a meter reading at completion.");
            NextDueMeter = meterAtCompletion!.Value + MeterInterval!.Value;
            var projected = UsageProjector.ProjectDate(completedAt, meterAtCompletion.Value, NextDueMeter.Value, usageRatePerDay);
            if (projected.HasValue && (NextDueAt is null || projected < NextDueAt)) NextDueAt = projected;
        }
    }

    public void Deactivate() => IsActive = false;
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
    public sealed record Input(IReadOnlyList<MaintenanceSchedule> Schedules, decimal? LatestMeter, DateTimeOffset NowUtc, TimeZoneInfo SiteZone, int DueSoonWindowDays = 7);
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
                    st = d < 0 ? ComplianceStatus.Overdue : d <= input.DueSoonWindowDays ? ComplianceStatus.DueSoon : ComplianceStatus.Compliant;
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
