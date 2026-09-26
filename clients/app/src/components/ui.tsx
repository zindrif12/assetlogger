import { useEffect, useRef, useState } from "react";
import type { Compliance, TemplateItemDto } from "../api/types";

export function Pill({ status, label }: { status: Compliance | "gray"; label?: string }) {
  const text = label ?? ({ Compliant: "Compliant", DueSoon: "Due soon", Overdue: "Overdue", Unscheduled: "Unscheduled", gray: "" } as Record<string, string>)[status];
  return <span className={`pill ${status}`}><i /> {text}</span>;
}

export const Icon = ({ n, s = 18 }: { n: "cam" | "wifi" | "off" | "doc" | "chk" | "warn" | "back" | "queue" | "search" | "tag" | "grid" | "plus" | "x"; s?: number }) => {
  const p: Record<string, JSX.Element> = {
    cam: <><path d="M4 8h3l2-3h6l2 3h3v11H4z" /><circle cx="12" cy="13" r="3.5" /></>,
    wifi: <><path d="M2 8.5a15 15 0 0 1 20 0M5.5 12a10 10 0 0 1 13 0M9 15.5a5 5 0 0 1 6 0" /><circle cx="12" cy="19" r="1" fill="currentColor" /></>,
    off: <><path d="M2 8.5a15 15 0 0 1 20 0M9 15.5a5 5 0 0 1 6 0M3 3l18 18" /></>,
    doc: <><path d="M6 3h8l4 4v14H6z" /><path d="M14 3v4h4M9 12h6M9 16h6" /></>,
    chk: <path d="M5 12l5 5L20 7" />,
    warn: <><path d="M12 3l10 18H2z" /><path d="M12 10v5M12 18v.5" /></>,
    back: <path d="M15 5l-7 7 7 7" />,
    queue: <><path d="M4 6h16M4 12h16M4 18h10" /></>,
    search: <><circle cx="11" cy="11" r="6" /><path d="M20 20l-4.5-4.5" /></>,
    tag: <><rect x="4" y="4" width="7" height="7" rx="1" /><rect x="13" y="4" width="7" height="7" rx="1" /><rect x="4" y="13" width="7" height="7" rx="1" /><path d="M13 13h3v3h-3zM17 17h3v3h-3z" /></>,
    grid: <><rect x="3" y="3" width="8" height="8" rx="1.5" /><rect x="13" y="3" width="8" height="8" rx="1.5" /><rect x="3" y="13" width="8" height="8" rx="1.5" /><rect x="13" y="13" width="8" height="8" rx="1.5" /></>,
    plus: <path d="M12 5v14M5 12h14" />,
    x: <path d="M6 6l12 12M18 6L6 18" />,
  };
  return <svg width={s} height={s} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden>{p[n]}</svg>;
};

export function Toast({ msg }: { msg: string | null }) { return msg ? <div className="toast">{msg}</div> : null; }

/** Hold for 700 ms to submit: prevents pocket-taps and gloved mis-taps from committing evidence. */
export function HoldButton({ label, onDone, disabled }: { label: string; onDone: () => void; disabled?: boolean }) {
  const [p, setP] = useState(0); const t = useRef<number | null>(null); const start = useRef(0);
  const stop = () => { if (t.current) cancelAnimationFrame(t.current); t.current = null; setP(0); };
  const begin = () => {
    if (disabled) return; start.current = performance.now();
    const tick = () => { const v = Math.min(1, (performance.now() - start.current) / 700); setP(v); if (v >= 1) { stop(); onDone(); } else t.current = requestAnimationFrame(tick); };
    t.current = requestAnimationFrame(tick);
  };
  return (
    <button className="btn accent hold" disabled={disabled} onPointerDown={begin} onPointerUp={stop} onPointerLeave={stop} onPointerCancel={stop} onContextMenu={(e) => e.preventDefault()}>
      <div className="fill" style={{ width: `${p * 100}%` }} /><span>{p > 0 ? "Keep holding…" : label}</span>
    </button>
  );
}

// ---------------- Checklist renderer: the template JSON is the source of truth, the UI is derived ----------------
export type Answer = { bool?: boolean | null; numeric?: number | null; text?: string | null; photos?: { clientRef: string; url: string; capturedAt: string }[] };
export type Answers = Record<string, Answer>;

export function isAnswered(item: TemplateItemDto, a: Answer | undefined) {
  if (!a) return false;
  switch (item.type) {
    case "bool": return a.bool != null;
    case "numeric": return a.numeric != null && !Number.isNaN(a.numeric);
    case "choice": case "text": return !!a.text?.trim();
    case "photo": return (a.photos?.length ?? 0) > 0;
  }
}
export function outOfTolerance(item: TemplateItemDto, a: Answer | undefined) {
  return item.type === "numeric" && a?.numeric != null && ((item.min != null && a.numeric < item.min) || (item.max != null && a.numeric > item.max));
}

export function ChecklistItemView({ item, answer, onChange, onPhoto }: { item: TemplateItemDto; answer: Answer | undefined; onChange: (a: Answer) => void; onPhoto: (f: File) => void }) {
  const oot = outOfTolerance(item, answer);
  return (
    <div className="qitem">
      <div className="qh"><span className="qn">{String(item.sequence).padStart(2, "0")}</span><span className="qp">{item.prompt}{item.mandatory && <span className="req">*</span>}</span></div>
      <div className="qbody">
        {item.type === "bool" && (
          <div className="seg">
            <button className={answer?.bool === true ? "on yes" : ""} onClick={() => onChange({ ...answer, bool: true })}>Yes</button>
            <button className={answer?.bool === false ? "on no" : ""} onClick={() => onChange({ ...answer, bool: false })}>No</button>
          </div>
        )}
        {item.type === "numeric" && (
          <>
            <input className={`input num ${oot ? "bad" : answer?.numeric != null ? "ok" : ""}`} inputMode="decimal" placeholder={item.min != null && item.max != null ? `${item.min} – ${item.max}` : ""}
              value={answer?.numeric ?? ""} onChange={(e) => onChange({ ...answer, numeric: e.target.value === "" ? null : Number(e.target.value) })} />
            {oot ? <div className="hint bad">Outside the {item.min}–{item.max} range — will be flagged, not blocked.</div>
              : item.min != null || item.max != null ? <div className="hint">Expected {item.min ?? "…"} – {item.max ?? "…"}</div> : null}
          </>
        )}
        {item.type === "choice" && (
          <div className="seg">{item.choices.map((c) => <button key={c} className={answer?.text === c ? "on" : ""} onClick={() => onChange({ ...answer, text: c })}>{c}</button>)}</div>
        )}
        {item.type === "text" && <textarea className="input" placeholder="Optional…" value={answer?.text ?? ""} onChange={(e) => onChange({ ...answer, text: e.target.value })} />}
        {item.type === "photo" && (
          <>
            <label className="photo-btn"><Icon n="cam" /> {answer?.photos?.length ? "Add another photo" : "Take photo"}
              <input type="file" accept="image/*" capture="environment" hidden onChange={(e) => { const f = e.target.files?.[0]; if (f) onPhoto(f); e.target.value = ""; }} />
            </label>
            {!!answer?.photos?.length && <div className="shots">{answer.photos.map((p) => <div key={p.clientRef} className="shot"><img src={p.url} alt="" /><div className="ts">{new Date(p.capturedAt).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}</div></div>)}</div>}
            <div className="hint">Compressed on the phone to ~400 KB. Time-stamped and hashed on capture.</div>
          </>
        )}
      </div>
    </div>
  );
}

export function useOnline() { const [on, setOn] = useState(navigator.onLine); useEffect(() => { const a = () => setOn(true), b = () => setOn(false); addEventListener("online", a); addEventListener("offline", b); return () => { removeEventListener("online", a); removeEventListener("offline", b); }; }, []); return on; }
export const fmtDate = (s: string | null | undefined) => (s ? new Date(s).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" }) : "—");
export const fmtRel = (s: string | null | undefined) => { if (!s) return "never"; const d = Math.round((Date.now() - new Date(s).getTime()) / 86400000); return d === 0 ? "today" : d === 1 ? "yesterday" : d > 0 ? `${d} days ago` : `in ${-d} days`; };
