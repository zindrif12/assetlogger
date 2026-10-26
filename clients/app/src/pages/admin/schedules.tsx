import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from "react";
import { api, ApiError, canManageSchedules, getSession } from "../../api/client";
import type { BulkScheduleResultDto, MetaDto, ScheduleDto, ScheduleOptionsDto, Trigger } from "../../api/types";
import { Icon, Pill, Toast, fmtDate } from "../../components/ui";
import {
  TRIGGERS, baselineBody, dateIn, describeRule, fmtNum, hasMeter, meterUnit, previewNextDue, ruleBody, scheduleErrorText, todayIn, usesMeter, usesTime, validateRule,
  type FieldErrors, type FormValues,
} from "../../lib/schedules";

const errText = (e: unknown) => (e instanceof ApiError ? scheduleErrorText(e.code, e.message) : "Couldn't reach the server. Check the connection and try again.");
const toNum = (s: string) => (s.trim() === "" || Number.isNaN(Number(s)) ? null : Number(s));

function useToast() {
  const [msg, setMsg] = useState<string | null>(null); const t = useRef<number>();
  useEffect(() => () => window.clearTimeout(t.current), []);
  return [msg, (m: string) => { setMsg(m); window.clearTimeout(t.current); t.current = window.setTimeout(() => setMsg(null), 3500); }] as const;
}

/** "14 Jan 2027 or 13,347 hours": whichever of the two points the schedule has. */
function dueText(s: Pick<ScheduleDto, "nextDueAt" | "nextDueMeter" | "meterType">) {
  const p: string[] = [];
  if (s.nextDueAt) p.push(fmtDate(s.nextDueAt));
  if (s.nextDueMeter != null) p.push(`${fmtNum(s.nextDueMeter)} ${meterUnit(s.meterType)}`);
  return p.length ? p.join(" or ") : "—";
}
const triggerLabel = (t: Trigger, meterType: string) => {
  const unit = hasMeter(meterType) ? meterUnit(meterType) : "hours / km / cycles";
  return t === "Time" ? "Every N days" : t === "Meter" ? `Every N ${unit}` : "Whichever comes first";
};
const SchedulePill = ({ s }: { s: ScheduleDto }) => (s.isActive ? <Pill status={s.compliance.status} /> : <Pill status="gray" label="Inactive" />);

// ---------------- sheet: a modal that is a bottom sheet on phones ----------------
function Sheet({ title, onClose, children }: { title: string; onClose: () => void; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null); const close = useRef(onClose); close.current = onClose;
  const focusables = () => [...(ref.current?.querySelectorAll<HTMLElement>("input:not([disabled]), select:not([disabled]), button:not([disabled]), textarea:not([disabled])") ?? [])];
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    focusables()[0]?.focus();
    // on the document, not the dialog: a button that swaps out while focused drops focus to <body>, and Esc/Tab must still work
    const onKey = (e: globalThis.KeyboardEvent) => {
      if (e.key === "Escape") { e.preventDefault(); close.current(); return; }
      if (e.key !== "Tab") return;
      const f = focusables(); if (!f.length) return;
      const inside = !!ref.current?.contains(document.activeElement);
      if (!inside || (e.shiftKey && document.activeElement === f[0]) || (!e.shiftKey && document.activeElement === f[f.length - 1])) { e.preventDefault(); (e.shiftKey ? f[f.length - 1] : f[0]).focus(); }
    };
    document.addEventListener("keydown", onKey);
    return () => { document.removeEventListener("keydown", onKey); before?.focus(); };
  }, []);
  return (
    <div className="sheet-back" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className="sheet" role="dialog" aria-modal="true" aria-labelledby="sheet-title" ref={ref}>
        <div className="row"><h2 id="sheet-title" className="grow">{title}</h2><button type="button" className="btn ghost sm" aria-label="Close" onClick={onClose}><Icon n="x" /></button></div>
        {children}
      </div>
    </div>
  );
}

function Field({ id, label, hint, error, children }: { id: string; label: string; hint?: string; error?: string; children: ReactNode }) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {children}
      {hint && !error && <div className="hint" id={`${id}-d`}>{hint}</div>}
      {error && <div className="hint bad" id={`${id}-d`} role="alert">{error}</div>}
    </div>
  );
}
const fp = (id: string, error?: string) => ({ id, className: `input${error ? " bad" : ""}`, "aria-invalid": error ? true : undefined, "aria-describedby": `${id}-d` });

/** The rule fields every schedule form shares: checklist, name, trigger and its intervals, lead time. */
function RuleFields({ v, set, errors, templates, meterType }: { v: FormValues; set: (p: Partial<FormValues>) => void; errors: FieldErrors; templates: { id: string; name: string }[]; meterType: string }) {
  const noMeter = !hasMeter(meterType);
  const unit = meterUnit(meterType);
  return (
    <>
      <Field id="sf-templateId" label="Checklist" error={errors.templateId}
        hint={templates.length === 0 ? "This category has no published inspection checklist yet. Publish one first." : "Only published inspection checklists for this category are offered."}>
        <select {...fp("sf-templateId", errors.templateId)} value={v.templateId} disabled={templates.length === 0}
          onChange={(e) => { const t = templates.find((x) => x.id === e.target.value); set({ templateId: e.target.value, ...(t && (!v.name.trim() || templates.some((x) => x.name === v.name)) ? { name: t.name } : {}) }); }}>
          <option value="">Choose a checklist…</option>
          {templates.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
        </select>
      </Field>
      <Field id="sf-name" label="Schedule name" error={errors.name} hint="What a manager sees on the board, e.g. “500-h service”.">
        <input {...fp("sf-name", errors.name)} value={v.name} maxLength={120} onChange={(e) => set({ name: e.target.value })} />
      </Field>
      <fieldset className="trig" aria-describedby="sf-trigger-d">
        <legend>Repeat</legend>
        {TRIGGERS.map((t) => {
          const off = noMeter && t.value !== "Time";
          return (
            <label key={t.value} className={`opt${v.trigger === t.value ? " on" : ""}${off ? " dis" : ""}`}>
              <input type="radio" name="sf-trigger" value={t.value} checked={v.trigger === t.value} disabled={off} onChange={() => set({ trigger: t.value })} />
              <span><b>{triggerLabel(t.value, meterType)}</b><small>{t.hint}</small></span>
            </label>
          );
        })}
        <div className={`hint${errors.trigger ? " bad" : ""}`} id="sf-trigger-d">{noMeter ? "This category has no meter, so only a day-based schedule is possible." : `Meter: ${meterType} (set by the category).`}</div>
      </fieldset>
      <div className="grid2">
        {usesTime(v.trigger) && (
          <Field id="sf-intervalDays" label="Every (days)" error={errors.intervalDays}>
            <input {...fp("sf-intervalDays", errors.intervalDays)} type="number" inputMode="numeric" min={1} step={1} placeholder="e.g. 90" value={v.intervalDays} onChange={(e) => set({ intervalDays: e.target.value })} />
          </Field>
        )}
        {usesMeter(v.trigger) && !noMeter && (
          <Field id="sf-meterInterval" label={`Every (${unit})`} error={errors.meterInterval}>
            <input {...fp("sf-meterInterval", errors.meterInterval)} type="number" inputMode="decimal" min={0} step="any" placeholder="e.g. 500" value={v.meterInterval} onChange={(e) => set({ meterInterval: e.target.value })} />
          </Field>
        )}
        <Field id="sf-leadTimeDays" label="Show as “Due soon” (days before)" error={errors.leadTimeDays}>
          <input {...fp("sf-leadTimeDays", errors.leadTimeDays)} type="number" inputMode="numeric" min={0} max={90} step={1} value={v.leadTimeDays} onChange={(e) => set({ leadTimeDays: e.target.value })} />
        </Field>
      </div>
    </>
  );
}

const FIELD_ORDER: (keyof FormValues)[] = ["templateId", "name", "trigger", "intervalDays", "meterInterval", "leadTimeDays", "lastCompletedOn", "lastCompletedMeter"];
function focusFirstError(errs: FieldErrors) {
  const k = FIELD_ORDER.find((f) => errs[f]); if (!k) return;
  const el = k === "trigger" ? document.querySelector<HTMLElement>('input[name="sf-trigger"]:checked') : document.getElementById(`sf-${k}`);
  el?.focus();
}

// ---------------- one asset: add or edit ----------------
function initialValues(o: ScheduleOptionsDto, s?: ScheduleDto): FormValues {
  const tz = o.siteTimeZoneId;
  if (s) {
    return { templateId: s.templateId, name: s.name, trigger: s.trigger, intervalDays: s.intervalDays?.toString() ?? "", meterInterval: s.meterInterval?.toString() ?? "", leadTimeDays: String(s.leadTimeDays),
      lastCompletedOn: s.lastCompletedAt ? dateIn(s.lastCompletedAt, tz) : todayIn(tz), lastCompletedMeter: (s.lastCompletedMeter ?? o.latestMeter)?.toString() ?? "" };
  }
  const only = o.templates.length === 1 ? o.templates[0] : null;
  return { templateId: only?.id ?? "", name: only?.name ?? "", trigger: "Time", intervalDays: "", meterInterval: "", leadTimeDays: "7", lastCompletedOn: todayIn(tz), lastCompletedMeter: o.latestMeter?.toString() ?? "" };
}

function ScheduleSheet({ asset, schedule, onClose, onSaved }: { asset: { id: string; name: string }; schedule?: ScheduleDto; onClose: () => void; onSaved: (s: ScheduleDto) => void }) {
  const [o, setO] = useState<ScheduleOptionsDto | null>(null); const [loadErr, setLoadErr] = useState<string | null>(null);
  const [v, setV] = useState<FormValues | null>(null); const [errors, setErrors] = useState<FieldErrors>({}); const [formErr, setFormErr] = useState<string | null>(null); const [busy, setBusy] = useState(false);
  const load = useCallback(() => {
    setLoadErr(null); setO(null);
    api.scheduleOptions({ assetId: asset.id }).then((x) => { setO(x); setV(initialValues(x, schedule)); }, (e) => setLoadErr(errText(e)));
  }, [asset.id, schedule]);
  useEffect(load, [load]);

  const set = (p: Partial<FormValues>) => { setV((x) => x && { ...x, ...p }); setErrors((e) => { const n = { ...e }; for (const k of Object.keys(p) as (keyof FormValues)[]) delete n[k]; return n; }); setFormErr(null); };
  // an existing schedule may point at a checklist that is no longer offered (e.g. unpublished): keep it selectable so the form doesn't silently change it
  const templates = useMemo(() => (o ? (schedule && !o.templates.some((t) => t.id === schedule.templateId) ? [{ id: schedule.templateId, name: schedule.templateName, publishedVersion: 0 }, ...o.templates] : o.templates) : []), [o, schedule]);

  const submit = async (e: FormEvent) => {
    e.preventDefault(); if (!o || !v || busy) return;
    const errs = validateRule(v, { meterType: o.meterType, today: todayIn(o.siteTimeZoneId), needBaselineMeter: o.latestMeter == null });
    setErrors(errs); if (Object.keys(errs).length) { focusFirstError(errs); return; }
    setBusy(true); setFormErr(null);
    try {
      const dto = { assetId: asset.id, ...ruleBody(v), ...baselineBody(v) };
      onSaved(schedule ? await api.updateSchedule(schedule.id, dto) : await api.createSchedule(dto));
    } catch (err) { setFormErr(errText(err)); } finally { setBusy(false); }
  };

  const preview = o && v ? previewNextDue({ trigger: v.trigger, intervalDays: toNum(v.intervalDays), meterInterval: toNum(v.meterInterval), meterType: o.meterType, baselineDate: v.lastCompletedOn || null, baselineMeter: toNum(v.lastCompletedMeter), leadTimeDays: toNum(v.leadTimeDays) ?? 0 }) : null;

  return (
    <Sheet title={`${schedule ? "Edit schedule" : "Add schedule"} · ${asset.name}`} onClose={onClose}>
      {loadErr && <div className="hint bad" role="alert">{loadErr} <button type="button" className="btn ghost sm" onClick={load}>Try again</button></div>}
      {!o && !loadErr && <p className="muted" role="status">Loading…</p>}
      {o && v && (
        <form onSubmit={submit} noValidate className="sheet-form">
          <RuleFields v={v} set={set} errors={errors} templates={templates} meterType={o.meterType} />
          <div className="grid2">
            <Field id="sf-lastCompletedOn" label="Counting starts from" error={errors.lastCompletedOn} hint="The date of the last service. Today if the machine is new to the plan.">
              <input {...fp("sf-lastCompletedOn", errors.lastCompletedOn)} type="date" max={todayIn(o.siteTimeZoneId)} value={v.lastCompletedOn} onChange={(e) => set({ lastCompletedOn: e.target.value })} />
            </Field>
            {usesMeter(v.trigger) && hasMeter(o.meterType) && (
              <Field id="sf-lastCompletedMeter" label={`Reading at that service (${meterUnit(o.meterType)})`} error={errors.lastCompletedMeter}
                hint={o.latestMeter != null ? `Prefilled with the latest reading (${fmtNum(o.latestMeter)}). Change it if the last service was earlier.` : "No reading on file yet: enter the current one."}>
                <input {...fp("sf-lastCompletedMeter", errors.lastCompletedMeter)} type="number" inputMode="decimal" min={0} step="any" value={v.lastCompletedMeter} onChange={(e) => set({ lastCompletedMeter: e.target.value })} />
              </Field>
            )}
          </div>
          {preview && <div className="preview" role="status" aria-live="polite">{preview}</div>}
          {formErr && <div className="hint bad" role="alert">{formErr}</div>}
          <div className="row sheet-actions"><button type="button" className="btn ghost" onClick={onClose}>Cancel</button><button type="submit" className="btn primary" disabled={busy}>{busy ? "Saving…" : schedule ? "Save changes" : "Add schedule"}</button></div>
        </form>
      )}
    </Sheet>
  );
}

// ---------------- bulk: one rule for every machine in a category ----------------
const OUTCOME: Record<string, { label: string; pill: "Compliant" | "gray" | "DueSoon" }> = {
  created: { label: "Create", pill: "Compliant" }, exists: { label: "Already scheduled", pill: "gray" }, meter_required: { label: "Needs a reading", pill: "DueSoon" },
};

function BulkSheet({ meta, onClose, onApplied }: { meta: MetaDto; onClose: () => void; onApplied: (r: BulkScheduleResultDto) => void }) {
  const [categoryId, setCategoryId] = useState(""); const [siteId, setSiteId] = useState("");
  const [o, setO] = useState<ScheduleOptionsDto | null>(null); const [optErr, setOptErr] = useState<string | null>(null);
  const tz = meta.sites.find((s) => s.id === siteId)?.timeZoneId ?? meta.sites[0]?.timeZoneId;
  const [v, setV] = useState<FormValues>({ templateId: "", name: "", trigger: "Time", intervalDays: "", meterInterval: "", leadTimeDays: "7", lastCompletedOn: todayIn(tz), lastCompletedMeter: "" });
  const [errors, setErrors] = useState<FieldErrors>({}); const [res, setRes] = useState<BulkScheduleResultDto | null>(null); const [err, setErr] = useState<string | null>(null); const [busy, setBusy] = useState<"preview" | "apply" | null>(null);
  const meterType = o?.meterType ?? "None";

  const clearResult = () => { setRes(null); setErr(null); };
  const pickCategory = (id: string) => {
    setCategoryId(id); setO(null); setOptErr(null); clearResult(); setV((x) => ({ ...x, templateId: "", name: "" }));
    if (!id) return;
    api.scheduleOptions({ categoryId: id }).then((x) => { setO(x); if (!hasMeter(x.meterType)) setV((y) => (y.trigger === "Time" ? y : { ...y, trigger: "Time" })); }, (e) => setOptErr(errText(e)));
  };
  const set = (p: Partial<FormValues>) => { setV((x) => ({ ...x, ...p })); setErrors((e) => { const n = { ...e }; for (const k of Object.keys(p) as (keyof FormValues)[]) delete n[k]; return n; }); clearResult(); };

  const run = async (dryRun: boolean) => {
    if (busy) return;
    const errs = validateRule({ ...v, lastCompletedMeter: "" }, { meterType, today: todayIn(tz), needBaselineMeter: false });
    if (!categoryId) { setErr("Choose a category first."); document.getElementById("sf-category")?.focus(); return; }
    setErrors(errs); if (Object.keys(errs).length) { focusFirstError(errs); return; }
    setBusy(dryRun ? "preview" : "apply"); setErr(null);
    try {
      const r = await api.bulkSchedules({ categoryId, siteId: siteId || null, ...ruleBody(v), lastCompletedOn: v.lastCompletedOn || null, dryRun });
      if (dryRun) { setRes(r); setTimeout(() => document.getElementById("sf-apply")?.focus(), 0); } else onApplied(r);
    } catch (e) { setErr(errText(e)); } finally { setBusy(null); }
  };

  const exists = res?.items.filter((i) => i.outcome === "exists").length ?? 0, needsMeter = res?.items.filter((i) => i.outcome === "meter_required").length ?? 0;
  return (
    <Sheet title="Apply a schedule to a category" onClose={onClose}>
      <p className="hint" style={{ marginTop: 0 }}>One rule for every machine in the category. You see exactly what will happen before anything is saved.</p>
      <form className="sheet-form" noValidate onSubmit={(e) => { e.preventDefault(); void run(true); }}>
        <div className="grid2">
          <Field id="sf-category" label="Category">
            <select {...fp("sf-category")} value={categoryId} onChange={(e) => pickCategory(e.target.value)}>
              <option value="">Choose a category…</option>{meta.categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </Field>
          <Field id="sf-site" label="Site" hint="Leave on “All sites” for the whole category.">
            <select {...fp("sf-site")} value={siteId} onChange={(e) => { setSiteId(e.target.value); clearResult(); }}>
              <option value="">All sites</option>{meta.sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </Field>
        </div>
        {optErr && <div className="hint bad" role="alert">{optErr}</div>}
        {categoryId && !o && !optErr && <p className="muted small" role="status">Loading checklists…</p>}
        {o && (
          <>
            <RuleFields v={v} set={set} errors={errors} templates={o.templates} meterType={o.meterType} />
            <Field id="sf-lastCompletedOn" label="Counting starts from" error={errors.lastCompletedOn} hint="Applies to every machine. Meter schedules count from each machine's own latest reading.">
              <input {...fp("sf-lastCompletedOn", errors.lastCompletedOn)} type="date" max={todayIn(tz)} value={v.lastCompletedOn} onChange={(e) => set({ lastCompletedOn: e.target.value })} />
            </Field>
            <div className="preview" role="note">{describeRule({ trigger: v.trigger, intervalDays: toNum(v.intervalDays), meterInterval: toNum(v.meterInterval), meterType: o.meterType })}. Shows as “Due soon” {toNum(v.leadTimeDays) ?? 0} days before.</div>
          </>
        )}
        {err && <div className="hint bad" role="alert">{err}</div>}
        {res && (
          <div className="card" role="status" aria-live="polite">
            <h5>Preview. Nothing is saved yet</h5>
            <p><b>{res.created}</b> {res.created === 1 ? "schedule" : "schedules"} will be created{res.skipped > 0 && <>, <b>{res.skipped}</b> skipped ({exists} already scheduled, {needsMeter} without a meter reading)</>}.</p>
            {res.items.length === 0 ? <p className="muted small">No machines in that category{siteId ? " at that site" : ""}.</p> : (
              <div className="bulk-list"><table className="tbl"><thead><tr><th>Asset</th><th>Result</th></tr></thead>
                <tbody>{res.items.map((i) => (<tr key={i.assetId}><td data-label="Asset"><b>{i.assetName}</b>{i.message && <div className="small muted">{i.message}</div>}</td><td data-label="Result"><Pill status={OUTCOME[i.outcome].pill} label={OUTCOME[i.outcome].label} /></td></tr>))}</tbody></table></div>
            )}
          </div>
        )}
        <div className="row sheet-actions">
          <button type="button" className="btn ghost" onClick={onClose}>Cancel</button>
          {res && res.created > 0
            ? <button type="button" id="sf-apply" className="btn accent" disabled={!!busy} onClick={() => void run(false)}>{busy === "apply" ? "Applying…" : `Create ${res.created} ${res.created === 1 ? "schedule" : "schedules"}`}</button>
            : <button type="submit" className="btn primary" disabled={!!busy || !o}>{busy === "preview" ? "Checking…" : "Preview"}</button>}
        </div>
      </form>
    </Sheet>
  );
}

// ---------------- /admin/schedules ----------------
export function SchedulesPage() {
  const manage = canManageSchedules(getSession());
  const [meta, setMeta] = useState<MetaDto | null>(null); const [rows, setRows] = useState<ScheduleDto[] | null>(null); const [err, setErr] = useState<string | null>(null);
  const [siteId, setSiteId] = useState(""); const [categoryId, setCategoryId] = useState(""); const [status, setStatus] = useState("all"); const [inactive, setInactive] = useState(false);
  const [edit, setEdit] = useState<ScheduleDto | null>(null); const [bulk, setBulk] = useState(false); const [confirming, setConfirming] = useState<string | null>(null);
  const [toast, say] = useToast();

  useEffect(() => { api.meta().then(setMeta, () => undefined); }, []);
  const load = useCallback(() => {
    setErr(null);
    api.schedules({ siteId: siteId || undefined, categoryId: categoryId || undefined, includeInactive: inactive }).then(setRows, (e) => { setRows([]); setErr(errText(e)); });
  }, [siteId, categoryId, inactive]);
  useEffect(() => { setRows(null); load(); }, [load]);

  const filtered = !!(siteId || categoryId) || status !== "all";
  const shown = rows?.filter((s) => status === "all" || (s.isActive && s.compliance.status === status)) ?? null;
  const deactivate = async (s: ScheduleDto) => {
    try { await api.deactivateSchedule(s.id); setConfirming(null); say(`Deactivated “${s.name}”`); load(); } catch (e) { setConfirming(null); say(errText(e)); }
  };

  return (
    <>
      <div className="row wrap"><h2 className="grow">Schedules</h2>{manage && <button className="btn primary sm" disabled={!meta} onClick={() => setBulk(true)}><Icon n="plus" /> Apply to a category</button>}</div>
      {!manage && <div className="hint">You can see every schedule here. Admins and operations managers change them.</div>}
      <div className="filters" role="group" aria-label="Filter schedules">
        <select className="input" aria-label="Site" value={siteId} onChange={(e) => setSiteId(e.target.value)}><option value="">All sites</option>{meta?.sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select>
        <select className="input" aria-label="Category" value={categoryId} onChange={(e) => setCategoryId(e.target.value)}><option value="">All categories</option>{meta?.categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
        <select className="input" aria-label="Status" value={status} onChange={(e) => setStatus(e.target.value)}>
          <option value="all">Any status</option><option value="Overdue">Overdue</option><option value="DueSoon">Due soon</option><option value="Compliant">Compliant</option>
        </select>
        <label className="chk"><input type="checkbox" checked={inactive} onChange={(e) => setInactive(e.target.checked)} /> Show inactive</label>
      </div>
      {err && <div className="hint bad" role="alert">{err} <button className="btn ghost sm" onClick={() => { setRows(null); load(); }}>Try again</button></div>}
      {shown === null && <p className="muted" role="status" aria-busy="true">Loading…</p>}
      {shown?.length === 0 && !err && (
        <div className="card empty">
          <b>{filtered ? "No schedules match those filters." : "No schedules yet."}</b>
          <p className="muted small">{filtered ? "Clear a filter to see more." : manage ?"Add one from an asset's page, or apply one rule to a whole category." : "An admin or operations manager adds them."}</p>
        </div>
      )}
      {shown && shown.length > 0 && (
        <table className="tbl stack">
          <thead><tr><th>Asset</th><th>Schedule</th><th>Next due</th><th>Status</th>{manage && <th><span className="sr-only">Actions</span></th>}</tr></thead>
          <tbody>{shown.map((s) => (
            <tr key={s.id} className={s.isActive ? "" : "inactive"}>
              <td data-label="Asset"><b>{s.assetName}</b><div className="small muted">{s.siteName}</div></td>
              <td data-label="Schedule"><b>{s.name}</b><div className="small muted">{describeRule(s)} · {s.templateName}</div></td>
              <td data-label="Next due">{s.isActive ? dueText(s) : "—"}</td>
              <td data-label="Status"><SchedulePill s={s} /></td>
              {manage && (
                <td className="acts">{s.isActive && (confirming === s.id
                  ? <><span className="small">Deactivate?</span><button className="btn primary sm" onClick={() => void deactivate(s)}>Yes</button><button className="btn ghost sm" onClick={() => setConfirming(null)}>No</button></>
                  : <><button className="btn ghost sm" onClick={() => setEdit(s)}>Edit</button><button className="btn ghost sm" onClick={() => setConfirming(s.id)}>Deactivate</button></>)}</td>
              )}
            </tr>))}
          </tbody>
        </table>
      )}
      {edit && <ScheduleSheet asset={{ id: edit.assetId, name: edit.assetName }} schedule={edit} onClose={() => setEdit(null)} onSaved={(s) => { setEdit(null); say(`Saved “${s.name}”`); load(); }} />}
      {bulk && meta && <BulkSheet meta={meta} onClose={() => setBulk(false)} onApplied={(r) => { setBulk(false); say(`Created ${r.created} ${r.created === 1 ? "schedule" : "schedules"}${r.skipped ? `, skipped ${r.skipped}` : ""}`); load(); }} />}
      <Toast msg={toast} />
    </>
  );
}

// ---------------- asset drawer section ----------------
export function SchedulesSection({ asset, onChanged }: { asset: { id: string; name: string }; onChanged?: () => void }) {
  const manage = canManageSchedules(getSession());
  const [rows, setRows] = useState<ScheduleDto[] | null>(null); const [err, setErr] = useState<string | null>(null);
  const [form, setForm] = useState<{ schedule?: ScheduleDto } | null>(null); const [confirming, setConfirming] = useState<string | null>(null);
  const [toast, say] = useToast();
  const load = useCallback(() => { setErr(null); api.schedules({ assetId: asset.id }).then(setRows, (e) => { setRows([]); setErr(errText(e)); }); }, [asset.id]);
  useEffect(() => { setRows(null); load(); }, [load]);
  const changed = () => { load(); onChanged?.(); };
  const deactivate = async (s: ScheduleDto) => {
    try { await api.deactivateSchedule(s.id); setConfirming(null); say(`Deactivated “${s.name}”`); changed(); } catch (e) { setConfirming(null); setErr(errText(e)); }
  };
  return (
    <div className="card" aria-labelledby="sched-h">
      <div className="row" style={{ marginBottom: 8 }}><h5 id="sched-h" style={{ margin: 0 }} className="grow">Schedules</h5>{manage && <button className="btn ghost sm" onClick={() => setForm({})}><Icon n="plus" /> Add schedule</button>}</div>
      {rows === null && <p className="muted small" role="status" aria-busy="true">Loading…</p>}
      {err && <div className="hint bad" role="alert">{err} <button className="btn ghost sm" onClick={load}>Try again</button></div>}
      {rows?.length === 0 && !err && <p className="muted small">No schedule yet, so this asset shows as unscheduled.{manage ? " Add one to start tracking when it's due." : ""}</p>}
      {rows?.map((s) => (
        <div key={s.id} className="sched">
          <div className="row"><b className="grow">{s.name}</b><SchedulePill s={s} /></div>
          <div className="small muted">{describeRule(s)} · {s.templateName}</div>
          <div className="small">Next due: <b>{dueText(s)}</b></div>
          {manage && (
            <div className="row acts">{confirming === s.id
              ? <><span className="small grow">Deactivate this schedule?</span><button className="btn primary sm" onClick={() => void deactivate(s)}>Yes, deactivate</button><button className="btn ghost sm" onClick={() => setConfirming(null)}>Keep</button></>
              : <><button className="btn ghost sm" onClick={() => setForm({ schedule: s })}>Edit</button><button className="btn ghost sm" onClick={() => setConfirming(s.id)}>Deactivate</button></>}</div>
          )}
        </div>
      ))}
      {form && <ScheduleSheet asset={asset} schedule={form.schedule} onClose={() => setForm(null)} onSaved={(s) => { setForm(null); say(`Saved “${s.name}”`); changed(); }} />}
      <Toast msg={toast} />
    </div>
  );
}
