import type * as T from "./types";
import type { Api } from "./client";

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
    a.compliance = "Compliant"; a.lastServiceAt = result.recordedAt; a.nextDueAt = daysAgo(-36); if (dto.readings[0]) a.meter = dto.readings[0].value;
    logs.unshift({ logId: result.logId, recordedAt: result.recordedAt, capturedAt: dto.capturedAt, technicianName: "Ruwan Weerasinghe", templateName: "500-hour service", templateVersion: 1, supersedesLogId: null,
      responses: dto.responses.map((r) => { const it = template.items.find((i) => i.id === r.itemId)!; return { prompt: it.prompt, type: it.type, bool: r.bool, numeric: r.numeric, text: r.text, outOfTolerance: it.type === "numeric" && r.numeric != null && ((it.min != null && r.numeric < it.min) || (it.max != null && r.numeric > it.max)) }; }),
      readings: dto.readings, attachments: dto.attachments.map((x) => ({ id: x.clientRef, url: "#", sha256: x.sha256, capturedAt: x.capturedAt, received: true })), notes: dto.notes });
    return result;
  },
  async uploadBlob() { await wait(300); },
  async confirmAttachment() { await wait(100); },
  async meta() { return { sites: [{ id: id("11"), name: "Colombo", timeZoneId: "Asia/Colombo" }, { id: id("12"), name: "Bentota", timeZoneId: "Asia/Colombo" }], categories: ["Generator", "Chiller / HVAC", "Lift", "Vehicle", "Fire equipment", "Pump"].map((n, i) => ({ id: id(String(31 + i)), name: n, meterType: ["Hours", "Hours", "Cycles", "Kilometres", "None", "Hours"][i] })) }; },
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
  async templates() { return [{ id: template.templateId, name: template.name, versions: [{ dto: template, published: true, frozen: true }] }]; },
};
