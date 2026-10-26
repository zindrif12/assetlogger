using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Captures;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Scheduling;
using AssetLogger.Domain.Templates;
using AssetLogger.Domain.Tenancy;
using Xunit;

namespace AssetLogger.Domain.Tests;

sealed class FixedClock : IClock { public DateTimeOffset UtcNow { get; set; } = new(2026, 9, 26, 10, 0, 0, TimeSpan.Zero); }

static class Fx
{
    public static readonly Guid Tenant = Guid.NewGuid();
    public static readonly Guid Tech = Guid.NewGuid();
    public static (Asset asset, ChecklistTemplateVersion version, ChecklistItem oil, ChecklistItem temp, ChecklistItem belt) Generator(FixedClock clock)
    {
        var cat = AssetCategory.Create(Tenant, "Generator", MeterType.Hours);
        var asset = Asset.Register(Tenant, Guid.NewGuid(), cat.Id, "Generator 2").WithDates(new DateOnly(2019, 6, 1), new DateOnly(2024, 5, 31));
        var tmpl = ChecklistTemplate.Create(Tenant, "500-h service", cat.Id);
        var v = ChecklistTemplateVersion.Draft(Tenant, tmpl.Id, 1);
        var oil = v.AddItem("Oil level within marks?", ResponseType.Bool, mandatory: true);
        var temp = v.AddItem("Coolant temperature (°C)", ResponseType.Numeric, mandatory: true, min: 60, max: 95);
        var belt = v.AddItem("Photograph belt condition", ResponseType.Photo, mandatory: true);
        v.Publish(clock);
        return (asset, v, oil, temp, belt);
    }
    public static CaptureRequest Request(Asset a, ChecklistTemplateVersion v, ChecklistItem oil, ChecklistItem temp, ChecklistItem belt, decimal meter, decimal tempVal = 82, bool includePhoto = true, Guid? submission = null)
        => new(a.Id, Tech, v.Id, submission ?? Guid.NewGuid(), new DateTimeOffset(2026, 9, 26, 9, 55, 0, TimeSpan.Zero),
            new[] { new ResponseInput(oil.Id, true, null, null), new ResponseInput(temp.Id, null, tempVal, null) },
            new[] { new ReadingInput(MeterType.Hours, meter) },
            includePhoto ? new[] { new AttachmentInput(belt.Id, "image/jpeg", 342_000, new string('a', 64), new DateTimeOffset(2026, 9, 26, 9, 54, 0, TimeSpan.Zero)) } : Array.Empty<AttachmentInput>());
}

public class Uuid7Tests
{
    [Fact] public void Ids_are_time_ordered_and_version_7()
    {
        var a = Uuid7.New(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var b = Uuid7.New(new DateTimeOffset(2026, 1, 1, 0, 0, 1, TimeSpan.Zero));
        Assert.True(string.CompareOrdinal(a.ToString(), b.ToString()) < 0);
        Assert.Equal('7', a.ToString()[14]);
    }
}

public class TokenTests
{
    [Fact] public void Tokens_are_22_chars_base62_and_unique()
    {
        var set = new HashSet<string>();
        for (int i = 0; i < 2000; i++) { var t = TokenGenerator.NewToken(); Assert.Equal(22, t.Length); Assert.Matches("^[0-9A-Za-z]+$", t); Assert.True(set.Add(t)); }
    }
    [Fact] public void Short_codes_avoid_ambiguous_characters()
    {
        for (int i = 0; i < 200; i++) Assert.DoesNotMatch("[01IO]", TokenGenerator.NewShortCode().Replace("-", ""));
    }
}

public class QrTagTests
{
    [Fact] public void Pool_tag_binds_once_and_cannot_rebind()
    {
        var clock = new FixedClock(); var tag = QrTag.Issue(Fx.Tenant, clock);
        Assert.False(tag.IsBound); tag.Bind(Guid.NewGuid()); Assert.True(tag.IsBound);
        var ex = Assert.Throws<DomainException>(() => tag.Bind(Guid.NewGuid())); Assert.Equal("tag.already_bound", ex.Code);
    }
    [Fact] public void Revoked_tag_cannot_bind_or_revoke_twice()
    {
        var clock = new FixedClock(); var tag = QrTag.Issue(Fx.Tenant, clock); tag.Revoke(clock);
        Assert.Equal("tag.revoked", Assert.Throws<DomainException>(() => tag.Bind(Guid.NewGuid())).Code);
        Assert.Equal("tag.revoked", Assert.Throws<DomainException>(() => tag.Revoke(clock)).Code);
    }
}

public class TemplateVersionTests
{
    [Fact] public void Published_version_is_immutable_and_next_draft_copies_items()
    {
        var clock = new FixedClock(); var (_, v, _, _, _) = Fx.Generator(clock);
        Assert.Equal("template.published", Assert.Throws<DomainException>(() => v.AddItem("x", ResponseType.Text)).Code);
        var next = v.NextDraft(); Assert.Equal(2, next.Version); Assert.Equal(3, next.Items.Count); Assert.False(next.IsPublished);
        next.AddItem("Air filter", ResponseType.Choice, choices: new[] { "OK", "Cleaned", "Replaced" }); Assert.Equal(4, next.Items.Count);
    }
    [Fact] public void Cannot_publish_empty_or_capture_against_unpublished()
    {
        var clock = new FixedClock(); var v = ChecklistTemplateVersion.Draft(Fx.Tenant, Guid.NewGuid(), 1);
        Assert.Equal("template.empty", Assert.Throws<DomainException>(() => v.Publish(clock)).Code);
        Assert.Equal("template.unpublished", Assert.Throws<DomainException>(() => v.MarkCaptured()).Code);
    }
    [Fact] public void Frozen_after_first_capture()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 13102), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Empty(problems); Assert.NotNull(log); Assert.True(v.IsFrozen);
    }
}

public class MeterValidatorTests
{
    [Fact] public void First_reading_accepted() => Assert.Equal(ReadingVerdict.Accepted, MeterReadingValidator.Check(100, null, 600).Verdict);
    [Fact] public void Lower_reading_rejected()
    {
        var r = MeterReadingValidator.Check(12500, 12847, 600); Assert.Equal(ReadingVerdict.Rejected, r.Verdict); Assert.Equal("reading.decreasing", r.Code);
    }
    [Fact] public void Big_jump_accepted_with_warning() => Assert.Equal(ReadingVerdict.AcceptedWithWarning, MeterReadingValidator.Check(13600, 12847, 600).Verdict);
    [Fact] public void Reset_changes_the_baseline()
    {
        var reset = MeterReset.Record(Fx.Tenant, Guid.NewGuid(), MeterType.Hours, 12847, 0, new FixedClock(), Fx.Tech);
        Assert.Equal(ReadingVerdict.Accepted, MeterReadingValidator.Check(120, 12847, 600, reset).Verdict);
    }
    [Fact] public void Negative_rejected() => Assert.Equal("reading.negative", MeterReadingValidator.Check(-1, null, 600).Code);

    [Fact] public void Registration_baseline_takes_the_category_meter_and_no_service_log()
    {
        var clock = new FixedClock(); var cat = AssetCategory.Create(Fx.Tenant, "Vehicle", MeterType.Kilometres);
        var asset = Asset.Register(Fx.Tenant, Guid.NewGuid(), cat.Id, "Van");
        var r = MeterReading.Initial(asset, cat, 148_200, Fx.Tech, clock);
        Assert.Equal((asset.Id, asset.TenantId, MeterType.Kilometres, 148_200m, clock.UtcNow, Fx.Tech), (r.AssetId, r.TenantId, r.MeterType, r.Value, r.ReadAt, r.RecordedByUserId));
        Assert.Null(r.ServiceLogId); Assert.False(r.Warning);
    }
    [Fact] public void Registration_baseline_rejects_negative_no_meter_and_wrong_category()
    {
        var clock = new FixedClock(); var gen = AssetCategory.Create(Fx.Tenant, "Generator", MeterType.Hours); var fire = AssetCategory.Create(Fx.Tenant, "Fire equipment", MeterType.None);
        var asset = Asset.Register(Fx.Tenant, Guid.NewGuid(), gen.Id, "Generator 3"); var ext = Asset.Register(Fx.Tenant, Guid.NewGuid(), fire.Id, "Extinguisher");
        Assert.Equal("reading.negative", Assert.Throws<DomainException>(() => MeterReading.Initial(asset, gen, -1, Fx.Tech, clock)).Code);
        Assert.Equal("reading.no_meter", Assert.Throws<DomainException>(() => MeterReading.Initial(ext, fire, 10, Fx.Tech, clock)).Code);
        Assert.Equal("reading.category_mismatch", Assert.Throws<DomainException>(() => MeterReading.Initial(asset, fire, 10, Fx.Tech, clock)).Code);
    }
}

public class CaptureFactoryTests
{
    [Fact] public void Valid_capture_builds_log_with_responses_readings_attachments_and_three_timestamps()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 13102), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Empty(problems); Assert.NotNull(log);
        Assert.Equal(2, log!.Responses.Count); Assert.Single(log.Readings); Assert.Single(log.Attachments);
        Assert.Equal(clock.UtcNow, log.RecordedAt); Assert.True(log.CapturedAt < log.RecordedAt); Assert.NotNull(log.SyncedAt);
        Assert.False(log.IsComplete); log.Attachments[0].MarkReceived(new string('A', 64)); Assert.True(log.IsComplete);
        Assert.StartsWith($"t/{Fx.Tenant:N}/logs/", log.Attachments[0].BlobKey);
    }
    [Fact] public void Missing_mandatory_photo_is_a_problem_not_an_exception()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 13102, includePhoto: false), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Null(log); Assert.Contains(problems, p => p.Code == "capture.mandatory" && p.ItemId == belt.Id);
    }
    [Fact] public void Out_of_tolerance_is_flagged_not_blocked()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 13102, tempVal: 97), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Empty(problems); Assert.True(log!.Responses.Single(r => r.ChecklistItemId == temp.Id).OutOfTolerance);
    }
    [Fact] public void Decreasing_meter_blocks_the_capture()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 12500), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Null(log); Assert.Contains(problems, p => p.Code == "reading.decreasing");
    }
    [Fact] public void Retired_asset_cannot_be_captured()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock); a.Retire(clock, "scrapped", 13000);
        var (log, problems) = CaptureFactory.Build(Fx.Request(a, v, oil, temp, belt, 13102), Fx.Tenant, v, a, 12847, null, 600, clock);
        Assert.Null(log); Assert.Contains(problems, p => p.Code == "asset.retired");
    }
    [Fact] public void Device_clock_in_the_future_is_rejected()
    {
        var clock = new FixedClock(); var (a, v, oil, temp, belt) = Fx.Generator(clock);
        var req = Fx.Request(a, v, oil, temp, belt, 13102) with { CapturedAt = clock.UtcNow.AddHours(2) };
        Assert.Equal("capture.future_clock", Assert.Throws<DomainException>(() => CaptureFactory.Build(req, Fx.Tenant, v, a, 12847, null, 600, clock)).Code);
    }
}

public class ScheduleTests
{
    static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");

    [Fact] public void Time_schedule_advances_from_completion_date()
    {
        var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Quarterly", TriggerType.Time, intervalDays: 90);
        s.Advance(new DateTimeOffset(2026, 9, 26, 0, 0, 0, TimeSpan.Zero), null, null);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero), s.NextDueAt);
    }
    [Fact] public void Meter_schedule_projects_a_date_from_usage_rate()
    {
        var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "500-h", TriggerType.Meter, meterType: MeterType.Hours, meterInterval: 500);
        var done = new DateTimeOffset(2026, 9, 26, 0, 0, 0, TimeSpan.Zero);
        s.Advance(done, 13102, usageRatePerDay: 13.7m);          // ≈ 96 h/week
        Assert.Equal(13602, s.NextDueMeter);
        Assert.NotNull(s.NextDueAt); Assert.InRange((s.NextDueAt!.Value - done).TotalDays, 36, 37);
    }
    [Fact] public void Whichever_first_picks_the_earlier()
    {
        var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Service", TriggerType.WhicheverFirst, intervalDays: 180, meterType: MeterType.Hours, meterInterval: 500);
        var done = new DateTimeOffset(2026, 9, 26, 0, 0, 0, TimeSpan.Zero);
        s.Advance(done, 13102, 13.7m); Assert.True(s.NextDueAt < done.AddDays(180));
        s.Advance(done, 13102, 1m);    Assert.Equal(done.AddDays(180), s.NextDueAt); // slow usage → time wins
    }
    [Fact] public void Meter_schedule_requires_meter_at_completion()
    {
        var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "500-h", TriggerType.Meter, meterType: MeterType.Hours, meterInterval: 500);
        Assert.Equal("schedule.meter_required", Assert.Throws<DomainException>(() => s.Advance(DateTimeOffset.UtcNow, null, null)).Code);
    }
    [Fact] public void Usage_rate_from_readings()
    {
        var r = UsageProjector.RatePerDay(new[] { (new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), 12000m), (new DateTimeOffset(2026, 8, 31, 0, 0, 0, TimeSpan.Zero), 12300m) });
        Assert.Equal(10m, r);
        Assert.Null(UsageProjector.RatePerDay(new[] { (DateTimeOffset.UtcNow, 5m) }));
    }
    [Fact] public void Compliance_evaluated_in_site_local_date_not_utc()
    {
        var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Daily", TriggerType.Time, intervalDays: 1);
        // Due at 2026-09-26 21:00 UTC == 2026-09-27 02:30 Colombo. At 2026-09-26 22:00 UTC it is 03:30 on the 27th in Colombo → due today (DueSoon), not overdue.
        s.Advance(new DateTimeOffset(2026, 9, 25, 21, 0, 0, TimeSpan.Zero), null, null);
        var r = ComplianceCalculator.Compute(new(new[] { s }, null, new DateTimeOffset(2026, 9, 26, 22, 0, 0, TimeSpan.Zero), Colombo));
        Assert.Equal(ComplianceStatus.DueSoon, r.Status); Assert.Equal(0, r.DaysUntilDue);
        var r2 = ComplianceCalculator.Compute(new(new[] { s }, null, new DateTimeOffset(2026, 9, 28, 22, 0, 0, TimeSpan.Zero), Colombo));
        Assert.Equal(ComplianceStatus.Overdue, r2.Status);
    }
    [Fact] public void Compliance_is_worst_of_schedules_and_meter_can_drive_overdue()
    {
        var t = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Annual", TriggerType.Time, intervalDays: 365);
        t.Advance(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), null, null);
        var m = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "500-h", TriggerType.Meter, meterType: MeterType.Hours, meterInterval: 500);
        m.Advance(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), 12000, null);
        var now = new DateTimeOffset(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(ComplianceStatus.Compliant, ComplianceCalculator.Compute(new(new[] { t, m }, 12100, now, Colombo)).Status);
        Assert.Equal(ComplianceStatus.DueSoon,   ComplianceCalculator.Compute(new(new[] { t, m }, 12470, now, Colombo)).Status);
        Assert.Equal(ComplianceStatus.Overdue,   ComplianceCalculator.Compute(new(new[] { t, m }, 12500, now, Colombo)).Status);
        Assert.Equal(ComplianceStatus.Unscheduled, ComplianceCalculator.Compute(new(Array.Empty<MaintenanceSchedule>(), null, now, Colombo)).Status);
    }
}

public class ScheduleRuleTests
{
    static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");
    static readonly TimeZoneInfo Havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");   // clocks change at midnight
    static readonly DateTimeOffset Now = new(2026, 9, 26, 10, 0, 0, TimeSpan.Zero);                // 15:30 on the 26th in Colombo

    static string Code(Action a) => Assert.Throws<DomainException>(a).Code;
    static MaintenanceSchedule Time(int days = 90) => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Quarterly", TriggerType.Time, intervalDays: days);
    static MaintenanceSchedule Meter(decimal every = 500) => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "500-h", TriggerType.Meter, meterType: MeterType.Hours, meterInterval: every);

    // ---- what makes a schedule valid ----
    [Theory]
    [InlineData("Time", TriggerType.Time)] [InlineData("meter", TriggerType.Meter)] [InlineData(" WhicheverFirst ", TriggerType.WhicheverFirst)] [InlineData("WHICHEVERFIRST", TriggerType.WhicheverFirst)]
    public void Trigger_is_read_by_name(string text, TriggerType expected) => Assert.Equal(expected, MaintenanceSchedule.ParseTrigger(text));

    [Theory] [InlineData(null)] [InlineData("")] [InlineData("1")] [InlineData("Daily")]
    public void Trigger_must_be_a_name(string? text) => Assert.Equal("schedule.trigger", Code(() => MaintenanceSchedule.ParseTrigger(text)));

    [Fact] public void Name_is_required_trimmed_and_bounded()
    {
        Assert.Equal("validation.required", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "  ", TriggerType.Time, intervalDays: 30)));
        Assert.Equal("Quarterly", MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "  Quarterly ", TriggerType.Time, intervalDays: 30).Name);
        Assert.Equal("validation.too_long", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), new string('x', 161), TriggerType.Time, intervalDays: 30)));
        Assert.Equal(160, MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), new string('x', 160), TriggerType.Time, intervalDays: 30).Name.Length);
    }

    [Theory] [InlineData(null)] [InlineData(0)] [InlineData(-5)] [InlineData(3651)]
    public void Time_trigger_needs_an_interval_in_range(int? days)
        => Assert.Equal("schedule.interval_days", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Time, intervalDays: days)));

    [Fact] public void Interval_bounds_are_inclusive()
    {
        Assert.Equal(1, Time(1).IntervalDays); Assert.Equal(3650, Time(3650).IntervalDays);
    }

    [Theory] [InlineData(null)] [InlineData(0)] [InlineData(-1)] [InlineData(10_000_001)]
    public void Meter_trigger_needs_a_meter_interval_in_range(int? interval)
        => Assert.Equal("schedule.meter_interval", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Meter, meterType: MeterType.Hours, meterInterval: (decimal?)interval)));

    [Fact] public void Meter_trigger_needs_a_category_with_a_meter()
    {
        Assert.Equal("schedule.meter_type", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Meter, meterType: MeterType.None, meterInterval: 500)));
        Assert.Equal("schedule.meter_type", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.WhicheverFirst, intervalDays: 30, meterType: MeterType.None, meterInterval: 500)));
    }

    [Fact] public void Whichever_first_needs_both_halves()
    {
        Assert.Equal("schedule.interval_days", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.WhicheverFirst, meterType: MeterType.Hours, meterInterval: 500)));
        Assert.Equal("schedule.meter_interval", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.WhicheverFirst, intervalDays: 30, meterType: MeterType.Hours)));
    }

    [Theory] [InlineData(-1)] [InlineData(91)]
    public void Lead_time_is_zero_to_ninety_days(int days)
        => Assert.Equal("schedule.lead_time", Code(() => MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Time, intervalDays: 30, leadTimeDays: days)));

    [Fact] public void Fields_the_trigger_does_not_use_are_dropped()
    {
        var t = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Time, intervalDays: 30, meterType: MeterType.Hours, meterInterval: 500);
        Assert.Null(t.MeterInterval); Assert.Equal(MeterType.None, t.MeterType);
        var m = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Meter, intervalDays: 30, meterType: MeterType.Hours, meterInterval: 500);
        Assert.Null(m.IntervalDays); Assert.Equal(MeterType.Hours, m.MeterType);
    }

    // ---- baseline ----
    [Fact] public void Baseline_sets_the_first_due_point_and_a_known_rate_projects_a_date()
    {
        var s = Meter(); var from = new DateTimeOffset(2026, 9, 25, 18, 30, 0, TimeSpan.Zero);
        s.Baseline(from, 13_000, usageRatePerDay: 10m);
        Assert.Equal(from, s.LastCompletedAt); Assert.Equal(13_000, s.LastCompletedMeter); Assert.Equal(13_500, s.NextDueMeter); Assert.Equal(from.AddDays(50), s.NextDueAt);
    }
    [Fact] public void Baseline_without_a_rate_leaves_a_meter_schedule_with_only_a_due_meter()
    {
        var s = Meter(); s.Baseline(Now, 13_000);
        Assert.Null(s.NextDueAt); Assert.Equal(13_500, s.NextDueMeter);
    }
    [Theory] [InlineData(-1)] [InlineData(1_000_000_001)]
    public void Baseline_meter_must_fit_the_column(int meter)
        => Assert.Equal("schedule.meter_baseline", Code(() => Meter().Baseline(Now, meter)));
    [Fact] public void Baseline_meter_is_needed_by_a_meter_schedule()
        => Assert.Equal("schedule.meter_required", Code(() => Meter().Baseline(Now, null)));

    // ---- editing ----
    [Fact] public void Reconfigure_recomputes_from_the_baseline_with_the_new_rule()
    {
        var s = Time(90); s.Baseline(Now, 100);
        s.Reconfigure(Guid.NewGuid(), " Monthly ", TriggerType.WhicheverFirst, 30, MeterType.Hours, 250, 14, Now, 100, 5m);
        Assert.Equal("Monthly", s.Name); Assert.Equal(TriggerType.WhicheverFirst, s.Trigger); Assert.Equal(14, s.LeadTimeDays);
        Assert.Equal(350, s.NextDueMeter); Assert.Equal(Now.AddDays(30), s.NextDueAt);   // 50 days by usage, 30 by the calendar: the earlier wins
    }
    [Fact] public void Reconfigure_to_time_drops_the_meter_half()
    {
        var s = Meter(); s.Baseline(Now, 100, 5m);
        s.Reconfigure(s.TemplateId, "x", TriggerType.Time, 60, MeterType.Hours, 500, 7, Now, 100, 5m);
        Assert.Null(s.MeterInterval); Assert.Null(s.NextDueMeter); Assert.Equal(MeterType.None, s.MeterType); Assert.Equal(Now.AddDays(60), s.NextDueAt);
    }
    [Fact] public void A_refused_edit_changes_nothing()
    {
        var s = Time(90); s.Baseline(Now, null);
        var (template, name, due) = (s.TemplateId, s.Name, s.NextDueAt);
        Assert.Equal("schedule.interval_days", Code(() => s.Reconfigure(Guid.NewGuid(), "changed", TriggerType.Time, 0, MeterType.None, null, 7, Now, null, null)));
        Assert.Equal("schedule.meter_required", Code(() => s.Reconfigure(Guid.NewGuid(), "changed", TriggerType.Meter, null, MeterType.Hours, 500, 7, Now, null, null)));
        Assert.Equal("schedule.meter_baseline", Code(() => s.Reconfigure(Guid.NewGuid(), "changed", TriggerType.Time, 30, MeterType.None, null, 7, Now, -4, null)));
        Assert.Equal((template, name, TriggerType.Time, 90, due), (s.TemplateId, s.Name, s.Trigger, s.IntervalDays, s.NextDueAt));
    }
    [Fact] public void A_deactivated_schedule_cannot_be_edited_and_deactivating_twice_is_harmless()
    {
        var s = Time(); s.Deactivate(); s.Deactivate();
        Assert.False(s.IsActive);
        Assert.Equal("schedule.inactive", Code(() => s.Reconfigure(s.TemplateId, "x", TriggerType.Time, 30, MeterType.None, null, 7, Now, null, null)));
    }

    // ---- the template must be one a technician is offered ----
    static (ChecklistTemplate t, Guid category) Offered(TemplatePurpose purpose = TemplatePurpose.Inspection) { var c = Guid.NewGuid(); return (ChecklistTemplate.Create(Fx.Tenant, "Pump check", c, purpose), c); }

    [Fact] public void An_active_published_inspection_template_of_the_category_is_eligible()
    { var (t, c) = Offered(); ScheduleTemplateRule.EnsureEligible(t, c, hasPublishedVersion: true); }
    [Fact] public void Another_categorys_template_is_refused()
    { var (t, _) = Offered(); Assert.Equal("schedule.template_mismatch", Code(() => ScheduleTemplateRule.EnsureEligible(t, Guid.NewGuid(), true))); }
    [Fact] public void A_template_without_a_category_is_refused()
    { var t = ChecklistTemplate.Create(Fx.Tenant, "Any", null); Assert.Equal("schedule.template_mismatch", Code(() => ScheduleTemplateRule.EnsureEligible(t, Guid.NewGuid(), true))); }
    [Fact] public void A_registration_template_is_refused()
    { var (t, c) = Offered(TemplatePurpose.Registration); Assert.Equal("schedule.template_mismatch", Code(() => ScheduleTemplateRule.EnsureEligible(t, c, true))); }
    [Fact] public void A_retired_template_is_refused()
    { var (t, c) = Offered(); t.Retire(); Assert.Equal("schedule.template_mismatch", Code(() => ScheduleTemplateRule.EnsureEligible(t, c, true))); }
    [Fact] public void A_template_with_no_published_version_is_refused()
    { var (t, c) = Offered(); Assert.Equal("schedule.template_unpublished", Code(() => ScheduleTemplateRule.EnsureEligible(t, c, false))); }

    // ---- "counting starts from" is a calendar day at the site ----
    [Fact] public void Counting_starts_today_at_the_site_when_no_date_is_given()
    {
        Assert.Equal(new DateOnly(2026, 9, 26), ScheduleBaseline.Today(Now, Colombo));
        Assert.Equal(new DateTimeOffset(2026, 9, 25, 18, 30, 0, TimeSpan.Zero), ScheduleBaseline.Resolve(null, Now, Colombo));   // midnight Colombo is 18:30 UTC the day before
    }
    [Fact] public void The_site_date_can_differ_from_the_utc_date()
    {
        var lateUtc = new DateTimeOffset(2026, 9, 26, 22, 0, 0, TimeSpan.Zero);   // already the 27th in Colombo
        Assert.Equal(new DateOnly(2026, 9, 27), ScheduleBaseline.Today(lateUtc, Colombo));
        Assert.Equal(new DateTimeOffset(2026, 9, 26, 18, 30, 0, TimeSpan.Zero), ScheduleBaseline.Resolve(null, lateUtc, Colombo));
    }
    [Fact] public void A_past_date_is_accepted_and_a_future_date_refused()
    {
        Assert.Equal(new DateTimeOffset(2026, 1, 13, 18, 30, 0, TimeSpan.Zero), ScheduleBaseline.Resolve(new DateOnly(2026, 1, 14), Now, Colombo));
        Assert.Equal(new DateTimeOffset(2026, 9, 25, 18, 30, 0, TimeSpan.Zero), ScheduleBaseline.Resolve(new DateOnly(2026, 9, 26), Now, Colombo));
        Assert.Equal("schedule.baseline_future", Code(() => ScheduleBaseline.Resolve(new DateOnly(2026, 9, 27), Now, Colombo)));
    }
    [Fact] public void A_midnight_skipped_by_a_clock_change_starts_the_day_when_the_clock_resumes()
    {
        // Havana, 8 March 2026: 00:00 does not exist, the clock goes from 23:59 straight to 01:00 (UTC-4).
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero), ScheduleBaseline.StartOfDayUtc(new DateOnly(2026, 3, 8), Havana));
    }
    [Fact] public void A_repeated_midnight_starts_the_day_at_the_first_one()
    {
        // Havana, 1 November 2026: 01:00 CDT (UTC-4) falls back to 00:00 CST (UTC-5), so 00:00 happens twice. The first is 04:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero), ScheduleBaseline.StartOfDayUtc(new DateOnly(2026, 11, 1), Havana));
    }

    // ---- compliance uses the schedule's own lead time ----
    [Fact] public void Due_soon_window_is_the_schedules_lead_time()
    {
        MaintenanceSchedule At(int lead) { var s = MaintenanceSchedule.Create(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "x", TriggerType.Time, intervalDays: 10, leadTimeDays: lead); s.Advance(Now, null, null); return s; }
        Assert.Equal(ComplianceStatus.Compliant, ComplianceCalculator.Compute(new(new[] { At(7) }, null, Now, Colombo)).Status);    // due in 10 days, window 7
        Assert.Equal(ComplianceStatus.DueSoon, ComplianceCalculator.Compute(new(new[] { At(14) }, null, Now, Colombo)).Status);     // due in 10 days, window 14
        Assert.Equal(ComplianceStatus.Compliant, ComplianceCalculator.Compute(new(new[] { At(0) }, null, Now.AddDays(9), Colombo)).Status);
        Assert.Equal(ComplianceStatus.DueSoon, ComplianceCalculator.Compute(new(new[] { At(0) }, null, Now.AddDays(10), Colombo)).Status);   // due today
        Assert.Equal(ComplianceStatus.Overdue, ComplianceCalculator.Compute(new(new[] { At(0) }, null, Now.AddDays(11), Colombo)).Status);
    }
    [Fact] public void An_inactive_schedule_does_not_count()
    {
        var s = Time(); s.Baseline(Now, null); s.Deactivate();
        Assert.Equal(ComplianceStatus.Unscheduled, ComplianceCalculator.Compute(new(new[] { s }, null, Now, Colombo)).Status);
    }
}

public class AssetTests
{
    [Fact] public void Warranty_guard_uses_expiry_date()
    {
        var a = Asset.Register(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Chiller").WithDates(null, new DateOnly(2027, 3, 31));
        Assert.True(a.IsUnderWarranty(new DateOnly(2026, 9, 26))); Assert.False(a.IsUnderWarranty(new DateOnly(2027, 4, 1)));
    }
    [Fact] public void Completeness_grows_as_fields_fill()
    {
        var a = Asset.Register(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Pump");
        Assert.Equal(40, a.CompletenessPercent());
        a.WithIdentity("Grundfos", "CR 32", "SN-1").WithLocation("Plant room"); Assert.Equal(80, a.CompletenessPercent());
        a.WithDates(new DateOnly(2020, 1, 1), new DateOnly(2025, 1, 1)); Assert.Equal(100, a.CompletenessPercent());
    }
    [Fact] public void Retired_asset_is_terminal()
    {
        var clock = new FixedClock(); var a = Asset.Register(Fx.Tenant, Guid.NewGuid(), Guid.NewGuid(), "Boiler"); a.Retire(clock, "sold", null);
        Assert.Equal("asset.retired", Assert.Throws<DomainException>(() => a.TransferTo(Guid.NewGuid())).Code);
        Assert.Equal("asset.retired", Assert.Throws<DomainException>(() => a.SetStatus(AssetStatus.Down)).Code);
    }
    [Fact] public void Site_requires_a_real_time_zone()
    {
        Assert.NotNull(Site.Create(Fx.Tenant, "Colombo", "Asia/Colombo"));
        Assert.ThrowsAny<Exception>(() => Site.Create(Fx.Tenant, "Nowhere", "Mars/Olympus"));
    }
}
