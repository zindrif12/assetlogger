import { useEffect, useState } from "react";
import { NavLink, Outlet, useNavigate } from "react-router-dom";
import { api, getSession, setSession, MOCK } from "../../api/client";
import type { AssetListItemDto, DashboardDto, HistoryEntryDto, ImportResultDto, TagDto } from "../../api/types";
import { Icon, Pill, fmtDate, fmtRel } from "../../components/ui";
import { SchedulesSection } from "./schedules";

export function AdminLayout() {
  const nav = useNavigate(); const s = getSession();
  useEffect(() => { if (!s) nav("/login?next=/admin", { replace: true }); }, [s, nav]);
  return (
    <div className="admin">
      <aside className="side">
        <div className="brand"><div className="glyph" /> AssetLogger</div>
        <NavLink to="/admin" end>Dashboard</NavLink><NavLink to="/admin/assets">Assets</NavLink><NavLink to="/admin/schedules">Schedules</NavLink><NavLink to="/admin/tags">Tags & labels</NavLink><NavLink to="/admin/templates">Checklists</NavLink>
        <div style={{ flex: 1 }} />
        <div className="small" style={{ padding: "8px 12px", color: "#9aa0a8" }}>{s?.fullName}<br />{s?.role}{MOCK && " · demo"}</div>
        <a href="#" onClick={(e) => { e.preventDefault(); setSession(null); nav("/login"); }}>Sign out</a>
      </aside>
      <main className="main"><Outlet /></main>
    </div>
  );
}

// ---------------- dashboard ----------------
// Save a fetched blob with the browser's normal download behaviour.
function saveBlob(blob: Blob, filename: string) {
  const url = URL.createObjectURL(blob); const link = document.createElement("a");
  link.href = url; link.download = filename; document.body.appendChild(link); link.click(); link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

export function DashboardPage() {
  const [exporting, setExporting] = useState(false); const [exportErr, setExportErr] = useState<string | null>(null);
  const exportHistory = async () => {
    setExporting(true); setExportErr(null);
    try { const { blob, filename } = await api.exportHistory(); saveBlob(blob, filename); }
    catch (e) { setExportErr((e as Error).message); } finally { setExporting(false); }
  };
  const [d, setD] = useState<DashboardDto | null>(null); const [sel, setSel] = useState<AssetListItemDto | null>(null); const [filter, setFilter] = useState<string>("all");
  const reload = () => api.dashboard().then((x) => { setD(x); setSel((c) => x.assets.find((a) => a.id === c?.id) ?? c); });
  useEffect(() => { api.dashboard().then(setD); }, []);
  if (!d) return <p className="muted">Loading…</p>;
  const rows = d.assets.filter((a) => filter === "all" || a.compliance === filter);
  return (
    <>
      <div className="row"><h2 className="grow">This week</h2><button className="btn ghost sm no-print" disabled={exporting} onClick={exportHistory}>{exporting ? "Preparing…" : "Export history (.xlsx)"}</button></div>
      {exportErr && <div className="hint bad no-print">{exportErr}</div>}
      <div className="kpis">
        <div className="kpi"><small>Assets tagged</small><div className="v">{d.assetsTagged}<span className="muted" style={{ fontSize: 14 }}> / {d.assetsTotal}</span></div><div className="d">{d.assetsTotal - d.assetsTagged} still untagged</div></div>
        <div className="kpi"><small>Overdue</small><div className={`v ${d.overdue ? "bad" : "ok"}`}>{d.overdue}</div><div className="d">need attention now</div></div>
        <div className="kpi"><small>Due this week</small><div className={`v ${d.dueThisWeek ? "warn" : ""}`}>{d.dueThisWeek}</div><div className="d">within 7 days</div></div>
        <div className="kpi"><small>Unscheduled</small><div className="v">{d.unscheduled}</div><div className="d">no plan yet</div></div>
        <div className="kpi"><small>Captures / scans</small><div className="v ok">{d.capturesThisWeek}<span className="muted" style={{ fontSize: 14 }}> / {d.scansThisWeek}</span></div><div className="d">{d.scansThisWeek ? Math.round((d.capturesThisWeek / d.scansThisWeek) * 100) : 0}% capture rate</div></div>
      </div>
      {d.warrantyAlerts.map((w) => <div key={w.assetId} className="warr"><Icon n="warn" /><div><b>{w.assetName}</b> — {w.reason} <span className="muted">Warranty until {fmtDate(w.warrantyExpiry)}.</span></div></div>)}
      <div className="card">
        <div className="row" style={{ marginBottom: 12 }}><h5 style={{ margin: 0 }} className="grow">Compliance board</h5>
          <div className="seg" style={{ width: 420 }}>{["all", "Overdue", "DueSoon", "Compliant", "Unscheduled"].map((f) => <button key={f} className={`${filter === f ? "on" : ""}`} style={{ minHeight: 34, fontSize: 12 }} onClick={() => setFilter(f)}>{f === "DueSoon" ? "Due soon" : f}</button>)}</div></div>
        <div className="board">{rows.map((a) => (
          <button key={a.id} className="abox" onClick={() => setSel(a)}>
            <div className="row"><span className="id grow">{a.tagShortCode ?? "UNTAGGED"} · {a.siteName}</span><Pill status={a.compliance} /></div>
            <b>{a.name}</b><div className="small muted">{a.location ?? "—"}</div>
            <div className="due">last {fmtRel(a.lastServiceAt)} · {a.nextDueAt ? `due ${fmtRel(a.nextDueAt)}` : "no schedule"}{a.underWarranty && " · warranty"}</div>
          </button>))}</div>
      </div>
      {sel && <HistoryDrawer asset={sel} onClose={() => setSel(null)} onChanged={reload} />}
    </>
  );
}

// ---------------- assets ----------------
export function AssetsPage() {
  const [rows, setRows] = useState<AssetListItemDto[]>([]); const [q, setQ] = useState(""); const [sel, setSel] = useState<AssetListItemDto | null>(null);
  const [csv, setCsv] = useState(""); const [imp, setImp] = useState<ImportResultDto | null>(null); const [showImport, setShowImport] = useState(false);
  const load = () => api.assets(q).then((r) => { setRows(r); setSel((c) => r.find((a) => a.id === c?.id) ?? c); });
  useEffect(() => { const t = setTimeout(load, 200); return () => clearTimeout(t); /* eslint-disable-next-line */ }, [q]);
  return (
    <>
      <div className="row"><h2 className="grow">Assets</h2><button className="btn ghost sm" onClick={() => setShowImport((v) => !v)}>Import CSV</button><a className="btn primary sm" href="/register">+ Register</a></div>
      {showImport && (
        <div className="card"><h5>Spreadsheet import — dry run first</h5>
          <div className="hint" style={{ marginBottom: 8 }}>Columns: name, site, category, location, make, model, serial, criticality, install_date, warranty_expiry. Unknown sites/categories and duplicate serials are reported line by line; nothing is written until a run has zero errors.</div>
          <textarea className="input mono" style={{ minHeight: 120 }} placeholder={"name,site,category,location,serial\nBoiler 1,Colombo,Pump,Plant room,B-001"} value={csv} onChange={(e) => setCsv(e.target.value)} />
          <div className="row" style={{ marginTop: 10 }}><button className="btn ghost sm" disabled={!csv.trim()} onClick={() => api.importAssets(csv, true).then(setImp)}>Dry run</button><button className="btn primary sm" disabled={!imp || imp.errors.length > 0 || !imp.dryRun} onClick={() => api.importAssets(csv, false).then((r) => { setImp(r); load(); }, (e) => setImp({ created: 0, skipped: 0, errors: [(e as Error).message], dryRun: true }))}>Commit {imp?.created ?? ""} rows</button></div>
          {imp && <div className={`hint ${imp.errors.length ? "bad" : "ok"}`} style={{ marginTop: 8 }}>{imp.dryRun ? "Dry run: " : "Committed: "}{imp.created} would be created, {imp.skipped} skipped.{imp.errors.map((e) => <div key={e}>· {e}</div>)}</div>}
        </div>
      )}
      <div className="row"><Icon n="search" /><input className="input" placeholder="Search name or serial" value={q} onChange={(e) => setQ(e.target.value)} /></div>
      <table className="tbl stack"><thead><tr><th>Asset</th><th>Site</th><th>Category</th><th>Tag</th><th>Status</th><th>Last service</th><th>Record</th></tr></thead>
        <tbody>{rows.map((a) => <tr key={a.id} tabIndex={0} onClick={() => setSel(a)} onKeyDown={(e) => { if (e.key === "Enter" && e.target === e.currentTarget) setSel(a); }} style={{ cursor: "pointer" }}><td><b>{a.name}</b><div className="small muted">{a.location}</div></td><td data-label="Site">{a.siteName}</td><td data-label="Category">{a.categoryName}</td><td data-label="Tag" className="mono small">{a.tagShortCode ?? <span className="muted">none</span>}</td><td data-label="Status"><Pill status={a.compliance} /></td><td data-label="Last service">{fmtRel(a.lastServiceAt)}</td><td data-label="Record"><div className="completeness"><div className="cbar" style={{ width: 70 }}><i style={{ width: `${a.completeness}%` }} /></div>{a.completeness}%</div></td></tr>)}</tbody></table>
      {sel && <HistoryDrawer asset={sel} onClose={() => setSel(null)} onChanged={load} />}
    </>
  );
}

export function HistoryDrawer({ asset, onClose, onChanged }: { asset: AssetListItemDto; onClose: () => void; onChanged?: () => void }) {
  const [h, setH] = useState<HistoryEntryDto[] | null>(null);
  useEffect(() => { api.history(asset.id).then(setH); }, [asset.id]);
  return (
    <div className="drawer">
      <div className="row"><div className="grow"><h2 style={{ fontSize: 18 }}>{asset.name}</h2><div className="small muted">{asset.siteName} · {asset.categoryName} · SN {asset.serialNumber ?? "—"}</div></div><Pill status={asset.compliance} /><button className="btn ghost sm" aria-label="Close" onClick={onClose}><Icon n="x" /></button></div>
      <SchedulesSection asset={asset} onChanged={onChanged} />
      <div className="card"><h5>Audit history</h5>
        {!h && <p className="muted small">Loading…</p>}{h?.length === 0 && <p className="muted small">No service logs yet.</p>}
        {h?.map((e) => (
          <div key={e.logId} className={`tl ${e.supersedesLogId ? "sup" : ""}`}><i /><div>
            <b>{e.templateName} v{e.templateVersion}</b> · {e.technicianName}
            <small>captured {new Date(e.capturedAt).toLocaleString()} · recorded {new Date(e.recordedAt).toLocaleString()}{e.supersedesLogId && " · correction (supersedes earlier log)"}</small>
            <div className="small" style={{ marginTop: 4 }}>{e.readings.map((r) => <span key={r.meterType} className="pill gray" style={{ marginRight: 4 }}>{r.value.toLocaleString()} {r.meterType}</span>)}{e.responses.map((r, i) => <span key={i} className={`pill ${r.outOfTolerance || r.bool === false ? "Overdue" : "gray"}`} style={{ marginRight: 4, marginTop: 4 }}>{r.prompt.slice(0, 22)}: {r.bool != null ? (r.bool ? "yes" : "NO") : r.numeric ?? r.text}</span>)}{e.attachments.length > 0 && <span className="pill Compliant">{e.attachments.length} photo{e.attachments.length > 1 ? "s" : ""}</span>}</div>
            {e.notes && <div className="small muted" style={{ marginTop: 4 }}>“{e.notes}”</div>}
          </div></div>))}
      </div>
    </div>
  );
}

// ---------------- tags ----------------
export function TagsPage() {
  const [tags, setTags] = useState<TagDto[]>([]); const [qty, setQty] = useState(12); const [busy, setBusy] = useState(false);
  const load = () => api.tags().then(setTags); useEffect(() => { load(); }, []);
  return (
    <>
      <div className="row no-print"><h2 className="grow">Tags & labels</h2><input className="input" style={{ width: 90 }} type="number" min={1} max={500} value={qty} onChange={(e) => setQty(Number(e.target.value))} /><button className="btn primary sm" disabled={busy} onClick={async () => { setBusy(true); await api.issueTags(qty, null); await load(); setBusy(false); }}>Issue {qty} pool tags</button><button className="btn ghost sm" onClick={() => print()}>Print sheet</button></div>
      <div className="hint no-print">Pool tags are printed blank and bound in the field during walk-around registration. Each token is 128-bit random, base62, ECC level H. Revoking a damaged label keeps every historical log; the replacement gets a fresh token.</div>
      <div className="tags">{tags.map((t) => (
        <div key={t.id} className="tag">
          {t.qrPngBase64 ? <img src={`data:image/png;base64,${t.qrPngBase64}`} alt="" /> : <div style={{ width: 120, height: 120, margin: "0 auto", background: "repeating-conic-gradient(#222 0 25%, #fff 0 50%) 0 0/16px 16px", borderRadius: 6 }} />}
          <div className="nm">{t.shortCode}</div><div className="small muted">{t.assetId ? "bound" : "pool · unbound"}</div>
          <button className="btn ghost sm no-print" style={{ marginTop: 6 }} onClick={async () => { await api.revokeTag(t.id, !!t.assetId); await load(); }}>Revoke{t.assetId ? " & reissue" : ""}</button>
        </div>))}</div>
    </>
  );
}

// ---------------- templates ----------------
export function TemplatesPage() {
  const [t, setT] = useState<unknown[]>([]); useEffect(() => { api.templates().then(setT); }, []);
  return (
    <>
      <h2>Checklists</h2>
      <div className="hint">A version is editable until it's published. Once any technician has answered against it, it is frozen forever — edits create a new version, so every historical answer stays interpretable against the exact question that was asked.</div>
      <pre className="card mono small" style={{ whiteSpace: "pre-wrap" }}>{JSON.stringify(t, null, 2)}</pre>
      <div className="hint">Template authoring UI lands in the next iteration; the API (create → add items → publish → next version) is complete.</div>
    </>
  );
}
