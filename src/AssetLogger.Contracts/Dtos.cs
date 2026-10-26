namespace AssetLogger.Contracts;

// ---- scan ----
public sealed record ScanContextDto(
    string Outcome,                       // resolved | revoked | unbound | not_found | suspended
    AssetSummaryDto? Asset,
    ComplianceDto? Compliance,
    TemplateVersionDto? Template,
    IReadOnlyList<DocumentDto> Documents,
    decimal? LatestMeter,
    string? LatestMeterType,
    int? MaxPlausibleIncrease,
    string? Message);

public sealed record AssetSummaryDto(Guid Id, string Name, string? Location, string SiteName, string CategoryName, string? Make, string? Model, string? SerialNumber,
    int CompletenessPercent, DateTimeOffset? LastServiceAt, string? LastServiceBy, bool UnderWarranty, DateOnly? WarrantyExpiry, string Status);

public sealed record ComplianceDto(string Status, string? DriverName, int? DaysUntilDue, DateTimeOffset? NextDueAt, decimal? NextDueMeter);

public sealed record TemplateVersionDto(Guid Id, Guid TemplateId, string Name, int Version, IReadOnlyList<TemplateItemDto> Items);
public sealed record TemplateItemDto(Guid Id, int Sequence, string Prompt, string Type, bool Mandatory, decimal? Min, decimal? Max, IReadOnlyList<string> Choices, string? MapsTo);
public sealed record DocumentDto(Guid Id, string Title, string ContentType, long SizeBytes, bool Offline, string Url);

// ---- auth ----
public sealed record LoginRequest(string Email, string Password);
public sealed record PinRequest(string Email, string Pin);
public sealed record SessionDto(string AccessToken, DateTimeOffset ExpiresAt, Guid UserId, string FullName, string Role, Guid TenantId);

// ---- captures ----
public sealed record CaptureResponseDto(Guid ItemId, bool? Bool, decimal? Numeric, string? Text);
public sealed record CaptureReadingDto(string MeterType, decimal Value);
public sealed record CaptureAttachmentDto(Guid ClientRef, Guid? ItemId, string ContentType, long SizeBytes, string Sha256, DateTimeOffset CapturedAt);
public sealed record CaptureRequestDto(Guid SubmissionId, Guid AssetId, Guid TemplateVersionId, DateTimeOffset CapturedAt,
    IReadOnlyList<CaptureResponseDto> Responses, IReadOnlyList<CaptureReadingDto> Readings, IReadOnlyList<CaptureAttachmentDto> Attachments,
    string? Notes, Guid? SupersedesLogId, string? CorrelationId);
public sealed record UploadSlotDto(Guid ClientRef, Guid AttachmentId, string PutUrl, string BlobKey);
public sealed record CaptureResultDto(Guid LogId, bool AlreadyExisted, DateTimeOffset RecordedAt, IReadOnlyList<UploadSlotDto> Uploads, ComplianceDto? Compliance);
public sealed record ConfirmAttachmentDto(Guid AttachmentId, string Sha256);
public sealed record ProblemItemDto(string Code, string Message, Guid? ItemId);

// ---- schedules (design note 0001) ----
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
// Everything the schedule form needs that no other read route gives an Operations Manager: asked by assetId (one machine) or categoryId (bulk).
// With categoryId, AssetId, SiteTimeZoneId and LatestMeter are null.
public sealed record ScheduleOptionsDto(Guid CategoryId, string CategoryName, string MeterType, Guid? AssetId, string? SiteTimeZoneId, decimal? LatestMeter,
    IReadOnlyList<ScheduleTemplateOptionDto> Templates);

// ---- assets / admin ----
public sealed record AssetListItemDto(Guid Id, string Name, string SiteName, string CategoryName, string Status, string Compliance, string? Location, string? SerialNumber, DateTimeOffset? LastServiceAt, DateTimeOffset? NextDueAt, int Completeness, string? TagShortCode, bool UnderWarranty);
public sealed record CreateAssetDto(string Name, Guid SiteId, Guid CategoryId, string? Location, string? Make, string? Model, string? SerialNumber, string Criticality, DateOnly? InstallDate, DateOnly? WarrantyExpiry, Guid? BindTagId, Guid? ParentAssetId,
    decimal? InitialMeter = null);   // registration baseline: recorded as the asset's first meter_reading, in the category's meter type
public sealed record ImportResultDto(int Created, int Skipped, IReadOnlyList<string> Errors, bool DryRun);
public sealed record HistoryEntryDto(Guid LogId, DateTimeOffset RecordedAt, DateTimeOffset CapturedAt, string TechnicianName, string TemplateName, int TemplateVersion, Guid? SupersedesLogId,
    IReadOnlyList<HistoryResponseDto> Responses, IReadOnlyList<CaptureReadingDto> Readings, IReadOnlyList<HistoryAttachmentDto> Attachments, string? Notes);
public sealed record HistoryResponseDto(string Prompt, string Type, bool? Bool, decimal? Numeric, string? Text, bool OutOfTolerance);
public sealed record HistoryAttachmentDto(Guid Id, string Url, string Sha256, DateTimeOffset CapturedAt, bool Received);

public sealed record DashboardDto(int AssetsTagged, int AssetsTotal, int DueThisWeek, int Overdue, int Unscheduled, decimal? DowntimeCostQuarter, int ScansThisWeek, int CapturesThisWeek,
    IReadOnlyList<AssetListItemDto> Assets, IReadOnlyList<WarrantyAlertDto> WarrantyAlerts);
public sealed record WarrantyAlertDto(Guid AssetId, string AssetName, DateOnly WarrantyExpiry, string Reason);

public sealed record TagBatchRequestDto(int Quantity, Guid? AssetId);
public sealed record TagDto(Guid Id, string Token, string ShortCode, string ScanUrl, Guid? AssetId, bool Active, string QrPngBase64);
public sealed record CreateTemplateDto(string Name, Guid? CategoryId, string Purpose);
public sealed record AddItemDto(string Prompt, string Type, bool Mandatory, decimal? Min, decimal? Max, IReadOnlyList<string>? Choices, string? MapsTo);
public sealed record SiteDto(Guid Id, string Name, string TimeZoneId);
public sealed record CategoryDto(Guid Id, string Name, string MeterType);
