// Mirrors src/AssetLogger.Contracts/Dtos.cs. In CI these are generated from OpenAPI; hand-kept for Phase 1.
export type Compliance = "Unscheduled" | "Compliant" | "DueSoon" | "Overdue";

export interface ComplianceDto { status: Compliance; driverName: string | null; daysUntilDue: number | null; nextDueAt: string | null; nextDueMeter: number | null }
export interface TemplateItemDto { id: string; sequence: number; prompt: string; type: "bool" | "numeric" | "choice" | "text" | "photo"; mandatory: boolean; min: number | null; max: number | null; choices: string[]; mapsTo: string | null }
export interface TemplateVersionDto { id: string; templateId: string; name: string; version: number; items: TemplateItemDto[] }
export interface DocumentDto { id: string; title: string; contentType: string; sizeBytes: number; offline: boolean; url: string }
export interface AssetSummaryDto { id: string; name: string; location: string | null; siteName: string; categoryName: string; make: string | null; model: string | null; serialNumber: string | null; completenessPercent: number; lastServiceAt: string | null; lastServiceBy: string | null; underWarranty: boolean; warrantyExpiry: string | null; status: string }
export interface ScanContextDto { outcome: "resolved" | "revoked" | "unbound" | "not_found" | "suspended"; asset: AssetSummaryDto | null; compliance: ComplianceDto | null; template: TemplateVersionDto | null; documents: DocumentDto[]; latestMeter: number | null; latestMeterType: string | null; maxPlausibleIncrease: number | null; message: string | null }

export interface SessionDto { accessToken: string; expiresAt: string; userId: string; fullName: string; role: string; tenantId: string }

export interface CaptureResponseDto { itemId: string; bool: boolean | null; numeric: number | null; text: string | null }
export interface CaptureReadingDto { meterType: string; value: number }
export interface CaptureAttachmentDto { clientRef: string; itemId: string | null; contentType: string; sizeBytes: number; sha256: string; capturedAt: string }
export interface CaptureRequestDto { submissionId: string; assetId: string; templateVersionId: string; capturedAt: string; responses: CaptureResponseDto[]; readings: CaptureReadingDto[]; attachments: CaptureAttachmentDto[]; notes: string | null; supersedesLogId: string | null; correlationId: string | null }
export interface UploadSlotDto { clientRef: string; attachmentId: string; putUrl: string; blobKey: string }
export interface CaptureResultDto { logId: string; alreadyExisted: boolean; recordedAt: string; uploads: UploadSlotDto[]; compliance: ComplianceDto | null }
export interface ProblemItemDto { code: string; message: string; itemId: string | null }

export interface AssetListItemDto { id: string; name: string; siteName: string; categoryName: string; status: string; compliance: Compliance; location: string | null; serialNumber: string | null; lastServiceAt: string | null; nextDueAt: string | null; completeness: number; tagShortCode: string | null; underWarranty: boolean }
export interface DashboardDto { assetsTagged: number; assetsTotal: number; dueThisWeek: number; overdue: number; unscheduled: number; downtimeCostQuarter: number | null; scansThisWeek: number; capturesThisWeek: number; assets: AssetListItemDto[]; warrantyAlerts: { assetId: string; assetName: string; warrantyExpiry: string; reason: string }[] }
export interface HistoryEntryDto { logId: string; recordedAt: string; capturedAt: string; technicianName: string; templateName: string; templateVersion: number; supersedesLogId: string | null; responses: { prompt: string; type: string; bool: boolean | null; numeric: number | null; text: string | null; outOfTolerance: boolean }[]; readings: CaptureReadingDto[]; attachments: { id: string; url: string; sha256: string; capturedAt: string; received: boolean }[]; notes: string | null }
export interface TagDto { id: string; token: string; shortCode: string; scanUrl: string; assetId: string | null; active: boolean; qrPngBase64: string }
export interface MetaDto { sites: { id: string; name: string; timeZoneId: string }[]; categories: { id: string; name: string; meterType: string }[] }
export interface ImportResultDto { created: number; skipped: number; errors: string[]; dryRun: boolean }

// Schedules (design note 0001, section 2). `trigger` and `meterType` are enum names; lastCompletedOn is YYYY-MM-DD in the site's time zone.
export type Trigger = "Time" | "Meter" | "WhicheverFirst";
export interface ScheduleDto { id: string; assetId: string; assetName: string; siteName: string; templateId: string; templateName: string; name: string; trigger: Trigger; intervalDays: number | null; meterType: string; meterInterval: number | null; leadTimeDays: number; lastCompletedAt: string | null; lastCompletedMeter: number | null; nextDueAt: string | null; nextDueMeter: number | null; isActive: boolean; compliance: ComplianceDto }
export interface ScheduleRequestDto { assetId: string; templateId: string; name: string; trigger: Trigger; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number; lastCompletedOn: string | null; lastCompletedMeter: number | null }
export interface BulkScheduleRequestDto { categoryId: string; siteId: string | null; templateId: string; name: string; trigger: Trigger; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number; lastCompletedOn: string | null; dryRun: boolean }
export interface BulkScheduleItemDto { assetId: string; assetName: string; outcome: "created" | "exists" | "meter_required"; message: string | null }
export interface BulkScheduleResultDto { created: number; skipped: number; items: BulkScheduleItemDto[]; dryRun: boolean }
// GET /schedules/options?assetId= or ?categoryId= : what the form needs that the asset list doesn't carry. With categoryId, assetId/siteTimeZoneId/latestMeter are null.
export interface ScheduleTemplateOptionDto { id: string; name: string; publishedVersion: number }
export interface ScheduleOptionsDto { categoryId: string; categoryName: string; meterType: string; assetId: string | null; siteTimeZoneId: string | null; latestMeter: number | null; templates: ScheduleTemplateOptionDto[] }

export interface CreateAssetDto { name: string; siteId: string; categoryId: string; location: string | null; make: string | null; model: string | null; serialNumber: string | null; criticality: string; installDate: string | null; warrantyExpiry: string | null; bindTagId: string | null; parentAssetId: string | null; initialMeter?: number | null }
