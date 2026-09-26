using AssetLogger.Domain.Assets;
using AssetLogger.Domain.Common;
using AssetLogger.Domain.Templates;

namespace AssetLogger.Domain.Captures;

// ---------- entities (append-only in the database; no mutators beyond completion tracking) ----------

public sealed class ServiceLog : TenantEntity
{
    private readonly List<ChecklistResponse> _responses = new();
    private readonly List<MeterReading> _readings = new();
    private readonly List<Attachment> _attachments = new();

    public Guid AssetId { get; private set; }
    public Guid? WorkOrderId { get; private set; }               // reserved for Phase 2; nullable by design
    public Guid TechnicianUserId { get; private set; }
    public Guid TemplateVersionId { get; private set; }
    /// <summary>Client-generated. UNIQUE(tenant_id, submission_id) makes retransmission safe.</summary>
    public Guid SubmissionId { get; private set; }
    public Guid? SupersedesLogId { get; private set; }
    public DateTimeOffset CapturedAt { get; private set; }       // device clock
    public DateTimeOffset RecordedAt { get; private set; }       // server clock — authoritative
    public DateTimeOffset? SyncedAt { get; private set; }
    public string? Notes { get; private set; }
    public string? CorrelationId { get; private set; }
    public int ExpectedAttachments { get; private set; }
    public bool IsComplete => _attachments.Count(a => a.Received) >= ExpectedAttachments;
    public IReadOnlyList<ChecklistResponse> Responses => _responses;
    public IReadOnlyList<MeterReading> Readings => _readings;
    public IReadOnlyList<Attachment> Attachments => _attachments;

    private ServiceLog() { }

    internal static ServiceLog Create(Guid tenantId, Guid assetId, Guid technicianId, Guid templateVersionId, Guid submissionId,
        DateTimeOffset capturedAt, IClock clock, string? notes, Guid? supersedes, string? correlationId, int expectedAttachments)
    {
        var now = clock.UtcNow;
        Guard.True(capturedAt <= now.AddMinutes(5), "capture.future_clock", "Device capture time is in the future; check the device clock.");
        return new ServiceLog
        {
            Id = Uuid7.New(now), TenantId = tenantId, AssetId = assetId, TechnicianUserId = technicianId, TemplateVersionId = templateVersionId,
            SubmissionId = submissionId, CapturedAt = capturedAt, RecordedAt = now, SyncedAt = now, Notes = notes?.Trim(),
            SupersedesLogId = supersedes, CorrelationId = correlationId, ExpectedAttachments = expectedAttachments
        };
    }

    internal void AddResponse(ChecklistResponse r) => _responses.Add(r);
    internal void AddReading(MeterReading m) => _readings.Add(m);
    public Attachment DeclareAttachment(Guid? checklistItemId, string contentType, long sizeBytes, string sha256, DateTimeOffset capturedAt)
    {
        var a = Attachment.Declare(TenantId, Id, checklistItemId, contentType, sizeBytes, sha256, capturedAt);
        _attachments.Add(a); return a;
    }
}

public sealed class ChecklistResponse : TenantEntity
{
    public Guid ServiceLogId { get; private set; }
    public Guid ChecklistItemId { get; private set; }
    public bool? ValueBool { get; private set; }
    public decimal? ValueNumeric { get; private set; }
    public string? ValueText { get; private set; }
    public bool OutOfTolerance { get; private set; }
    private ChecklistResponse() { }
    internal static ChecklistResponse Create(Guid tenantId, Guid logId, Guid itemId, bool? b, decimal? n, string? t, bool outOfTolerance)
        => new() { Id = Uuid7.New(), TenantId = tenantId, ServiceLogId = logId, ChecklistItemId = itemId, ValueBool = b, ValueNumeric = n, ValueText = t, OutOfTolerance = outOfTolerance };
}

public sealed class MeterReading : TenantEntity
{
    public Guid AssetId { get; private set; }
    public Guid? ServiceLogId { get; private set; }   // nullable: ad-hoc readings need no service visit
    public MeterType MeterType { get; private set; }
    public decimal Value { get; private set; }
    public DateTimeOffset ReadAt { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public bool Warning { get; private set; }
    private MeterReading() { }
    internal static MeterReading Create(Guid tenantId, Guid assetId, Guid? logId, MeterType type, decimal value, DateTimeOffset readAt, Guid userId, bool warning)
        => new() { Id = Uuid7.New(), TenantId = tenantId, AssetId = assetId, ServiceLogId = logId, MeterType = type, Value = value, ReadAt = readAt, RecordedByUserId = userId, Warning = warning };

    /// <summary>The baseline typed in when an asset is registered: no service visit, nothing earlier to compare against.
    /// The meter type comes from the category, so a registration can never record the wrong kind of meter.</summary>
    public static MeterReading Initial(Asset asset, AssetCategory category, decimal value, Guid userId, IClock clock)
    {
        Guard.True(asset.CategoryId == category.Id, "reading.category_mismatch", "The category does not match the asset.");
        Guard.True(category.MeterType != MeterType.None, "reading.no_meter", $"{category.Name} assets have no meter to read.");
        var check = MeterReadingValidator.Check(value, previous: null, maxPlausibleIncrease: decimal.MaxValue);
        Guard.True(check.Verdict != ReadingVerdict.Rejected, check.Code ?? "reading.rejected", check.Message ?? "Meter reading rejected.");
        return Create(asset.TenantId, asset.Id, logId: null, category.MeterType, value, clock.UtcNow, userId, warning: false);
    }
}

/// <summary>Phase 2 entity, reserved now so meter validation can honour it from day one.</summary>
public sealed class MeterReset : TenantEntity
{
    public Guid AssetId { get; private set; }
    public MeterType MeterType { get; private set; }
    public decimal OldValue { get; private set; }
    public decimal NewValue { get; private set; }
    public DateTimeOffset ResetAt { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    private MeterReset() { }
    public static MeterReset Record(Guid tenantId, Guid assetId, MeterType type, decimal oldValue, decimal newValue, IClock clock, Guid userId)
        => new() { Id = Uuid7.New(), TenantId = tenantId, AssetId = assetId, MeterType = type, OldValue = oldValue, NewValue = newValue, ResetAt = clock.UtcNow, RecordedByUserId = userId };
}

public sealed class Attachment : TenantEntity
{
    public Guid ServiceLogId { get; private set; }
    public Guid? ChecklistItemId { get; private set; }
    public string BlobKey { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = "";
    public DateTimeOffset CapturedAt { get; private set; }
    public bool Received { get; private set; }
    private Attachment() { }
    internal static Attachment Declare(Guid tenantId, Guid logId, Guid? itemId, string contentType, long size, string sha256, DateTimeOffset capturedAt)
    {
        Guard.True(sha256.Length == 64, "attachment.hash", "sha256 must be 64 hex characters.");
        Guard.True(size > 0 && size <= 8 * 1024 * 1024, "attachment.size", "Attachment must be between 1 byte and 8 MB.");
        var id = Uuid7.New();
        return new Attachment { Id = id, TenantId = tenantId, ServiceLogId = logId, ChecklistItemId = itemId, ContentType = contentType, SizeBytes = size, Sha256 = sha256.ToLowerInvariant(), CapturedAt = capturedAt,
            BlobKey = $"t/{tenantId:N}/logs/{logId:N}/{id:N}" };
    }
    /// <summary>Confirmed by the client after a successful direct upload; the server verifies the hash it was told.</summary>
    public void MarkReceived(string sha256Seen)
    {
        Guard.True(string.Equals(sha256Seen, Sha256, StringComparison.OrdinalIgnoreCase), "attachment.hash_mismatch", "Uploaded content hash does not match the declared hash.");
        Received = true;
    }
}

// ---------- domain services ----------

public enum ReadingVerdict { Accepted, AcceptedWithWarning, Rejected }
public sealed record ReadingCheck(ReadingVerdict Verdict, string? Code, string? Message);

/// <summary>Meters only go up — unless a reset has been recorded since the previous reading.</summary>
public static class MeterReadingValidator
{
    public static ReadingCheck Check(decimal newValue, decimal? previous, decimal maxPlausibleIncrease, MeterReset? resetSincePrevious = null)
    {
        if (newValue < 0) return new(ReadingVerdict.Rejected, "reading.negative", "A meter reading cannot be negative.");
        if (previous is null) return new(ReadingVerdict.Accepted, null, null);
        var baseline = resetSincePrevious?.NewValue ?? previous.Value;
        if (newValue < baseline) return new(ReadingVerdict.Rejected, "reading.decreasing", $"{newValue} is below the previous reading of {baseline}. Meters only go up unless a reset is recorded.");
        if (newValue - baseline > maxPlausibleIncrease) return new(ReadingVerdict.AcceptedWithWarning, "reading.implausible_jump", $"+{newValue - baseline} since the previous reading is unusually high — accepted with a warning.");
        return new(ReadingVerdict.Accepted, null, null);
    }
}

public sealed record ResponseInput(Guid ItemId, bool? Bool, decimal? Numeric, string? Text);
public sealed record ReadingInput(MeterType MeterType, decimal Value);
public sealed record AttachmentInput(Guid? ItemId, string ContentType, long SizeBytes, string Sha256, DateTimeOffset CapturedAt);
public sealed record CaptureRequest(
    Guid AssetId, Guid TechnicianUserId, Guid TemplateVersionId, Guid SubmissionId, DateTimeOffset CapturedAt,
    IReadOnlyList<ResponseInput> Responses, IReadOnlyList<ReadingInput> Readings, IReadOnlyList<AttachmentInput> Attachments,
    string? Notes = null, Guid? SupersedesLogId = null, string? CorrelationId = null);

public sealed record CaptureProblem(string Code, string Message, Guid? ItemId = null);

/// <summary>Turns a request into an immutable ServiceLog, or a list of problems. Pure: no I/O.</summary>
public static class CaptureFactory
{
    public static (ServiceLog? Log, IReadOnlyList<CaptureProblem> Problems) Build(
        CaptureRequest req, Guid tenantId, ChecklistTemplateVersion version, Asset asset, decimal? previousMeter, MeterReset? resetSincePrevious,
        decimal maxPlausibleIncrease, IClock clock)
    {
        var problems = new List<CaptureProblem>();
        if (version.Id != req.TemplateVersionId) problems.Add(new("capture.version_mismatch", "Template version does not match."));
        if (!version.IsPublished) problems.Add(new("template.unpublished", "Cannot capture against an unpublished template version."));
        if (asset.Status == AssetStatus.Retired) problems.Add(new("asset.retired", "This asset is retired."));
        if (asset.Id != req.AssetId) problems.Add(new("capture.asset_mismatch", "Asset does not match."));

        var byItem = req.Responses.ToDictionary(r => r.ItemId, r => r);
        var attachmentsByItem = req.Attachments.Where(a => a.ItemId.HasValue).GroupBy(a => a.ItemId!.Value).ToDictionary(g => g.Key, g => g.Count());
        var built = new List<(ChecklistItem item, ResponseInput input, bool oot)>();

        foreach (var item in version.Items)
        {
            byItem.TryGetValue(item.Id, out var input);
            bool answered = item.Type switch
            {
                ResponseType.Bool => input?.Bool is not null,
                ResponseType.Numeric => input?.Numeric is not null,
                ResponseType.Choice or ResponseType.Text => !string.IsNullOrWhiteSpace(input?.Text),
                ResponseType.Photo => attachmentsByItem.ContainsKey(item.Id),
                _ => false
            };
            if (!answered) { if (item.IsMandatory) problems.Add(new("capture.mandatory", $"'{item.Prompt}' is required.", item.Id)); continue; }
            if (item.Type == ResponseType.Choice && !item.Choices.Contains(input!.Text!.Trim())) { problems.Add(new("capture.choice", $"'{input.Text}' is not a valid choice for '{item.Prompt}'.", item.Id)); continue; }
            var oot = item.Type == ResponseType.Numeric && item.IsOutOfTolerance(input!.Numeric!.Value);
            if (item.Type != ResponseType.Photo) built.Add((item, input!, oot));
        }
        foreach (var r in req.Responses) if (version.Items.All(i => i.Id != r.ItemId)) problems.Add(new("capture.unknown_item", "Response references an item not in this template version.", r.ItemId));

        var readingsOut = new List<(ReadingInput input, bool warn)>();
        foreach (var rd in req.Readings)
        {
            var check = MeterReadingValidator.Check(rd.Value, previousMeter, maxPlausibleIncrease, resetSincePrevious);
            if (check.Verdict == ReadingVerdict.Rejected) problems.Add(new(check.Code!, check.Message!));
            else readingsOut.Add((rd, check.Verdict == ReadingVerdict.AcceptedWithWarning));
        }

        if (problems.Count > 0) return (null, problems);

        var log = ServiceLog.Create(tenantId, asset.Id, req.TechnicianUserId, version.Id, req.SubmissionId, req.CapturedAt, clock, req.Notes, req.SupersedesLogId, req.CorrelationId, req.Attachments.Count);
        foreach (var (item, input, oot) in built)
            log.AddResponse(ChecklistResponse.Create(tenantId, log.Id, item.Id, input.Bool, input.Numeric, input.Text?.Trim(), oot));
        foreach (var (input, warn) in readingsOut)
            log.AddReading(MeterReading.Create(tenantId, asset.Id, log.Id, input.MeterType, input.Value, req.CapturedAt, req.TechnicianUserId, warn));
        foreach (var a in req.Attachments)
            log.DeclareAttachment(a.ItemId, a.ContentType, a.SizeBytes, a.Sha256, a.CapturedAt);
        version.MarkCaptured();
        return (log, problems);
    }
}
