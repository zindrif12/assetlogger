import type { ScheduleRequestDto, Trigger } from "../api/types";

// Mirrors the API's schedule rules (design note 0001, section 2): the server stays the authority, this gives instant feedback and drives the mock.
export const TRIGGERS: { value: Trigger; label: string; hint: string }[] = [
  { value: "Time", label: "Every N days", hint: "A fixed number of days after the last service." },
  { value: "Meter", label: "Every N hours / km / cycles", hint: "A fixed amount of use after the last service." },
  { value: "WhicheverFirst", label: "Whichever comes first", hint: "Days or use, whichever is reached first." },
];
export const usesTime = (t: Trigger) => t === "Time" || t === "WhicheverFirst";
export const usesMeter = (t: Trigger) => t === "Meter" || t === "WhicheverFirst";

export const METER_UNIT: Record<string, string> = { Hours: "hours", Kilometres: "km", Cycles: "cycles" };
export const meterUnit = (meterType: string) => METER_UNIT[meterType] ?? meterType.toLowerCase();
export const hasMeter = (meterType: string) => meterType !== "None";

export const SCHEDULE_ERROR_TEXT: Record<string, string> = {
  "validation.required": "Fill in every required field. For a whole category with more than 1,000 machines, narrow it by site.",
  "asset.not_found": "That asset no longer exists. Reload the page.",
  "category.not_found": "That category no longer exists. Reload the page.",
  "template.not_found": "That checklist no longer exists. Pick another one.",
  "schedule.not_found": "That schedule no longer exists. Reload the list.",
  "schedule.template_mismatch": "That checklist belongs to a different category. A technician would never be offered it, so the schedule could never be completed.",
  "schedule.template_unpublished": "That checklist has no published version yet. Publish it first.",
  "schedule.interval_days": "Enter how many days between services (at least 1).",
  "schedule.meter_interval": "Enter how much use between services (more than 0).",
  "schedule.meter_type": "This category has no meter, so a meter-based schedule isn't possible. Use days instead.",
  "schedule.lead_time": "Lead time must be between 0 and 90 days.",
  "schedule.baseline_future": "The last service can't be in the future.",
  "schedule.meter_required": "Enter the current meter reading: this schedule counts use from it.",
  "schedule.duplicate": "This asset already has an active schedule on that checklist. Edit it, or deactivate it first. If you were applying to a category, run the preview again.",
  "schedule.asset_immutable": "A schedule can't be moved to another asset. Deactivate it and create a new one.",
};
export const scheduleErrorText = (code: string | null | undefined, fallback: string) => (code && SCHEDULE_ERROR_TEXT[code]) || fallback;

/** Today's date (YYYY-MM-DD) in a time zone. Falls back to the device's own date if the zone is unknown. */
export function todayIn(timeZoneId: string | null | undefined): string {
  try { return new Intl.DateTimeFormat("en-CA", { timeZone: timeZoneId ?? undefined, year: "numeric", month: "2-digit", day: "2-digit" }).format(new Date()); }
  catch { return new Date().toISOString().slice(0, 10); }
}
/** The calendar date (YYYY-MM-DD) an instant falls on in a time zone. */
export function dateIn(iso: string, timeZoneId: string | null | undefined): string {
  try { return new Intl.DateTimeFormat("en-CA", { timeZone: timeZoneId ?? undefined, year: "numeric", month: "2-digit", day: "2-digit" }).format(new Date(iso)); }
  catch { return iso.slice(0, 10); }
}
export function addDays(ymd: string, days: number): string {
  const d = new Date(`${ymd}T00:00:00Z`); d.setUTCDate(d.getUTCDate() + days); return d.toISOString().slice(0, 10);
}
export const fmtYmd = (ymd: string) => new Date(`${ymd}T00:00:00Z`).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric", timeZone: "UTC" });
export const fmtNum = (n: number) => n.toLocaleString(undefined, { maximumFractionDigits: 2 });

export interface RuleFields { trigger: Trigger; intervalDays: number | null; meterInterval: number | null; meterType: string }

/** "Every 90 days", "Every 500 hours", "Every 90 days or 500 hours, whichever comes first". */
export function describeRule(r: RuleFields): string {
  const days = r.intervalDays != null ? `${fmtNum(r.intervalDays)} day${r.intervalDays === 1 ? "" : "s"}` : "";
  const use = r.meterInterval != null ? `${fmtNum(r.meterInterval)} ${meterUnit(r.meterType)}` : "";
  if (r.trigger === "Time") return `Every ${days}`;
  if (r.trigger === "Meter") return `Every ${use}`;
  return `Every ${days} or ${use}, whichever comes first`;
}

/** Plain-language next-due sentence from the form values. The server computes the real figure; for a meter-only rule the date is a projection from usage, so it isn't promised here. */
export function previewNextDue(r: RuleFields & { baselineDate: string | null; baselineMeter: number | null; leadTimeDays: number }): string | null {
  const needsDate = usesTime(r.trigger), needsMeter = usesMeter(r.trigger);
  const date = needsDate && r.baselineDate && r.intervalDays != null && r.intervalDays > 0 ? fmtYmd(addDays(r.baselineDate, r.intervalDays)) : null;
  const meter = needsMeter && r.baselineMeter != null && r.meterInterval != null && r.meterInterval > 0 ? `${fmtNum(r.baselineMeter + r.meterInterval)} ${meterUnit(r.meterType)}` : null;
  let s: string;
  if (r.trigger === "Time") s = date ? `Next due ${date}` : "";
  else if (r.trigger === "Meter") s = meter ? `Next due at ${meter}. The date is worked out from how fast the machine is used.` : "";
  else s = date && meter ? `Next due ${date} or at ${meter}, whichever comes first` : "";
  if (!s) return null;
  return `${s}${s.endsWith(".") ? "" : "."} It shows as "Due soon" ${r.leadTimeDays} day${r.leadTimeDays === 1 ? "" : "s"} before.`;
}

export interface FormValues {
  templateId: string; name: string; trigger: Trigger; intervalDays: string; meterInterval: string; leadTimeDays: string;
  lastCompletedOn: string; lastCompletedMeter: string;
}
export type FieldErrors = Partial<Record<keyof FormValues, string>>;
const num = (s: string) => (s.trim() === "" ? null : Number(s));

/** Checks the rule the way the server will. `needBaselineMeter`: a meter rule with no reading on file must be given one. */
export function validateRule(v: FormValues, o: { meterType: string; today: string; needBaselineMeter: boolean }): FieldErrors {
  const e: FieldErrors = {};
  if (!v.templateId) e.templateId = "Pick a checklist.";
  if (!v.name.trim()) e.name = "Give the schedule a name.";
  if (usesTime(v.trigger)) { const n = num(v.intervalDays); if (n == null || !Number.isInteger(n) || n < 1) e.intervalDays = SCHEDULE_ERROR_TEXT["schedule.interval_days"]; }
  if (usesMeter(v.trigger)) {
    if (!hasMeter(o.meterType)) e.trigger = SCHEDULE_ERROR_TEXT["schedule.meter_type"];
    const n = num(v.meterInterval); if (n == null || Number.isNaN(n) || n <= 0) e.meterInterval = SCHEDULE_ERROR_TEXT["schedule.meter_interval"];
    const m = num(v.lastCompletedMeter);
    if (o.needBaselineMeter && m == null) e.lastCompletedMeter = SCHEDULE_ERROR_TEXT["schedule.meter_required"];
    if (m != null && (Number.isNaN(m) || m < 0)) e.lastCompletedMeter = "Enter a reading of 0 or more.";
  }
  const lead = num(v.leadTimeDays); if (lead == null || !Number.isInteger(lead) || lead < 0 || lead > 90) e.leadTimeDays = SCHEDULE_ERROR_TEXT["schedule.lead_time"];
  if (v.lastCompletedOn && v.lastCompletedOn > o.today) e.lastCompletedOn = SCHEDULE_ERROR_TEXT["schedule.baseline_future"];
  return e;
}

/** The fields a rule needs and nothing else: switching trigger never sends a stale interval. */
export function ruleBody(v: FormValues): Pick<ScheduleRequestDto, "templateId" | "name" | "trigger" | "intervalDays" | "meterInterval" | "leadTimeDays"> {
  return {
    templateId: v.templateId, name: v.name.trim(), trigger: v.trigger,
    intervalDays: usesTime(v.trigger) ? num(v.intervalDays) : null,
    meterInterval: usesMeter(v.trigger) ? num(v.meterInterval) : null,
    leadTimeDays: Number(v.leadTimeDays),
  };
}
export const baselineBody = (v: FormValues): Pick<ScheduleRequestDto, "lastCompletedOn" | "lastCompletedMeter"> =>
  ({ lastCompletedOn: v.lastCompletedOn || null, lastCompletedMeter: usesMeter(v.trigger) ? num(v.lastCompletedMeter) : null });
