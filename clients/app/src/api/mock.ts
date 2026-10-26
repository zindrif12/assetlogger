import type * as T from "./types";
import type { Api } from "./client";
import { ApiError } from "./errors";
import { SCHEDULE_ERROR_TEXT, todayIn, usesMeter, usesTime } from "../lib/schedules";

// A faithful stand-in for the API: same DTOs, same idempotency and validation behaviour, no server.
const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));
const T0 = "019930a0-0000-7000-8000-";
const id = (n: string) => `${T0}${n.padStart(12, "0")}`;

const template: T.TemplateVersionDto = {
  id: id("71"), templateId: id("61"), name: "500-hour service", version: 1,
  items: [
    { id: id("81"), sequence: 1, prompt: "Oil level within marks?", type: "bool", mandatory: true, min: null, max: null, choices: [], mapsTo: null },
    { id: id("82"), sequence: 2, prompt: "Coolant temperature (°C)", type: "numeric", mandatory: true, min: 60, max: 95, choices: [], mapsTo: null },
    { id: id("83"), sequence: 3, prompt: "Photograph belt condition", type: "photo", mandatory: true, min: null, max: null, choices: [], mapsTo: null },
    { id: id("84"), sequence: 4, prompt: "Air filter", type: "choice", mandatory: false, min: null, max: null, choices: ["OK", "Cleaned", "Replaced"], mapsTo: null },
    { id: id("85"), sequence: 5, prompt: "Notes", type: "text", mandatory: false, min: null, max: null, choices: [], mapsTo: null },
  ],
};

type AssetRow = T.AssetListItemDto & { make: string | null; model: string | null; warrantyExpiry: string | null; meter: number | null };
const assets: AssetRow[] = [
  { id: id("41"), name: "Generator 2 · 250 kVA", siteName: "Colombo", categoryName: "Generator", status: "Running", compliance: "Overdue", location: "Basement plant room, left of door", serialNumber: null, lastServiceAt: daysAgo(45), nextDueAt: daysAgo(6), completeness: 70, tagShortCode: "GEN2-DEMO", underWarranty: false, make: "Perkins", model: "1104C-44TAG2", warrantyExpiry: "2024-05-31", meter: 12847 },
  { id: id("42"), name: "Chiller — main", siteName: "Colombo", categoryName: "Chiller / HVAC", status: "Running", compliance: "DueSoon", location: "Rooftop plant deck", serialNumber: "CH-8842-A", lastServiceAt: daysAgo(85), nextDueAt: daysAgo(-5), completeness: 100, tagShortCode: "CHL1-DEMO", underWarranty: true, make: "Carrier", model: "30XA-252", warrantyExpiry: "2027-03-31", meter: 5210 },
  { id: id("43"), name: "Lift — guest tower", siteName: "Colombo", categoryName: "Lift", status: "Running", compliance: "Compliant", location: "Tower A lobby", serialNumber: "OT-77120", lastServiceAt: daysAgo(10), nextDueAt: daysAgo(-20), completeness: 90, tagShortCode: "LFT1-DEMO", underWarranty: false, make: "Otis", model: "Gen2", warrantyExpiry: null, meter: null },
  { id: id("44"), name: "Pool pump 3", siteName: "Colombo", categoryName: "Pump", status: "Running", compliance: "Unscheduled", location: "Pool plant room", serialNumber: "GR-30021", lastServiceAt: null, nextDueAt: null, completeness: 90, tagShortCode: null, underWarranty: false, make: "Grundfos", model: "CR 32", warrantyExpiry: null, meter: 880 },
  { id: id("46"), name: "Fire extinguisher — kitchen", siteName: "Colombo", categoryName: "Fire equipment", status: "Running", compliance: "Unscheduled", location: "Main kitchen, east wall", serialNumber: "FE-0012", lastServiceAt: null, nextDueAt: null, completeness: 80, tagShortCode: null, underWarranty: false, make: null, model: "CO2 5kg", warrantyExpiry: null, meter: null },
  { id: id("45"), name: "Van — WP CAB-9034", siteName: "Bentota", categoryName: "Vehicle", status: "Running", compliance: "Compliant", location: "Bentota depot", serialNumber: "JTF-559012", lastServiceAt: daysAgo(30), nextDueAt: daysAgo(-60), completeness: 90, tagShortCode: null, underWarranty: false, make: "Toyota", model: "HiAce", warrantyExpiry: null, meter: 148200 },
];
const tokens: Record<string, { assetId: string | null; tagId: string; active: boolean }> = {
  GEN02demoTokenAbc123XYZq: { assetId: id("41"), tagId: id("51"), active: true },
  CHL01demoTokenDef456UVWr: { assetId: id("42"), tagId: id("52"), active: true },
  LFT01demoTokenGhi789RSTs: { assetId: id("43"), tagId: id("53"), active: true },
  POOLdemoTokenUnbound0001: { assetId: null, tagId: id("54"), active: true },
  OLDdemoTokenRevoked00001: { assetId: id("41"), tagId: id("59"), active: false },
};
const logs: T.HistoryEntryDto[] = [{
  logId: id("a01"), recordedAt: daysAgo(45), capturedAt: daysAgo(45), technicianName: "Ruwan Weerasinghe", templateName: "500-hour service", templateVersion: 1, supersedesLogId: null,
  responses: [{ prompt: "Oil level within marks?", type: "bool", bool: true, numeric: null, text: null, outOfTolerance: false }, { prompt: "Coolant temperature (°C)", type: "numeric", bool: null, numeric: 84, text: null, outOfTolerance: false }],
  readings: [{ meterType: "Hours", value: 12847 }], attachments: [], notes: null,
}];
const submitted = new Map<string, T.CaptureResultDto>();
let scans = 41, captures = 12;
function daysAgo(n: number) { return new Date(Date.now() - n * 86400000).toISOString(); }

// ---------------- schedules (design note 0001, section 2) ----------------
const SITES = [{ id: id("11"), name: "Colombo", timeZoneId: "Asia/Colombo" }, { id: id("12"), name: "Bentota", timeZoneId: "Asia/Colombo" }];
const CATEGORIES = ["Generator", "Chiller / HVAC", "Lift", "Vehicle", "Fire equipment", "Pump"].map((n, i) => ({ id: id(String(31 + i)), name: n, meterType: ["Hours", "Hours", "Cycles", "Kilometres", "None", "Hours"][i] }));
const catOf = (a: AssetRow) => CATEGORIES.find((c) => c.name === a.categoryName)!;
const siteOf = (a: AssetRow) => SITES.find((x) => x.name === a.siteName)!;
const RATE_PER_DAY: Record<string, number> = { Hours: 8, Cycles: 40, Kilometres: 90 };   // stands in for the usage rate the API derives from recent readings

// Templates a technician could be offered. The draft and the corrective one exist to prove they are never eligible.
const catalog = [
  { id: id("61"), name: "500-hour service", categoryId: id("31"), purpose: "Inspection", isActive: true, publishedVersion: 1 },
  { id: id("62"), name: "Quarterly chiller service", categoryId: id("32"), purpose: "Inspection", isActive: true, publishedVersion: 1 },
  { id: id("63"), name: "Monthly lift check", categoryId: id("33"), purpose: "Inspection", isActive: true, publishedVersion: 2 },
  { id: id("64"), name: "Pump inspection", categoryId: id("36"), purpose: "Inspection", isActive: true, publishedVersion: 1 },
  { id: id("65"), name: "Pump annual overhaul (draft)", categoryId: id("36"), purpose: "Inspection", isActive: true, publishedVersion: 0 },
  { id: id("66"), name: "Van service", categoryId: id("34"), purpose: "Inspection", isActive: true, publishedVersion: 1 },
  { id: id("67"), name: "Generator defect report", categoryId: id("31"), purpose: "Corrective", isActive: true, publishedVersion: 1 },
];
interface SchedRow { id: string; assetId: string; templateId: string; name: string; trigger: T.Trigger; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number; lastCompletedAt: string; lastCompletedMeter: number | null; nextDueAt: string | null; nextDueMeter: number | null; isActive: boolean }
const schedules: SchedRow[] = [
  { id: id("91"), assetId: id("41"), templateId: id("61"), name: "500-h service", trigger: "WhicheverFirst", intervalDays: 90, meterInterval: 500, leadTimeDays: 7, lastCompletedAt: daysAgo(96), lastCompletedMeter: 12347, nextDueAt: daysAgo(6), nextDueMeter: 12847, isActive: true },
  { id: id("92"), assetId: id("42"), templateId: id("62"), name: "Quarterly service", trigger: "Time", intervalDays: 90, meterInterval: null, leadTimeDays: 7, lastCompletedAt: daysAgo(85), lastCompletedMeter: null, nextDueAt: daysAgo(-5), nextDueMeter: null, isActive: true },
  { id: id("93"), assetId: id("43"), templateId: id("63"), name: "Monthly check", trigger: "Time", intervalDays: 30, meterInterval: null, leadTimeDays: 7, lastCompletedAt: daysAgo(10), lastCompletedMeter: null, nextDueAt: daysAgo(-20), nextDueMeter: null, isActive: true },
  { id: id("94"), assetId: id("45"), templateId: id("66"), name: "Service every 10,000 km", trigger: "Meter", intervalDays: null, meterInterval: 10000, leadTimeDays: 14, lastCompletedAt: daysAgo(30), lastCompletedMeter: 143200, nextDueAt: daysAgo(-60), nextDueMeter: 153200, isActive: true },
];

const fail = (code: string): never => { throw new ApiError(422, code, SCHEDULE_ERROR_TEXT[code] ?? code); };
const assetById = (aid: string) => assets.find((a) => a.id === aid);
const meterTypeOf = (a: AssetRow) => catOf(a).meterType;

/** The instant a calendar day starts in a time zone (what the API stores for "last completed on"). */
function startOfDayUtc(ymd: string, tz: string): string {
  const guess = new Date(`${ymd}T00:00:00Z`).getTime();
  const p = Object.fromEntries(new Intl.DateTimeFormat("en-GB", { timeZone: tz, hourCycle: "h23", year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric", second: "numeric" }).formatToParts(new Date(guess)).map((x) => [x.type, Number(x.value)]));
  return new Date(guess - (Date.UTC(p.year, p.month - 1, p.day, p.hour, p.minute, p.second) - guess)).toISOString();
}

function advance(r: SchedRow, completedAt: string, meter: number | null, rate: number | undefined) {
  r.lastCompletedAt = completedAt; r.lastCompletedMeter = meter; r.nextDueAt = null; r.nextDueMeter = null;
  if (usesTime(r.trigger)) r.nextDueAt = new Date(new Date(completedAt).getTime() + r.intervalDays! * 86400000).toISOString();
  if (usesMeter(r.trigger)) {
    r.nextDueMeter = meter! + r.meterInterval!;
    const days = rate ? r.meterInterval! / rate : null;
    if (days != null && days <= 3650) { const proj = new Date(new Date(completedAt).getTime() + days * 86400000).toISOString(); if (!r.nextDueAt || proj < r.nextDueAt) r.nextDueAt = proj; }
  }
}

function complianceOf(r: SchedRow, a: AssetRow): T.ComplianceDto {
  if (!r.isActive) return { status: "Unscheduled", driverName: null, daysUntilDue: null, nextDueAt: null, nextDueMeter: null };
  const now = Date.now(), days = r.nextDueAt ? Math.floor((new Date(r.nextDueAt).getTime() - now) / 86400000) : null;
  const overdue = (r.nextDueAt != null && new Date(r.nextDueAt).getTime() < now) || (r.nextDueMeter != null && a.meter != null && a.meter >= r.nextDueMeter);
  const soon = (days != null && days <= r.leadTimeDays) || (r.nextDueMeter != null && a.meter != null && r.nextDueMeter - a.meter <= 0.1 * (r.meterInterval ?? 0));
  return { status: overdue ? "Overdue" : soon ? "DueSoon" : "Compliant", driverName: r.name, daysUntilDue: days, nextDueAt: r.nextDueAt, nextDueMeter: r.nextDueMeter };
}

/** An asset's board status is the worst of its active schedules (compliance is computed, never stored). */
function refreshAsset(a: AssetRow) {
  const mine = schedules.filter((x) => x.assetId === a.id && x.isActive);
  const rank: Record<T.Compliance, number> = { Unscheduled: 0, Compliant: 1, DueSoon: 2, Overdue: 3 };
  a.compliance = mine.reduce<T.Compliance>((w, x) => { const c = complianceOf(x, a).status; return rank[c] > rank[w] ? c : w; }, mine.length ? "Compliant" : "Unscheduled");
  a.nextDueAt = mine.map((x) => x.nextDueAt).filter((x): x is string => !!x).sort()[0] ?? null;
}
assets.forEach(refreshAsset);

function scheduleDto(r: SchedRow): T.ScheduleDto {
  const a = assetById(r.assetId)!;
  return { id: r.id, assetId: a.id, assetName: a.name, siteName: a.siteName, templateId: r.templateId, templateName: catalog.find((t) => t.id === r.templateId)!.name, name: r.name, trigger: r.trigger,
    intervalDays: r.intervalDays, meterType: meterTypeOf(a), meterInterval: r.meterInterval, leadTimeDays: r.leadTimeDays, lastCompletedAt: r.lastCompletedAt, lastCompletedMeter: r.lastCompletedMeter,
    nextDueAt: r.nextDueAt, nextDueMeter: r.nextDueMeter, isActive: r.isActive, compliance: complianceOf(r, a) };
}

/** Field rules shared by create, edit and bulk, in the order the API checks them. `meterType` is the category's: the client never sends it. */
function checkRule(d: { templateId: string; name: string; trigger: string; intervalDays: number | null; meterInterval: number | null; leadTimeDays: number }, categoryId: string, meterType: string) {
  if (!d.name?.trim() || !["Time", "Meter", "WhicheverFirst"].includes(d.trigger)) fail("validation.required");
  const t = catalog.find((x) => x.id === d.templateId); if (!t) fail("template.not_found");
  if (t!.categoryId !== categoryId || t!.purpose !== "Inspection" || !t!.isActive) fail("schedule.template_mismatch");
  if (t!.publishedVersion < 1) fail("schedule.template_unpublished");
  const tr = d.trigger as T.Trigger;
  if (usesTime(tr) && !(d.intervalDays != null && d.intervalDays > 0)) fail("schedule.interval_days");
  if (usesMeter(tr)) { if (!(d.meterInterval != null && d.meterInterval > 0)) fail("schedule.meter_interval"); if (meterType === "None") fail("schedule.meter_type"); }
  if (!(d.leadTimeDays >= 0 && d.leadTimeDays <= 90)) fail("schedule.lead_time");
}
const hasActive = (assetId: string, templateId: string, exceptId?: string) => schedules.some((x) => x.isActive && x.assetId === assetId && x.templateId === templateId && x.id !== exceptId);

function upsert(dto: T.ScheduleRequestDto, existing?: SchedRow): SchedRow {
  const a = assetById(dto.assetId); if (!a) fail("asset.not_found");
  checkRule(dto, catOf(a!).id, meterTypeOf(a!));
  const tz = siteOf(a!).timeZoneId, today = todayIn(tz);
  if (dto.lastCompletedOn && dto.lastCompletedOn > today) fail("schedule.baseline_future");
  const meter = usesMeter(dto.trigger) ? (dto.lastCompletedMeter ?? a!.meter) : null;
  if (usesMeter(dto.trigger) && meter == null) fail("schedule.meter_required");
  if (hasActive(a!.id, dto.templateId, existing?.id)) fail("schedule.duplicate");
  const row: SchedRow = existing ?? { id: crypto.randomUUID(), assetId: a!.id, templateId: dto.templateId, name: "", trigger: dto.trigger, intervalDays: null, meterInterval: null, leadTimeDays: 7, lastCompletedAt: "", lastCompletedMeter: null, nextDueAt: null, nextDueMeter: null, isActive: true };
  Object.assign(row, { templateId: dto.templateId, name: dto.name.trim(), trigger: dto.trigger, intervalDays: usesTime(dto.trigger) ? dto.intervalDays : null, meterInterval: usesMeter(dto.trigger) ? dto.meterInterval : null, leadTimeDays: dto.leadTimeDays });
  advance(row, startOfDayUtc(dto.lastCompletedOn ?? today, tz), meter, RATE_PER_DAY[meterTypeOf(a!)]);
  if (!existing) schedules.push(row);
  refreshAsset(a!);
  return row;
}

function eligibleTemplates(categoryId: string) {
  return catalog.filter((t) => t.categoryId === categoryId && t.isActive && t.purpose === "Inspection" && t.publishedVersion >= 1).map((t) => ({ id: t.id, name: t.name, publishedVersion: t.publishedVersion }));
}

export const mockApi: Api = {
  async scan(token) {
    await wait(250); scans++;
    const t = tokens[token];
    if (!t) return { outcome: "not_found", asset: null, compliance: null, template: null, documents: [], latestMeter: null, latestMeterType: null, maxPlausibleIncrease: null, message: "This code isn't recognised." };
    if (!t.active) return { outcome: "revoked", asset: null, compliance: null, template: null, documents: [], latestMeter: null, latestMeterType: null, maxPlausibleIncrease: null, message: "This label was replaced. Search for the asset instead." };
    if (!t.assetId) return { outcome: "unbound", asset: null, compliance: null, template: null, documents: [], latestMeter: null, latestMeterType: null, maxPlausibleIncrease: null, message: t.tagId };
    const a = assets.find((x) => x.id === t.assetId)!;
    return {
      outcome: "resolved",
      asset: { id: a.id, name: a.name, location: a.location, siteName: a.siteName, categoryName: a.categoryName, make: a.make, model: a.model, serialNumber: a.serialNumber, completenessPercent: a.completeness, lastServiceAt: a.lastServiceAt, lastServiceBy: a.lastServiceAt ? "Ruwan W." : null, underWarranty: a.underWarranty, warrantyExpiry: a.warrantyExpiry, status: a.status },
      compliance: { status: a.compliance, driverName: "500-h service", daysUntilDue: a.nextDueAt ? Math.round((new Date(a.nextDueAt).getTime() - Date.now()) / 86400000) : null, nextDueAt: a.nextDueAt, nextDueMeter: a.meter ? a.meter + 500 : null },
      template, latestMeter: a.meter, latestMeterType: a.meter ? "Hours" : null, maxPlausibleIncrease: 600, message: null,
      documents: [
        { id: "d1", title: "Operator manual", contentType: "application/pdf", sizeBytes: 4_200_000, offline: true, url: "#" },
        { id: "d2", title: "Wiring diagram", contentType: "application/pdf", sizeBytes: 800_000, offline: false, url: "#" },
        { id: "d3", title: "500-h service procedure", contentType: "application/pdf", sizeBytes: 1_100_000, offline: true, url: "#" },
      ],
    };
  },
  async loginPin(_email, pin) { await wait(200); if (pin !== "2468") throw Object.assign(new Error("Wrong PIN"), { status: 401 }); return { accessToken: "mock", expiresAt: daysAgo(-1), userId: id("22"), fullName: "Ruwan Weerasinghe", role: "Technician", tenantId: id("1") } as T.SessionDto & { email?: string }; },
  async login(email, password) { await wait(200); if (password !== "Admin123!") throw Object.assign(new Error("Wrong password"), { status: 401 }); return { accessToken: "mock", expiresAt: daysAgo(-1), userId: id("21"), fullName: email, role: "Admin", tenantId: id("1") }; },
  async submitCapture(dto) {
    await wait(600);
    const existing = submitted.get(dto.submissionId);
    if (existing) return { ...existing, alreadyExisted: true, uploads: [] };   // idempotency: retry returns the original
    const a = assets.find((x) => x.id === dto.assetId)!;
    for (const r of dto.readings) if (a.meter != null && r.value < a.meter) throw Object.assign(new Error("Meter reading below previous"), { status: 422, problems: [{ code: "reading.decreasing", message: `${r.value} is below the previous reading of ${a.meter}.`, itemId: null }] });
    const result: T.CaptureResultDto = { logId: crypto.randomUUID(), alreadyExisted: false, recordedAt: new Date().toISOString(), compliance: { status: "Compliant", driverName: "500-h service", daysUntilDue: 36, nextDueAt: daysAgo(-36), nextDueMeter: (dto.readings[0]?.value ?? 0) + 500 },
      uploads: dto.attachments.map((x) => ({ clientRef: x.clientRef, attachmentId: crypto.randomUUID(), putUrl: "mock://upload", blobKey: `mock/${x.clientRef}` })) };
    submitted.set(dto.submissionId, result); captures++;
    a.lastServiceAt = result.recordedAt; if (dto.readings[0]) a.meter = dto.readings[0].value;
    for (const s of schedules) if (s.isActive && s.assetId === a.id && s.templateId === template.templateId) advance(s, result.recordedAt, usesMeter(s.trigger) ? a.meter : null, RATE_PER_DAY[meterTypeOf(a)]);   // a completed inspection restarts its schedule
    refreshAsset(a);
    logs.unshift({ logId: result.logId, recordedAt: result.recordedAt, capturedAt: dto.capturedAt, technicianName: "Ruwan Weerasinghe", templateName: "500-hour service", templateVersion: 1, supersedesLogId: null,
      responses: dto.responses.map((r) => { const it = template.items.find((i) => i.id === r.itemId)!; return { prompt: it.prompt, type: it.type, bool: r.bool, numeric: r.numeric, text: r.text, outOfTolerance: it.type === "numeric" && r.numeric != null && ((it.min != null && r.numeric < it.min) || (it.max != null && r.numeric > it.max)) }; }),
      readings: dto.readings, attachments: dto.attachments.map((x) => ({ id: x.clientRef, url: "#", sha256: x.sha256, capturedAt: x.capturedAt, received: true })), notes: dto.notes });
    return result;
  },
  async uploadBlob() { await wait(300); },
  async confirmAttachment() { await wait(100); },
  async meta() { return { sites: SITES, categories: CATEGORIES }; },
  async assets(q) { await wait(150); const s = (q ?? "").toLowerCase(); return assets.filter((a) => !s || a.name.toLowerCase().includes(s) || (a.serialNumber ?? "").toLowerCase().includes(s)); },
  async createAsset(dto) { await wait(300); const nid = crypto.randomUUID(); assets.push({ id: nid, name: dto.name, siteName: "Colombo", categoryName: "Generator", status: "Running", compliance: "Unscheduled", location: dto.location, serialNumber: dto.serialNumber, lastServiceAt: null, nextDueAt: null, completeness: 60, tagShortCode: dto.bindTagId ? "POOL-0001" : null, underWarranty: false, make: dto.make, model: dto.model, warrantyExpiry: dto.warrantyExpiry, meter: dto.initialMeter ?? null }); if (dto.bindTagId) tokens.POOLdemoTokenUnbound0001.assetId = nid; return { id: nid }; },
  async importAssets(csv, dryRun) { await wait(400); const rows = csv.trim().split("\n").length - 1; return { created: rows, skipped: 0, errors: [], dryRun }; },
  async history(assetId) { await wait(200); return assetId === id("41") || logs.length > 1 ? logs : []; },
  async dashboard() { await wait(250); return { assetsTagged: assets.filter((a) => a.tagShortCode).length, assetsTotal: assets.length, dueThisWeek: assets.filter((a) => a.compliance === "DueSoon").length, overdue: assets.filter((a) => a.compliance === "Overdue").length, unscheduled: assets.filter((a) => a.compliance === "Unscheduled").length, downtimeCostQuarter: 1_240_000, scansThisWeek: scans, capturesThisWeek: captures, assets, warrantyAlerts: [{ assetId: id("42"), assetName: "Chiller — main", warrantyExpiry: "2027-03-31", reason: "Open defect on an asset still under warranty — consider a claim before paying for a repair." }] }; },
  async tags(unbound) { await wait(150); return Object.entries(tokens).filter(([, v]) => v.active && (!unbound || !v.assetId)).map(([tok, v]) => ({ id: v.tagId, token: tok, shortCode: tok.slice(0, 4).toUpperCase() + "-" + tok.slice(-4).toUpperCase(), scanUrl: `${location.origin}/t/${tok}`, assetId: v.assetId, active: v.active, qrPngBase64: "" })); },
  async issueTags(quantity, assetId) { await wait(300); const out: T.TagDto[] = []; for (let i = 0; i < quantity; i++) { const tok = crypto.randomUUID().replace(/-/g, "").slice(0, 22); tokens[tok] = { assetId, tagId: crypto.randomUUID(), active: true }; out.push({ id: tokens[tok].tagId, token: tok, shortCode: tok.slice(0, 4).toUpperCase() + "-" + tok.slice(4, 8).toUpperCase(), scanUrl: `${location.origin}/t/${tok}`, assetId, active: true, qrPngBase64: "" }); } return { batchId: crypto.randomUUID(), tags: out }; },
  async revokeTag(tagId, reissue) { await wait(200); const e = Object.entries(tokens).find(([, v]) => v.tagId === tagId); if (e) e[1].active = false; return { revoked: tagId, replacement: reissue && e ? (await mockApi.issueTags(1, e[1].assetId)).tags[0] : null }; },
  async exportHistory() { await wait(300); const csv = ["recorded,asset,technician,meter", ...logs.map((l) => `${l.recordedAt},Generator 2,${l.technicianName},${l.readings[0]?.value ?? ""}`)].join("\n");
    return { blob: new Blob([csv], { type: "text/csv" }), filename: "service-history-demo.csv" }; },   // no xlsx writer in the browser: demo CSV
  async schedules(f = {}) {
    await wait(200);
    return schedules.filter((s) => (f.includeInactive || s.isActive) && (!f.assetId || s.assetId === f.assetId)
      && (!f.categoryId || catOf(assetById(s.assetId)!).id === f.categoryId) && (!f.siteId || siteOf(assetById(s.assetId)!).id === f.siteId))
      .map(scheduleDto).sort((a, b) => a.assetName.localeCompare(b.assetName) || a.name.localeCompare(b.name));
  },
  async scheduleOptions(q) {
    await wait(120);
    if ("assetId" in q) {
      const a = assetById(q.assetId); if (!a) fail("asset.not_found");
      const c = catOf(a!);
      return { categoryId: c.id, categoryName: c.name, meterType: c.meterType, assetId: a!.id, siteTimeZoneId: siteOf(a!).timeZoneId, latestMeter: a!.meter, templates: eligibleTemplates(c.id) };
    }
    const c = CATEGORIES.find((x) => x.id === q.categoryId); if (!c) fail("category.not_found");
    return { categoryId: c!.id, categoryName: c!.name, meterType: c!.meterType, assetId: null, siteTimeZoneId: null, latestMeter: null, templates: eligibleTemplates(c!.id) };
  },
  async createSchedule(dto) { await wait(300); return scheduleDto(upsert(dto)); },
  async updateSchedule(sid, dto) {
    await wait(300);
    const row = schedules.find((x) => x.id === sid); if (!row) fail("schedule.not_found");
    if (dto.assetId !== row!.assetId) fail("schedule.asset_immutable");
    return scheduleDto(upsert(dto, row));
  },
  async deactivateSchedule(sid) {
    await wait(200);
    const row = schedules.find((x) => x.id === sid); if (!row) fail("schedule.not_found");
    row!.isActive = false; refreshAsset(assetById(row!.assetId)!);
  },
  async bulkSchedules(dto) {
    await wait(400);
    const cat = CATEGORIES.find((c) => c.id === dto.categoryId); if (!cat) fail("category.not_found");
    const inScope = assets.filter((a) => catOf(a).id === cat!.id && (!dto.siteId || siteOf(a).id === dto.siteId));
    if (inScope.length > 1000) fail("validation.required");
    checkRule(dto, cat!.id, cat!.meterType);
    const items: T.BulkScheduleItemDto[] = []; let created = 0, skipped = 0;
    for (const a of inScope) {
      if (hasActive(a.id, dto.templateId)) { skipped++; items.push({ assetId: a.id, assetName: a.name, outcome: "exists", message: "Already has this schedule." }); continue; }
      if (usesMeter(dto.trigger) && a.meter == null) { skipped++; items.push({ assetId: a.id, assetName: a.name, outcome: "meter_required", message: "No meter reading on file. Add a schedule on this asset and enter one." }); continue; }
      if (dto.lastCompletedOn && dto.lastCompletedOn > todayIn(siteOf(a).timeZoneId)) fail("schedule.baseline_future");
      if (!dto.dryRun) upsert({ ...dto, assetId: a.id, lastCompletedMeter: null });
      created++; items.push({ assetId: a.id, assetName: a.name, outcome: "created", message: null });
    }
    return { created, skipped, items, dryRun: dto.dryRun };
  },
  async templates() { return [{ id: template.templateId, name: template.name, versions: [{ dto: template, published: true, frozen: true }] }]; },
};
