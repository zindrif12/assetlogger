import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { api, canRegister, getSession, setSession } from "../api/client";
import type { MetaDto } from "../api/types";
import { Icon } from "../components/ui";
import { Shell } from "./field";

// Layer 2 packs: the questions that differ by category. Every field here maps to an asset column; the meter
// reading comes from the category's meter type (below) and becomes the asset's first meter_reading.
// Attributes with no column yet (kVA, refrigerant, floors served, cost centre) wait for Registration-purpose
// templates (mapsTo → asset attribute) rather than being shown and then discarded (KI-03).
const PACKS: Record<string, { key: "make" | "model" | "serialNumber" | "installDate"; label: string; type: "text" | "date"; hint?: string }[]> = {
  Generator: [{ key: "make", label: "Make", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "serialNumber", label: "Engine serial", type: "text", hint: "Off the nameplate — photo it if it's hard to read" }],
  "Chiller / HVAC": [{ key: "make", label: "Make", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "serialNumber", label: "Serial", type: "text" }],
  Lift: [{ key: "make", label: "Make", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "serialNumber", label: "Unit number", type: "text" }],
  Vehicle: [{ key: "make", label: "Make", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "serialNumber", label: "Registration plate", type: "text" }],
  "Fire equipment": [{ key: "model", label: "Type / capacity", type: "text", hint: "e.g. CO2 5 kg" }, { key: "serialNumber", label: "Cylinder serial", type: "text" }, { key: "installDate", label: "Last refill", type: "date" }],
  Pump: [{ key: "make", label: "Make", type: "text" }, { key: "model", label: "Model", type: "text" }, { key: "serialNumber", label: "Serial", type: "text" }],
};
const METER_LABEL: Record<string, string> = { Hours: "Hour meter now", Kilometres: "Odometer now (km)", Cycles: "Cycle counter now", KilowattHours: "Energy meter now (kWh)" };

export function RegisterPage() {
  const nav = useNavigate(); const q = new URLSearchParams(location.search); const tagId = q.get("tag"); const token = q.get("token");
  const session = getSession(); const [meta, setMeta] = useState<MetaDto | null>(null); const [step, setStep] = useState<0 | 1>(0);
  const [cat, setCat] = useState<MetaDto["categories"][number] | null>(null); const [f, setF] = useState<Record<string, string>>({ siteId: "", name: "", location: "" });
  const [busy, setBusy] = useState(false); const [err, setErr] = useState<string | null>(null);
  const allowed = canRegister(session);
  useEffect(() => { if (!session) nav(`/login?next=${encodeURIComponent(location.pathname + location.search)}`, { replace: true }); else if (allowed) api.meta().then((m) => { setMeta(m); setF((s) => ({ ...s, siteId: m.sites[0]?.id ?? "" })); }); }, [session, allowed, nav]);
  const set = (k: string, v: string) => setF((s) => ({ ...s, [k]: v }));
  const pack = cat ? PACKS[cat.name] ?? PACKS.Pump : [];
  const hasMeter = !!cat && cat.meterType !== "None";
  const meterNum = f.meter?.trim() ? Number(f.meter) : null;
  const meterErr = meterNum != null && (Number.isNaN(meterNum) || meterNum < 0) ? "Enter the reading as a number, 0 or more." : null;
  const filled = [f.location, f.make, f.model, f.serialNumber, f.installDate, f.warrantyExpiry].filter(Boolean).length;
  const completeness = 40 + Math.round((60 * filled) / 6);

  const save = async () => {
    if (!cat) return; setBusy(true); setErr(null);
    try {
      const { id } = await api.createAsset({ name: f.name.trim(), siteId: f.siteId, categoryId: cat.id, location: f.location || null, make: f.make || null, model: f.model || null, serialNumber: f.serialNumber || null, criticality: f.criticality || "Medium", installDate: f.installDate || null, warrantyExpiry: f.warrantyExpiry || null, bindTagId: tagId, parentAssetId: null, initialMeter: hasMeter ? meterNum : null });
      nav(token ? `/t/${token}` : `/admin/assets?new=${id}`, { replace: true });
    } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  if (session && !allowed) return (
    <Shell title="Register asset"><div className="status"><div className="ring warn"><Icon n="tag" s={40} /></div><h3>Ask a supervisor to register this asset</h3>
      <p>Registering assets and binding tags needs a supervisor or manager. You're signed in as {session.fullName} ({session.role}).</p>
      <button className="btn ghost" onClick={() => { const back = location.pathname + location.search; setSession(null); nav(`/login?next=${encodeURIComponent(back)}`, { replace: true }); }}>Sign in as someone else</button></div></Shell>
  );
  if (!meta) return <Shell title="Register asset"><div className="status"><p>…</p></div></Shell>;
  if (step === 0) return (
    <Shell title="Register asset" sub={tagId ? "Binding this tag" : "New asset"}>
      <div className="pad">
        <div className="hint">What kind of machine is this? The form adapts to the category.</div>
        <div className="catgrid">{meta.categories.map((c) => <button key={c.id} className="cat" onClick={() => { setCat(c); setStep(1); }}><Icon n="grid" /><b>{c.name}</b><small>{c.meterType === "None" ? "no meter" : `${c.meterType.toLowerCase()} meter`}</small></button>)}</div>
      </div>
    </Shell>
  );
  return (
    <Shell title={cat!.name} sub="2 short sections" back="#" right={<button className="btn ghost sm" onClick={() => setStep(0)}>Change</button>}>
      <div className="pad">
        <div className="layer"><i style={{ background: "var(--ink)" }} /><b>Core</b><small>same for every asset</small></div>
        <div className="field"><label>Name *</label><input className="input" placeholder="e.g. Generator 3" value={f.name} onChange={(e) => set("name", e.target.value)} /></div>
        <div className="grid2">
          <div className="field"><label>Site *</label><select className="input" value={f.siteId} onChange={(e) => set("siteId", e.target.value)}>{meta.sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></div>
          <div className="field"><label>Criticality</label><select className="input" value={f.criticality ?? "Medium"} onChange={(e) => set("criticality", e.target.value)}><option>Low</option><option>Medium</option><option>High</option></select></div>
        </div>
        <div className="field"><label>Where exactly?</label><input className="input" placeholder="Basement plant room, left of door" value={f.location} onChange={(e) => set("location", e.target.value)} /></div>
        <div className="layer"><i style={{ background: "var(--accent)" }} /><b>{cat!.name} pack</b><small>category-specific</small></div>
        {pack.map((p) => (
          <div className="field" key={p.key}><label>{p.label}</label>
            <input className="input" type={p.type === "date" ? "date" : "text"} value={f[p.key] ?? ""} onChange={(e) => set(p.key, e.target.value)} />
            {p.hint && <div className="hint">{p.hint}</div>}
          </div>
        ))}
        {hasMeter && (
          <div className="field"><label>{METER_LABEL[cat!.meterType] ?? `${cat!.meterType} meter now`}</label>
            <input className={`input num ${meterErr ? "bad" : ""}`} inputMode="decimal" value={f.meter ?? ""} onChange={(e) => set("meter", e.target.value)} />
            <div className={`hint ${meterErr ? "bad" : ""}`}>{meterErr ?? "Recorded as this asset's first reading; later services must read at least this much."}</div></div>
        )}
        <div className="grid2">
          <div className="field"><label>Installed</label><input className="input" type="date" value={f.installDate ?? ""} onChange={(e) => set("installDate", e.target.value)} /></div>
          <div className="field"><label>Warranty until</label><input className="input" type="date" value={f.warrantyExpiry ?? ""} onChange={(e) => set("warrantyExpiry", e.target.value)} /></div>
        </div>
        <div className="completeness"><span>Record {completeness}% complete</span><div className="cbar"><i style={{ width: `${completeness}%` }} /></div></div>
        <div className="hint">Name and site are enough to save. Everything else can be added on the next visit.</div>
        {err && <div className="hint bad">{err}</div>}
        <button className="btn accent" disabled={busy || !f.name.trim() || !f.siteId || !!meterErr} onClick={save}><Icon n="tag" /> {busy ? "Saving…" : tagId ? "Save & bind tag" : "Save asset"}</button>
      </div>
    </Shell>
  );
}
