using System.Text.Json;
using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Captures;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Scheduling;
using AssetLogger.Domain.Templates;
using AssetLogger.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AssetLogger.Infrastructure.Persistence;

/// <summary>
/// Tenant isolation lives here: every TenantEntity gets a global query filter on the ambient tenant.
/// Forgetting a WHERE clause is not possible in normal code. Reporting raw SQL is the one exception and is reviewed.
/// </summary>
public sealed class AssetLoggerDbContext : DbContext
{
    private readonly ITenantContext _tenant;
    public AssetLoggerDbContext(DbContextOptions<AssetLoggerDbContext> options, ITenantContext tenant) : base(options) => _tenant = tenant;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AssetCategory> Categories => Set<AssetCategory>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<QrTag> Tags => Set<QrTag>();
    public DbSet<LabelBatch> LabelBatches => Set<LabelBatch>();
    public DbSet<AssetDocument> Documents => Set<AssetDocument>();
    public DbSet<ChecklistTemplate> Templates => Set<ChecklistTemplate>();
    public DbSet<ChecklistTemplateVersion> TemplateVersions => Set<ChecklistTemplateVersion>();
    public DbSet<ChecklistItem> Items => Set<ChecklistItem>();
    public DbSet<MaintenanceSchedule> Schedules => Set<MaintenanceSchedule>();
    public DbSet<ServiceLog> ServiceLogs => Set<ServiceLog>();
    public DbSet<ChecklistResponse> Responses => Set<ChecklistResponse>();
    public DbSet<MeterReading> Readings => Set<MeterReading>();
    public DbSet<MeterReset> Resets => Set<MeterReset>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<ScanEvent> ScanEvents => Set<ScanEvent>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Table names mirror the SQL migration (snake_case via EFCore.NamingConventions in Program.cs).
        b.Entity<Tenant>().ToTable("tenant");
        b.Entity<Site>().ToTable("site");
        b.Entity<AppUser>(e => { e.ToTable("app_user"); e.Property(x => x.Role).HasConversion<short>(); e.HasIndex(x => new { x.TenantId, x.Email }).IsUnique(); });
        b.Entity<AssetCategory>(e => { e.ToTable("asset_category"); e.Property(x => x.MeterType).HasConversion<short>(); });
        b.Entity<Asset>(e =>
        {
            e.ToTable("asset");
            e.Property(x => x.Criticality).HasConversion<short>(); e.Property(x => x.Status).HasConversion<short>();
            e.Property(x => x.FinalMeterValue).HasColumnType("numeric(18,2)"); e.Property(x => x.DowntimeCostPerHour).HasColumnType("numeric(18,4)");
            e.HasIndex(x => new { x.TenantId, x.SiteId }); e.HasIndex(x => new { x.TenantId, x.Status });
        });
        b.Entity<LabelBatch>().ToTable("label_batch");
        b.Entity<QrTag>(e => { e.ToTable("qr_tag"); e.HasIndex(x => x.Token).IsUnique(); e.Ignore(x => x.IsActive); e.Ignore(x => x.IsBound); });
        b.Entity<AssetDocument>().ToTable("asset_document");
        b.Entity<ChecklistTemplate>(e => { e.ToTable("checklist_template"); e.Property(x => x.Purpose).HasConversion<short>(); });
        b.Entity<ChecklistTemplateVersion>(e =>
        {
            e.ToTable("checklist_template_version");
            e.Ignore(x => x.Items); e.Ignore(x => x.IsPublished); e.Ignore(x => x.IsFrozen);
            e.HasMany<ChecklistItem>("_items").WithOne().HasForeignKey(i => i.VersionId);
            e.Navigation("_items").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
            e.HasIndex(x => new { x.TemplateId, x.Version }).IsUnique();
        });
        b.Entity<ChecklistItem>(e =>
        {
            e.ToTable("checklist_item"); e.Property(x => x.Type).HasConversion<short>();
            e.Property(x => x.Min).HasColumnType("numeric(18,4)"); e.Property(x => x.Max).HasColumnType("numeric(18,4)");
            e.Property(x => x.Choices).HasColumnType("jsonb").HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>(),
                new ValueComparer<IReadOnlyList<string>>((a, c) => a!.SequenceEqual(c!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())), v => v.ToList()));
        });
        b.Entity<MaintenanceSchedule>(e =>
        {
            e.ToTable("maintenance_schedule"); e.Property(x => x.Trigger).HasConversion<short>(); e.Property(x => x.MeterType).HasConversion<short>();
            foreach (var p in new[] { nameof(MaintenanceSchedule.MeterInterval), nameof(MaintenanceSchedule.LastCompletedMeter), nameof(MaintenanceSchedule.NextDueMeter) }) e.Property(p).HasColumnType("numeric(18,2)");
        });
        b.Entity<ServiceLog>(e =>
        {
            e.ToTable("service_log"); e.Ignore(x => x.IsComplete);
            e.Ignore(x => x.Responses); e.Ignore(x => x.Readings); e.Ignore(x => x.Attachments);
            e.HasMany<ChecklistResponse>("_responses").WithOne().HasForeignKey(r => r.ServiceLogId); e.Navigation("_responses").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
            e.HasMany<MeterReading>("_readings").WithOne().HasForeignKey(r => r.ServiceLogId); e.Navigation("_readings").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
            e.HasMany<Attachment>("_attachments").WithOne().HasForeignKey(a => a.ServiceLogId); e.Navigation("_attachments").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
            e.HasIndex(x => new { x.TenantId, x.SubmissionId }).IsUnique().HasDatabaseName("ux_service_log_submission");
        });
        b.Entity<ChecklistResponse>(e => { e.ToTable("checklist_response"); e.Property(x => x.ValueNumeric).HasColumnType("numeric(18,4)"); });
        b.Entity<MeterReading>(e =>
        {
            e.ToTable("meter_reading"); e.Property(x => x.MeterType).HasConversion<short>(); e.Property(x => x.Value).HasColumnType("numeric(18,2)");
            // Mirrors meter_reading.asset_id REFERENCES asset(id): lets EF insert a new asset before its registration baseline in one SaveChanges.
            e.HasOne<Asset>().WithMany().HasForeignKey(x => x.AssetId);
        });
        b.Entity<MeterReset>(e => { e.ToTable("meter_reset"); e.Property(x => x.MeterType).HasConversion<short>(); e.Property(x => x.OldValue).HasColumnType("numeric(18,2)"); e.Property(x => x.NewValue).HasColumnType("numeric(18,2)"); });
        b.Entity<Attachment>(e => { e.ToTable("attachment"); e.Property(x => x.Sha256).HasColumnType("char(64)"); });
        b.Entity<ScanEvent>(e => { e.ToTable("scan_event"); e.Property(x => x.Outcome).HasConversion<short>(); });
        b.Entity<AuditEvent>(e => { e.ToTable("audit_event"); e.Property(x => x.Payload).HasColumnType("jsonb"); });

        // Keys are UUIDv7s the domain assigns when it creates an entity; neither EF nor the database generates them. Left as
        // EF's default (a "generated" Guid key), a new child added to a tracked aggregate, e.g. an item added to a loaded
        // template version, is taken for an existing row because its key is already set, and saved as an UPDATE of 0 rows (#28).
        foreach (var key in b.Model.GetEntityTypes().Select(t => t.FindPrimaryKey()).OfType<IMutableKey>())
            foreach (var p in key.Properties.Where(p => p.ClrType == typeof(Guid))) p.ValueGenerated = ValueGenerated.Never;

        // Global tenant filter on every TenantEntity. Evaluated per query against the ambient tenant.
        foreach (var et in b.Model.GetEntityTypes().Where(t => typeof(TenantEntity).IsAssignableFrom(t.ClrType)))
        {
            var method = typeof(AssetLoggerDbContext).GetMethod(nameof(SetTenantFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.MakeGenericMethod(et.ClrType);
            method.Invoke(this, new object[] { b });
        }
    }

    private void SetTenantFilter<T>(ModelBuilder b) where T : TenantEntity
        => b.Entity<T>().HasQueryFilter(e => e.TenantId == _tenant.TenantId);
}

// ---- infrastructure-only entities (not domain concepts, just records) ----
public enum ScanOutcome { Resolved, Revoked, Unbound, NotFound, Suspended }
public sealed class ScanEvent
{
    public Guid Id { get; set; } = Uuid7.New(); public Guid? TenantId { get; set; } public Guid? TagId { get; set; } public Guid? AssetId { get; set; } public Guid? UserId { get; set; }
    public ScanOutcome Outcome { get; set; } public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.UtcNow; public string? SourceHash { get; set; }
}
public sealed class AuditEvent
{
    public Guid Id { get; set; } = Uuid7.New(); public Guid TenantId { get; set; } public string EntityType { get; set; } = ""; public Guid EntityId { get; set; }
    public string Action { get; set; } = ""; public Guid? ActorUserId { get; set; } public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow; public string? Payload { get; set; }
}
