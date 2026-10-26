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

public class CredentialPolicyTests
{
    static string Code(Action a) => Assert.Throws<DomainException>(a).Code;

    [Theory] [InlineData("2468")] [InlineData("1357")] [InlineData("2580")] [InlineData("135790")] [InlineData("1233")] [InlineData("77778")]
    public void Strong_pins_are_accepted(string pin) => CredentialPolicy.ValidatePin(pin);

    [Theory] [InlineData("")] [InlineData("123")] [InlineData("1234567")] [InlineData("24a8")] [InlineData("24 8")] [InlineData("-246")] [InlineData("٢٤٦٨")]
    public void Pins_must_be_four_to_six_ascii_digits(string pin) => Assert.Equal("user.pin_format", Code(() => CredentialPolicy.ValidatePin(pin)));

    [Fact] public void A_missing_pin_is_a_format_error() => Assert.Equal("user.pin_format", Code(() => CredentialPolicy.ValidatePin(null)));

    [Theory] [InlineData("1111")] [InlineData("000000")] [InlineData("99999")] [InlineData("1234")] [InlineData("4321")] [InlineData("9876")] [InlineData("123456")] [InlineData("654321")] [InlineData("0123")] [InlineData("3210")]
    public void Repeated_digits_and_straight_runs_are_weak(string pin) => Assert.Equal("user.pin_weak", Code(() => CredentialPolicy.ValidatePin(pin)));

    [Theory] [InlineData("Admin123!")] [InlineData("12345678")] [InlineData("a b c d e")]
    public void Passwords_of_eight_or_more_characters_are_accepted(string pw) => CredentialPolicy.ValidatePassword(pw);

    [Theory] [InlineData(null)] [InlineData("")] [InlineData("short1!")] [InlineData("        ")]
    public void Short_or_blank_passwords_are_weak(string? pw) => Assert.Equal("user.password_weak", Code(() => CredentialPolicy.ValidatePassword(pw)));

    [Fact] public void Absurdly_long_passwords_are_refused() => Assert.Equal("user.password_weak", Code(() => CredentialPolicy.ValidatePassword(new string('x', 129))));
}

public class AppUserTests
{
    static AppUser User(Role role, bool pin = false, bool password = false)
    {
        var u = AppUser.Create(Fx.Tenant, "Ruwan Perera", "Ruwan@Serendib.example", role);
        if (pin) u.SetPinHash("pin-hash"); if (password) u.SetPasswordHash("password-hash");
        return u;
    }
    static string Code(Action a) => Assert.Throws<DomainException>(a).Code;

    [Fact] public void Admin_ops_manager_and_auditor_need_a_password_the_rest_a_pin()
    {
        foreach (var r in new[] { Role.Admin, Role.OpsManager, Role.Auditor }) { Assert.True(AppUser.RequiresPassword(r)); Assert.False(AppUser.RequiresPin(r)); }
        foreach (var r in new[] { Role.Supervisor, Role.Technician, Role.Contractor }) { Assert.True(AppUser.RequiresPin(r)); Assert.False(AppUser.RequiresPassword(r)); }
    }
    [Fact] public void Every_role_is_in_exactly_one_group() => Assert.All(Enum.GetValues<Role>(), r => Assert.NotEqual(AppUser.RequiresPassword(r), AppUser.RequiresPin(r)));

    [Fact] public void Create_trims_and_lowercases_the_email_and_keeps_the_phone()
    {
        var u = AppUser.Create(Fx.Tenant, "  Ruwan  ", "  Ruwan@Serendib.EXAMPLE ", Role.Technician, " 0771234567 ");
        Assert.Equal("Ruwan", u.FullName); Assert.Equal("ruwan@serendib.example", u.Email); Assert.Equal("0771234567", u.Phone); Assert.True(u.IsActive);
    }
    [Theory] [InlineData("")] [InlineData("  ")] [InlineData("no-at-sign")] [InlineData("@serendib.example")] [InlineData("ruwan@")] [InlineData("a@b@c")] [InlineData("ru wan@serendib.example")]
    public void Create_refuses_an_invalid_email(string email) => Assert.Equal("validation.required", Code(() => AppUser.Create(Fx.Tenant, "Ruwan", email, Role.Technician)));
    [Fact] public void Create_refuses_a_blank_or_oversized_name_and_phone()
    {
        Assert.Equal("validation.required", Code(() => AppUser.Create(Fx.Tenant, " ", "a@b.c", Role.Technician)));
        Assert.Equal("validation.required", Code(() => AppUser.Create(Fx.Tenant, new string('n', 201), "a@b.c", Role.Technician)));
        Assert.Equal("validation.required", Code(() => AppUser.Create(Fx.Tenant, "Ruwan", "a@b.c", Role.Technician, new string('9', 31))));
    }

    [Fact] public void Rename_changes_name_and_phone_but_never_the_email()
    {
        var u = User(Role.Technician, pin: true);
        u.Rename("  Ruwan P. Perera ", "  "); Assert.Equal("Ruwan P. Perera", u.FullName); Assert.Null(u.Phone);
        u.Rename("Ruwan", "0771234567"); Assert.Equal("0771234567", u.Phone); Assert.Equal("ruwan@serendib.example", u.Email);
    }
    [Fact] public void Rename_enforces_the_limits_and_leaves_the_user_unchanged_when_it_throws()
    {
        var u = User(Role.Technician, pin: true);
        Assert.Equal("validation.required", Code(() => u.Rename("", null)));
        Assert.Equal("validation.required", Code(() => u.Rename(new string('n', 201), null)));
        Assert.Equal("validation.required", Code(() => u.Rename("Ruwan", new string('9', 31))));
        u.Rename(new string('n', 200), new string('9', 30));
        Assert.Equal(200, u.FullName.Length); Assert.Equal(30, u.Phone!.Length);
    }

    [Fact] public void ChangeRole_to_a_role_without_its_primary_credential_throws_and_keeps_the_role()
    {
        var tech = User(Role.Technician, pin: true);
        Assert.Equal("user.credential_required", Code(() => tech.ChangeRole(Role.OpsManager)));
        Assert.Equal(Role.Technician, tech.Role);
        var manager = User(Role.OpsManager, password: true);
        Assert.Equal("user.credential_required", Code(() => manager.ChangeRole(Role.Technician)));
    }
    [Fact] public void ChangeRole_succeeds_when_the_credential_is_held_including_both()
    {
        var u = User(Role.OpsManager, pin: true, password: true);
        u.ChangeRole(Role.Supervisor); Assert.Equal(Role.Supervisor, u.Role);
        u.ChangeRole(Role.Admin); Assert.Equal(Role.Admin, u.Role);
    }
    [Fact] public void EnsureCanSignIn_needs_the_credential_of_the_current_role_not_any_credential()
    {
        Assert.Equal("user.credential_required", Code(() => User(Role.Technician).EnsureCanSignIn()));
        Assert.Equal("user.credential_required", Code(() => User(Role.Admin, pin: true).EnsureCanSignIn()));
        Assert.Equal("user.credential_required", Code(() => User(Role.Technician, password: true).EnsureCanSignIn()));
        User(Role.Technician, pin: true).EnsureCanSignIn(); User(Role.Admin, password: true).EnsureCanSignIn();
    }

    [Fact] public void Deactivate_keeps_identity_and_credentials_and_Reactivate_restores_sign_in()
    {
        var u = User(Role.Technician, pin: true); var id = u.Id;
        u.Deactivate();
        Assert.False(u.IsActive); Assert.False(u.CanCapture);
        Assert.Equal(id, u.Id); Assert.Equal("Ruwan Perera", u.FullName); Assert.Equal("ruwan@serendib.example", u.Email); Assert.Equal(Role.Technician, u.Role); Assert.Equal("pin-hash", u.PinHash);
        u.Reactivate();
        Assert.True(u.IsActive); Assert.True(u.CanCapture); Assert.Equal(id, u.Id);
    }
    [Fact] public void Reactivate_without_the_primary_credential_throws_and_stays_inactive()
    {
        var u = User(Role.Technician); u.Deactivate();
        Assert.Equal("user.credential_required", Code(() => u.Reactivate()));
        Assert.False(u.IsActive);
    }
}
