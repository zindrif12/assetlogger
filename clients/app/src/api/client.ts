import type * as T from "./types";
import { mockApi } from "./mock";

export const MOCK = import.meta.env.VITE_MOCK === "1";
const SESSION_KEY = "al.session";

export class ApiError extends Error {
  constructor(public status: number, public code: string | null, message: string, public problems: T.ProblemItemDto[] = []) { super(message); }
}

export function getSession(): T.SessionDto | null {
  try { const s = localStorage.getItem(SESSION_KEY); if (!s) return null; const p = JSON.parse(s) as T.SessionDto; return new Date(p.expiresAt) > new Date() ? p : null; } catch { return null; }
}
// Mirrors the API's "register" policy (Program.cs): who may register assets and bind tags.
export const REGISTER_ROLES = ["Admin", "OpsManager", "Supervisor"];
export const canRegister = (s: T.SessionDto | null) => !!s && REGISTER_ROLES.includes(s.role);

export function setSession(s: T.SessionDto | null) { if (s) localStorage.setItem(SESSION_KEY, JSON.stringify(s)); else localStorage.removeItem(SESSION_KEY); }

// `accept`: non-2xx statuses whose JSON body is a normal result for this route (e.g. 404/410 ScanContextDto), not an error.
async function request<TRes>(method: string, path: string, body?: unknown, opts: { correlationId?: string; raw?: boolean; contentType?: string; accept?: number[] } = {}): Promise<TRes> {
  const headers: Record<string, string> = {};
  const s = getSession(); if (s) headers.Authorization = `Bearer ${s.accessToken}`;
  if (opts.correlationId) headers["X-Correlation-Id"] = opts.correlationId;
  let payload: BodyInit | undefined;
  if (body !== undefined) { if (opts.raw) { payload = body as BodyInit; headers["Content-Type"] = opts.contentType ?? "application/octet-stream"; } else { payload = JSON.stringify(body); headers["Content-Type"] = "application/json"; } }
  const res = await fetch(path, { method, headers, body: payload });
  if (res.status === 204) return undefined as TRes;
  const text = await res.text();
  const json = text ? JSON.parse(text) : null;
  if (!res.ok && json !== null && opts.accept?.includes(res.status)) return json as TRes;
  if (!res.ok) throw new ApiError(res.status, json?.code ?? null, json?.detail ?? json?.title ?? `HTTP ${res.status}`, json?.problems ?? []);
  return json as TRes;
}

// Binary downloads (reports) need the bearer token too, so they are fetched rather than linked.
async function download(path: string): Promise<{ blob: Blob; filename: string }> {
  const s = getSession();
  const res = await fetch(path, { headers: s ? { Authorization: `Bearer ${s.accessToken}` } : {} });
  if (!res.ok) throw new ApiError(res.status, null, res.status === 401 ? "Your session has expired. Sign in again." : `Download failed (HTTP ${res.status})`);
  const cd = res.headers.get("Content-Disposition") ?? "";
  const filename = decodeURIComponent(/filename\*=UTF-8''([^;]+)/i.exec(cd)?.[1] ?? /filename="?([^";]+)"?/i.exec(cd)?.[1] ?? path.split("/").pop() ?? "download");
  return { blob: await res.blob(), filename };
}

export const scanPath = (token: string) => `/api/v1/scan/${encodeURIComponent(token)}`;

const real = {
  // 404 not_found and 410 revoked/suspended carry a ScanContextDto: the tag is answered, just not with an asset.
  scan: (token: string) => request<T.ScanContextDto>("GET", scanPath(token), undefined, { accept: [404, 410] }),
  loginPin: (email: string, pin: string) => request<T.SessionDto>("POST", "/api/v1/auth/pin", { email, pin }),
  login: (email: string, password: string) => request<T.SessionDto>("POST", "/api/v1/auth/session", { email, password }),
  submitCapture: (dto: T.CaptureRequestDto) => request<T.CaptureResultDto>("POST", "/api/v1/captures", dto, { correlationId: dto.correlationId ?? undefined }),
  uploadBlob: async (putUrl: string, blob: Blob) => { const r = await fetch(putUrl, { method: "PUT", body: blob, headers: { "Content-Type": blob.type } }); if (!r.ok) throw new ApiError(r.status, null, "Upload failed"); },
  confirmAttachment: (logId: string, attachmentId: string, sha256: string) => request<void>("POST", `/api/v1/captures/${logId}/attachments/confirm`, { attachmentId, sha256 }),
  meta: () => request<T.MetaDto>("GET", "/api/v1/meta"),
  assets: (q?: string) => request<T.AssetListItemDto[]>("GET", `/api/v1/assets${q ? `?q=${encodeURIComponent(q)}` : ""}`),
  createAsset: (dto: T.CreateAssetDto) => request<{ id: string }>("POST", "/api/v1/assets", dto),
  importAssets: (csv: string, dryRun: boolean) => request<T.ImportResultDto>("POST", `/api/v1/assets/import?dryRun=${dryRun}`, csv, { raw: true, contentType: "text/csv" }),
  history: (assetId: string) => request<T.HistoryEntryDto[]>("GET", `/api/v1/assets/${assetId}/history`),
  dashboard: () => request<T.DashboardDto>("GET", "/api/v1/dashboard"),
  tags: (unbound?: boolean) => request<T.TagDto[]>("GET", `/api/v1/tags${unbound ? "?unbound=true" : ""}`),
  issueTags: (quantity: number, assetId: string | null) => request<{ batchId: string; tags: T.TagDto[] }>("POST", "/api/v1/tags/batches", { quantity, assetId }),
  revokeTag: (id: string, reissue: boolean) => request<{ revoked: string; replacement: T.TagDto | null }>("POST", `/api/v1/tags/${id}/revoke?reissue=${reissue}`),
  templates: () => request<unknown[]>("GET", "/api/v1/templates"),
  exportHistory: () => download("/api/v1/reports/history.xlsx"),
};

export type Api = typeof real;
export const api: Api = MOCK ? mockApi : real;
