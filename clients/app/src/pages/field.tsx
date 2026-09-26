import { useEffect, useMemo, useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { api, ApiError, getSession, setSession, MOCK } from "../api/client";
import type { ScanContextDto, TemplateItemDto } from "../api/types";
import { db, enqueue, compressImage, sha256Hex, uuid, onSyncChange, syncNow, storageUsage, forgetScanContext, type CaptureRecord } from "../lib/offline";
import { ChecklistItemView, HoldButton, Icon, Pill, Toast, fmtRel, isAnswered, outOfTolerance, useOnline, type Answers } from "../components/ui";

// ---------------- shell ----------------
export function Shell({ title, sub, back, children, right }: { title: string; sub?: string; back?: string; children: React.ReactNode; right?: React.ReactNode }) {
  const online = useOnline(); const [pending, setPending] = useState(0);
  useEffect(() => { const load = () => db.captures.where("state").anyOf("queued", "syncing").count().then(setPending); load(); return onSyncChange(load); }, []);
  return (
    <div className="app">
      <div className="appbar">
        {back && <Link to={back} aria-label="Back" style={{ display: "flex" }}><Icon n="back" s={22} /></Link>}
        <div><h1>{title}</h1>{sub && <div className="sub">{sub}</div>}</div>
        <div className="spacer" />
        {right}
        <Link to="/queue" aria-label="Sync queue" style={{ display: "flex", alignItems: "center", gap: 5, color: online ? "var(--ok)" : "var(--warn)", fontSize: 12, fontWeight: 700 }}>
          <Icon n={online ? "wifi" : "off"} s={18} />{pending > 0 && <span>{pending}</span>}
        </Link>
      </div>
      {!online && <div className="banner offline">OFFLINE — your work is saved on this phone and will sync automatically</div>}
      {online && pending > 0 && <div className="banner pending">SYNCING {pending} RECORD{pending > 1 ? "S" : ""}…</div>}
      {children}
    </div>
  );
}

// ---------------- /t/:token — resolve the tag ----------------
export function ScanPage() {
  const { token = "" } = useParams(); const nav = useNavigate();
  const [ctx, setCtx] = useState<ScanContextDto | null>(null); const [err, setErr] = useState<string | null>(null); const [cached, setCached] = useState(false);
  useEffect(() => {
    let alive = true;
    (async () => {
      try {
        const c = await api.scan(token); if (!alive) return;
        setCtx(c);
        if (c.outcome === "resolved") { await db.assetContext.put({ token, context: c, cachedAt: Date.now() }); if (c.template) await db.templates.put({ id: c.template.id, template: c.template, cachedAt: Date.now() }); }
        else if (c.outcome === "revoked" || c.outcome === "not_found") await forgetScanContext(token);
      } catch (e) {
        const hit = await db.assetContext.get(token);          // offline: fall back to the last context this phone saw
        if (hit) { setCtx(hit.context); setCached(true); } else setErr((e as Error).message);
      }
    })();
    return () => { alive = false; };
  }, [token]);

  if (err) return <Shell title="AssetLogger"><div className="status"><div className="ring bad"><Icon n="off" s={40} /></div><h3>Can't reach the server</h3><p>{err}. This tag hasn't been opened on this phone before, so there's nothing cached to show.</p><button className="btn ghost" onClick={() => location.reload()}>Try again</button></div></Shell>;
  if (!ctx) return <Shell title="AssetLogger"><div className="status"><p>Resolving tag…</p></div></Shell>;
  if (ctx.outcome === "unbound") return <Shell title="Blank tag"><div className="status"><div className="ring warn"><Icon n="tag" s={40} /></div><h3>This tag isn't bound yet</h3><p>Register the machine in front of you and this label becomes its permanent identity.</p><button className="btn accent" onClick={() => nav(`/register?tag=${ctx.message}&token=${token}`)}>Register this asset</button></div></Shell>;
  if (ctx.outcome !== "resolved" || !ctx.asset) return <Shell title="AssetLogger"><div className="status"><div className="ring bad"><Icon n="x" s={40} /></div><h3>{ctx.outcome === "revoked" ? "Label replaced" : ctx.outcome === "suspended" ? "Account suspended" : "Unknown tag"}</h3><p>{ctx.message}</p><Link className="btn ghost" to="/login">Sign in to search assets</Link></div></Shell>;

  const a = ctx.asset; const c = ctx.compliance!;
  return (
    <Shell title={a.name} sub={`${a.siteName} · ${a.categoryName}${cached ? " · cached" : ""}`}>
      <div className="pad">
        <div className="card title">
          <div className="row"><div className="grow"><h2>{a.name}</h2><div className="loc">{a.location ?? "Location not recorded"}</div></div><Pill status={c.status} /></div>
          <div className="chips">{a.underWarranty && <span className="pill Compliant" title={`Warranty until ${a.warrantyExpiry}`}>Under warranty</span>}{a.make && <span className="pill gray">{a.make} {a.model}</span>}{a.serialNumber && <span className="pill gray">SN {a.serialNumber}</span>}</div>
        </div>
        <div className="card">
          <div className="kv"><span>Last service</span><b>{fmtRel(a.lastServiceAt)}{a.lastServiceBy ? ` · ${a.lastServiceBy}` : ""}</b></div>
          <div className="kv"><span>{c.driverName ?? "Next service"}</span><b style={{ color: c.status === "Overdue" ? "var(--bad)" : c.status === "DueSoon" ? "var(--warn)" : undefined }}>{c.status === "Unscheduled" ? "no schedule" : c.daysUntilDue != null ? (c.daysUntilDue < 0 ? `${-c.daysUntilDue} days overdue` : c.daysUntilDue === 0 ? "due today" : `in ${c.daysUntilDue} days`) : "—"}</b></div>
          {ctx.latestMeter != null && <div className="kv"><span>Last meter</span><b className="mono">{ctx.latestMeter.toLocaleString()} {ctx.latestMeterType?.toLowerCase()}</b></div>}
          <div className="completeness" style={{ marginTop: 6 }}><span className="muted">Record {a.completenessPercent}% complete</span><div className="cbar"><i style={{ width: `${a.completenessPercent}%` }} /></div></div>
        </div>
        {ctx.template ? <button className="btn accent" onClick={() => nav(`/t/${token}/capture`)}><Icon n="chk" /> Start {ctx.template.name}</button>
          : <div className="nudge"><Icon n="warn" /> No checklist is published for this category yet. Ask your manager to publish one.</div>}
        {ctx.documents.length > 0 && (
          <div className="card"><h5>Documents</h5>{ctx.documents.map((d) => <a key={d.id} className="doc" href={d.url} target="_blank" rel="noreferrer"><Icon n="doc" s={16} /> {d.title}<small>{d.offline ? "offline ✓" : `${(d.sizeBytes / 1048576).toFixed(1)} MB`}</small></a>)}</div>
        )}
        {a.completenessPercent < 100 && <div className="nudge"><Icon n="plus" /> While you're here: serial number or install date missing. Add it after the checklist.</div>}
      </div>
    </Shell>
  );
}

// ---------------- /t/:token/capture — the checklist ----------------
export function CapturePage() {
  const { token = "" } = useParams(); const nav = useNavigate(); const session = getSession();
  const [ctx, setCtx] = useState<ScanContextDto | null>(null);
  const [answers, setAnswers] = useState<Answers>({}); const [meter, setMeter] = useState<string>(""); const [notes, setNotes] = useState("");
  const [submissionId] = useState(uuid); const [toast, setToast] = useState<string | null>(null);
  useEffect(() => { db.assetContext.get(token).then((h) => h ? setCtx(h.context) : api.scan(token).then(setCtx)); }, [token]);
  useEffect(() => { if (!session) nav(`/login?next=/t/${token}/capture`, { replace: true }); }, [session, nav, token]);
  useEffect(() => { if (ctx && ctx.outcome !== "resolved") nav(`/t/${token}`, { replace: true }); }, [ctx, nav, token]);   // tag no longer names an asset: show why

  const items = ctx?.template?.items ?? [];
  const prev = ctx?.latestMeter ?? null; const meterNum = meter === "" ? null : Number(meter);
  const meterState = useMemo(() => {
    if (meterNum == null || Number.isNaN(meterNum)) return { cls: "", msg: prev != null ? `Last reading ${prev.toLocaleString()} — meters only go up.` : "First reading for this asset.", block: false };
    if (meterNum < 0) return { cls: "bad", msg: "A meter can't be negative.", block: true };
    if (prev != null && meterNum < prev) return { cls: "bad", msg: `${meterNum.toLocaleString()} is below the last reading of ${prev.toLocaleString()}. Meters only go up — check the dial.`, block: true };
    if (prev != null && meterNum - prev > (ctx?.maxPlausibleIncrease ?? 600)) return { cls: "ok", msg: `+${(meterNum - prev).toLocaleString()} since last time is unusually high — accepted with a warning.`, block: false, warn: true };
    return { cls: "ok", msg: prev != null ? `+${(meterNum - prev).toLocaleString()} since last reading.` : "Recorded as the baseline.", block: false };
  }, [meterNum, prev, ctx]);
  const missing = items.filter((i) => i.mandatory && !isAnswered(i, answers[i.id]));
  const needsMeter = ctx?.latestMeterType != null && ctx.latestMeterType !== "None";
  const answered = items.filter((i) => isAnswered(i, answers[i.id])).length;
  const canSubmit = !!ctx && missing.length === 0 && !meterState.block && (!needsMeter || meterNum != null);
  const defects = items.filter((i) => (i.type === "bool" && answers[i.id]?.bool === false) || outOfTolerance(i, answers[i.id]));

  const onPhoto = async (item: TemplateItemDto, f: File) => {
    const blob = await compressImage(f); const sha = await sha256Hex(blob); const clientRef = uuid(); const capturedAt = new Date().toISOString();
    await db.attachments.put({ key: `${submissionId}:${clientRef}`, submissionId, clientRef, itemId: item.id, blob, sha256: sha, capturedAt, uploaded: false, attachmentId: null });
    setAnswers((a) => ({ ...a, [item.id]: { ...a[item.id], photos: [...(a[item.id]?.photos ?? []), { clientRef, url: URL.createObjectURL(blob), capturedAt }] } }));
    setToast(`Photo saved · ${(blob.size / 1024).toFixed(0)} KB · sha256 ${sha.slice(0, 8)}…`); setTimeout(() => setToast(null), 2200);
  };

  const submit = async () => {
    if (!ctx?.asset || !ctx.template || !session) return;
    const atts = await db.attachments.where("submissionId").equals(submissionId).toArray();
    const record: CaptureRecord = {
      submissionId, assetId: ctx.asset.id, assetName: ctx.asset.name, templateVersionId: ctx.template.id, token, state: "queued", createdAt: new Date().toISOString(), capturedAt: new Date().toISOString(),
      correlationId: `cap-${submissionId.slice(0, 8)}`, result: null, problems: [], attempts: 0, nextAttemptAt: 0, lastError: null, draft: {},
      request: {
        submissionId, assetId: ctx.asset.id, templateVersionId: ctx.template.id, capturedAt: new Date().toISOString(), notes: notes.trim() || null, supersedesLogId: null, correlationId: `cap-${submissionId.slice(0, 8)}`,
        responses: items.filter((i) => i.type !== "photo" && isAnswered(i, answers[i.id])).map((i) => ({ itemId: i.id, bool: answers[i.id].bool ?? null, numeric: answers[i.id].numeric ?? null, text: answers[i.id].text ?? null })),
        readings: needsMeter && meterNum != null ? [{ meterType: ctx.latestMeterType!, value: meterNum }] : [],
        attachments: atts.map((a) => ({ clientRef: a.clientRef, itemId: a.itemId, contentType: a.blob.type, sizeBytes: a.blob.size, sha256: a.sha256, capturedAt: a.capturedAt })),
      },
    };
    await enqueue(record);
    nav(`/synced/${submissionId}`, { replace: true });
  };

  if (!ctx?.template) return <Shell title="Checklist" back={`/t/${token}`}><div className="status"><p>Loading checklist…</p></div></Shell>;
  return (
    <Shell title={ctx.template.name} sub={`${ctx.asset?.name} · v${ctx.template.version} · ${answered}/${items.length}`} back={`/t/${token}`}>
      <div className="progress" style={{ marginTop: 12 }}><i style={{ width: `${(answered / Math.max(1, items.length)) * 100}%` }} /></div>
      <div className="pad">
        {needsMeter && (
          <div className="qitem"><div className="qh"><span className="qn">M</span><span className="qp">Meter reading ({ctx.latestMeterType?.toLowerCase()})<span className="req">*</span></span></div>
            <div className="qbody"><input className={`input num ${meterState.cls}`} inputMode="decimal" placeholder={prev != null ? `> ${prev.toLocaleString()}` : ""} value={meter} onChange={(e) => setMeter(e.target.value)} />
              <div className={`hint ${meterState.block ? "bad" : meterState.warn ? "warn" : meterState.cls === "ok" ? "ok" : ""}`}>{meterState.msg}</div></div></div>
        )}
        {items.map((it) => <ChecklistItemView key={it.id} item={it} answer={answers[it.id]} onChange={(a) => setAnswers((s) => ({ ...s, [it.id]: a }))} onPhoto={(f) => onPhoto(it, f)} />)}
        {defects.length > 0 && <div className="defect"><b>{defects.length} finding{defects.length > 1 ? "s" : ""} will be flagged:</b> {defects.map((d) => d.prompt).join(" · ")}. Nothing is blocked — the record shows what you saw.</div>}
        <div className="qitem"><div className="qh"><span className="qn">+</span><span className="qp">Anything else?</span></div><div className="qbody"><textarea className="input" placeholder="Optional notes" value={notes} onChange={(e) => setNotes(e.target.value)} /></div></div>
        <HoldButton label={missing.length ? `${missing.length} required item${missing.length > 1 ? "s" : ""} left` : "Hold to submit"} disabled={!canSubmit} onDone={submit} />
        <div className="hint" style={{ textAlign: "center" }}>Submitting as {session?.fullName ?? "…"} · {navigator.onLine ? "sends now" : "queues until you're back online"}</div>
      </div>
      <Toast msg={toast} />
    </Shell>
  );
}

// ---------------- /synced/:id — what happened to my record ----------------
export function SyncedPage() {
  const { id = "" } = useParams(); const [rec, setRec] = useState<CaptureRecord | undefined>();
  useEffect(() => { const load = () => db.captures.get(id).then(setRec); load(); return onSyncChange(load); }, [id]);
  if (!rec) return <Shell title="AssetLogger"><div className="status"><p>…</p></div></Shell>;
  const st = rec.state;
  return (
    <Shell title={rec.assetName} sub={rec.correlationId}>
      <div className="status">
        <div className={`ring ${st === "synced" ? "ok" : st === "failed" ? "bad" : "warn"}`}>{st === "synced" ? <Icon n="chk" s={44} /> : st === "failed" ? <Icon n="warn" s={40} /> : <Icon n="queue" s={40} />}</div>
        <h3>{st === "synced" ? "Logged" : st === "failed" ? "Needs attention" : navigator.onLine ? "Sending…" : "Saved on this phone"}</h3>
        <p>{st === "synced" ? `Recorded on the server at ${new Date(rec.result!.recordedAt).toLocaleTimeString()}.${rec.result?.compliance ? ` Status now: ${rec.result.compliance.status}.` : ""}` : st === "failed" ? (rec.problems.map((p) => p.message).join(" ") || rec.lastError) : "It will sync the moment the phone finds a connection. You can put the phone away."}</p>
        <div className="meta">submission_id {rec.submissionId}<br />state {st} · attempts {rec.attempts}{rec.result && <><br />log_id {rec.result.logId}{rec.result.alreadyExisted ? " (deduplicated)" : ""}</>}</div>
        {st === "failed" && <Link className="btn accent" to={`/t/${rec.token}/capture`}>Fix and resubmit</Link>}
        <Link className="btn ghost" to={`/t/${rec.token}`}>Back to asset</Link>
      </div>
    </Shell>
  );
}

// ---------------- /queue — everything on this phone ----------------
export function QueuePage() {
  const [rows, setRows] = useState<CaptureRecord[]>([]); const [usage, setUsage] = useState<Awaited<ReturnType<typeof storageUsage>>>(null);
  useEffect(() => { const load = () => { db.captures.orderBy("submissionId").reverse().toArray().then(setRows); storageUsage().then(setUsage); }; load(); return onSyncChange(load); }, []);
  const online = useOnline();
  return (
    <Shell title="Sync queue" sub={`${rows.filter((r) => r.state !== "synced").length} pending · ${rows.filter((r) => r.state === "synced").length} synced`}>
      <div className="pad">
        <button className="btn ghost" disabled={!online} onClick={() => syncNow()}><Icon n="wifi" /> Sync now</button>
        {rows.length === 0 && <div className="status"><p>Nothing captured on this phone yet.</p></div>}
        {rows.map((r) => (
          <Link key={r.submissionId} className="card" to={`/synced/${r.submissionId}`} style={{ textDecoration: "none" }}>
            <div className="row"><div className="grow"><b>{r.assetName}</b><div className="hint mono">{r.correlationId} · {fmtRel(r.createdAt)}{r.lastError ? ` · ${r.lastError}` : ""}</div></div>
              <Pill status={r.state === "synced" ? "Compliant" : r.state === "failed" ? "Overdue" : "DueSoon"} label={r.state} /></div>
          </Link>
        ))}
        {usage && <div className="hint" style={{ textAlign: "center" }}>Phone storage: {usage.usedMb.toFixed(0)} MB used of {usage.quotaMb.toFixed(0)} MB ({usage.percent}%)</div>}
        {MOCK && <div className="hint" style={{ textAlign: "center" }}>Demo mode — mock backend. PIN 2468, admin password Admin123!</div>}
      </div>
    </Shell>
  );
}

// ---------------- /login — PIN for technicians, password for managers ----------------
export function LoginPage() {
  // Honour an explicit in-app `next` for every role (e.g. /t/{token}/capture, /register?tag=…); "//host" is not in-app.
  const nav = useNavigate(); const nextParam = new URLSearchParams(location.search).get("next");
  const next = nextParam && nextParam.startsWith("/") && !nextParam.startsWith("//") ? nextParam : null;
  const [mode, setMode] = useState<"pin" | "password">("pin"); const [email, setEmail] = useState(localStorage.getItem("al.email") ?? ""); const [secret, setSecret] = useState(""); const [err, setErr] = useState<string | null>(null); const [busy, setBusy] = useState(false);
  const go = async () => {
    setBusy(true); setErr(null);
    try { const s = mode === "pin" ? await api.loginPin(email, secret) : await api.login(email, secret); setSession(s); localStorage.setItem("al.email", email); nav(next ?? (s.role === "Admin" || s.role === "OpsManager" ? "/admin" : "/queue"), { replace: true }); }
    catch (e) { setErr(e instanceof ApiError && e.status === 401 ? "That didn't match. Try again." : (e as Error).message); }
    finally { setBusy(false); }
  };
  return (
    <Shell title="Sign in" sub={mode === "pin" ? "Technician" : "Manager"}>
      <div className="pad">
        <div className="seg"><button className={mode === "pin" ? "on" : ""} onClick={() => setMode("pin")}>PIN</button><button className={mode === "password" ? "on" : ""} onClick={() => setMode("password")}>Password</button></div>
        <div className="field"><label>Email</label><input className="input" inputMode="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} /></div>
        <div className="field"><label>{mode === "pin" ? "4–6 digit PIN" : "Password"}</label><input className="input num" type="password" inputMode={mode === "pin" ? "numeric" : "text"} autoComplete="current-password" value={secret} onChange={(e) => setSecret(e.target.value)} onKeyDown={(e) => e.key === "Enter" && go()} /></div>
        {err && <div className="hint bad">{err}</div>}
        <button className="btn primary" disabled={busy || !email || !secret} onClick={go}>{busy ? "…" : "Continue"}</button>
        {MOCK && <div className="hint" style={{ textAlign: "center" }}>Demo: any email · PIN <b>2468</b> · password <b>Admin123!</b></div>}
      </div>
    </Shell>
  );
}
