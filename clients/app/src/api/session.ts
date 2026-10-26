import type { SessionDto } from "./types";

const SESSION_KEY = "al.session";

export function getSession(): SessionDto | null {
  try { const s = localStorage.getItem(SESSION_KEY); if (!s) return null; const p = JSON.parse(s) as SessionDto; return new Date(p.expiresAt) > new Date() ? p : null; } catch { return null; }
}
export function setSession(s: SessionDto | null) { if (s) localStorage.setItem(SESSION_KEY, JSON.stringify(s)); else localStorage.removeItem(SESSION_KEY); }
