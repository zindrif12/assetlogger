import Dexie, { type Table } from "dexie";
import { api, ApiError, scanPath } from "../api/client";
import type { CaptureRequestDto, CaptureResultDto, ProblemItemDto, ScanContextDto, TemplateVersionDto } from "../api/types";

// ---------------- IndexedDB (§8.2 of the technical design) ----------------
export type QueueState = "draft" | "queued" | "syncing" | "synced" | "failed";
export interface CaptureRecord {
  submissionId: string;              // primary key, generated on device — the idempotency key
  assetId: string; assetName: string; templateVersionId: string; token: string;
  state: QueueState; createdAt: string; capturedAt: string | null; correlationId: string;
  request: CaptureRequestDto | null; result: CaptureResultDto | null;
  problems: ProblemItemDto[]; attempts: number; nextAttemptAt: number; lastError: string | null;
  draft: Record<string, unknown>;    // form state while in draft
}
export interface AttachmentRecord { key: string; submissionId: string; clientRef: string; itemId: string | null; blob: Blob; sha256: string; capturedAt: string; uploaded: boolean; attachmentId: string | null }
export interface TemplateRecord { id: string; template: TemplateVersionDto; cachedAt: number }
export interface AssetContextRecord { token: string; context: ScanContextDto; cachedAt: number }
export interface MetaRecord { key: string; value: string }

class AppDb extends Dexie {
  captures!: Table<CaptureRecord, string>;
  attachments!: Table<AttachmentRecord, string>;
  templates!: Table<TemplateRecord, string>;
  assetContext!: Table<AssetContextRecord, string>;
  meta!: Table<MetaRecord, string>;
  constructor() {
    super("assetlogger");
    this.version(1).stores({ captures: "submissionId, state, nextAttemptAt", attachments: "key, submissionId, uploaded", templates: "id", assetContext: "token", meta: "key" });
  }
}
export const db = new AppDb();

// A revoked or unknown tag must stop working offline too: drop this phone's cached context for it, both the app's
// IndexedDB copy and the service worker's runtime cache ("scan-context" in vite.config.ts), which would otherwise
// keep serving the last 200 for up to 30 days.
export async function forgetScanContext(token: string) {
  await db.assetContext.delete(token);
  try { if ("caches" in window) await (await caches.open("scan-context")).delete(scanPath(token)); } catch { /* no SW cache: nothing to drop */ }
}

export async function requestPersistentStorage() {
  try { if (navigator.storage?.persist) await navigator.storage.persist(); } catch { /* best effort */ }
}
export async function storageUsage(): Promise<{ usedMb: number; quotaMb: number; percent: number } | null> {
  try { const e = await navigator.storage.estimate(); const used = e.usage ?? 0, quota = e.quota ?? 0; return { usedMb: used / 1048576, quotaMb: quota / 1048576, percent: quota ? Math.round((used / quota) * 100) : 0 }; } catch { return null; }
}

// ---------------- photos: compress on device, hash for evidence ----------------
export async function compressImage(file: Blob, maxDim = 1600, targetBytes = 400_000): Promise<Blob> {
  const bmp = await createImageBitmap(file);
  const scale = Math.min(1, maxDim / Math.max(bmp.width, bmp.height));
  const canvas = document.createElement("canvas"); canvas.width = Math.round(bmp.width * scale); canvas.height = Math.round(bmp.height * scale);
  canvas.getContext("2d")!.drawImage(bmp, 0, 0, canvas.width, canvas.height);   // re-encoding via canvas also strips EXIF (GPS etc.)
  let q = 0.85; let out: Blob = await new Promise((r) => canvas.toBlob((b) => r(b!), "image/jpeg", q));
  while (out.size > targetBytes && q > 0.4) { q -= 0.1; out = await new Promise((r) => canvas.toBlob((b) => r(b!), "image/jpeg", q)); }
  return out;
}
export async function sha256Hex(blob: Blob): Promise<string> {
  const buf = await crypto.subtle.digest("SHA-256", await blob.arrayBuffer());
  return Array.from(new Uint8Array(buf)).map((b) => b.toString(16).padStart(2, "0")).join("");
}

// ---------------- sync engine (§8.3): queued → syncing → synced, or failed on a non-retryable 422 ----------------
const listeners = new Set<() => void>();
export function onSyncChange(fn: () => void) { listeners.add(fn); return () => { listeners.delete(fn); }; }
const notify = () => listeners.forEach((l) => l());
let running = false;

export async function enqueue(record: CaptureRecord) {
  await db.captures.put({ ...record, state: "queued", nextAttemptAt: 0 }); notify(); void syncNow();
}

export async function syncNow(): Promise<void> {
  if (running || !navigator.onLine) return;
  running = true;
  try {
    const due = await db.captures.where("state").equals("queued").and((c) => c.nextAttemptAt <= Date.now()).toArray();
    for (const c of due) await syncOne(c);
  } finally { running = false; notify(); }
}

async function syncOne(c: CaptureRecord) {
  if (!c.request) return;
  await db.captures.update(c.submissionId, { state: "syncing" }); notify();
  try {
    const result = await api.submitCapture(c.request);          // idempotent by submissionId: a retry returns the original
    const atts = await db.attachments.where("submissionId").equals(c.submissionId).toArray();
    for (const slot of result.uploads) {
      const a = atts.find((x) => x.clientRef === slot.clientRef || (slot.clientRef === "00000000-0000-0000-0000-000000000000" && !x.uploaded));
      if (!a || a.uploaded) continue;
      await api.uploadBlob(slot.putUrl, a.blob);                 // device → object storage direct; resumable by re-running
      await api.confirmAttachment(result.logId, slot.attachmentId, a.sha256);
      await db.attachments.update(a.key, { uploaded: true, attachmentId: slot.attachmentId });
    }
    await db.captures.update(c.submissionId, { state: "synced", result, lastError: null });
    await db.attachments.where("submissionId").equals(c.submissionId).delete();   // evidence is on the server now; free the phone
  } catch (e) {
    const err = e as ApiError & { problems?: ProblemItemDto[] };
    if (err.status === 422) {                                    // validation: not retryable, needs the technician
      await db.captures.update(c.submissionId, { state: "failed", problems: err.problems ?? [], lastError: err.message });
    } else {                                                     // transport/auth/server: retry forever with capped backoff
      const attempts = c.attempts + 1; const delay = Math.min(5 * 60_000, 2000 * 2 ** Math.min(attempts, 7));
      await db.captures.update(c.submissionId, { state: "queued", attempts, nextAttemptAt: Date.now() + delay, lastError: err.message ?? String(e) });
    }
  }
  notify();
}

export function startSyncLoop() {
  window.addEventListener("online", () => void syncNow());
  setInterval(() => void syncNow(), 30_000);
  void syncNow();
}

export const uuid = () => crypto.randomUUID();
