"""AssetLogger API smoke test — run against a live API after every change.

    python scripts/smoke.py                      # http://localhost:8080
    python scripts/smoke.py --base http://host:port

Needs the dev seed with real hashes (scripts/reset-dev-db.ps1). Standard library only.
Re-runnable: the capture meter is taken from the scan context (latest + 50), so it always goes up.
Note that every run appends one real service log for GEN-02 (logs are append-only); reset the DB to start clean.
Exits 1 if any check fails.
"""
import argparse, datetime, hashlib, json, sys, urllib.error, urllib.parse, urllib.request, uuid

p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
p.add_argument("--base", default="http://localhost:8080")
B = p.parse_args().base.rstrip("/")

# Fixed ids from db/seed_dev.sql
GEN_TOKEN, POOL_TOKEN = "GEN02demoTokenAbc123XYZq", "POOLdemoTokenUnbound0001"
GEN = "019930a0-0000-7000-8000-000000000041"
VER = "019930a0-0000-7000-8000-000000000071"
ITEM = lambda n: f"019930a0-0000-7000-8000-0000000000{n}"
TECH = {"email": "ruwan@serendib.example", "pin": "2468"}
ADMIN = {"email": "admin@serendib.example", "password": "Admin123!"}
SUPERVISOR = {"email": "chaminda@serendib.example", "pin": "2468"}

failures = []

def call(method, path, body=None, token=None, raw=None, ctype=None):
    h = {}
    if token: h["Authorization"] = f"Bearer {token}"
    data = None
    if body is not None: data = json.dumps(body).encode(); h["Content-Type"] = "application/json"
    if raw is not None: data = raw; h["Content-Type"] = ctype
    req = urllib.request.Request(path if path.startswith("http") else B + path, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(req) as r: code, txt, ct = r.status, r.read().decode(), r.headers.get("Content-Type", "")
    except urllib.error.HTTPError as e: code, txt, ct = e.code, e.read().decode(), e.headers.get("Content-Type", "")
    except urllib.error.URLError as e: sys.exit(f"cannot reach {B}: {e.reason} — is the API running?")
    try: j = json.loads(txt) if txt and "json" in ct else txt
    except ValueError: j = txt
    return code, j, ct

def check(label, ok, detail=""):
    print(f"  {'PASS' if ok else 'FAIL'}  {label}" + (f"   ({detail})" if detail and not ok else ""))
    if not ok: failures.append(label)
    return ok

def problems(j): return [x.get("code") for x in (j or {}).get("problems", [])] if isinstance(j, dict) else []

print(f"AssetLogger smoke against {B}")

print("\n[health]")
c, j, _ = call("GET", "/readyz"); check("GET /readyz -> 200", c == 200, c)
c, j, _ = call("GET", "/healthz"); check("GET /healthz -> 200", c == 200, c)

print("\n[scan]")
c, gen, _ = call("GET", f"/api/v1/scan/{GEN_TOKEN}")
check("GEN-02 resolves", c == 200 and gen.get("outcome") == "resolved", f"{c} {str(gen)[:120]}")
check("GEN-02 carries the published template v1", (gen.get("template") or {}).get("id") == VER)
latest = gen.get("latestMeter") or 12847
c, j, _ = call("GET", f"/api/v1/scan/{POOL_TOKEN}"); check("POOL tag is unbound", c == 200 and j.get("outcome") == "unbound", f"{c} {j}")
c, j, _ = call("GET", "/api/v1/scan/doesNotExist0000000000"); check("unknown token -> 404 not_found", c == 404 and j.get("outcome") == "not_found", f"{c} {j}")
check("404 body is a ScanContextDto with a message (KI-01)", isinstance(j, dict) and j.get("asset") is None and bool(j.get("message")), j)
c, j, ct = call("GET", f"/t/{GEN_TOKEN}")
check("label URL /t/{token} is the SPA (text/html)", c == 200 and ct.startswith("text/html"),
      f"{c} {ct} — expected when the API serves the built client (ASPNETCORE_WEBROOT=clients/app/dist or wwwroot)")

print("\n[auth]")
c, j, _ = call("POST", "/api/v1/auth/pin", {"email": TECH["email"], "pin": "0000"}); check("wrong PIN -> 401", c == 401, c)
c, s, _ = call("POST", "/api/v1/auth/pin", TECH)
if not check("technician PIN login -> 200", c == 200, f"{c} {s}"): sys.exit("cannot continue without a technician session")
tech = s["accessToken"]

print("\n[capture]")
now = datetime.datetime.now(datetime.timezone.utc).isoformat()
photo = b"\x89PNG\r\n\x1a\nsmoke-belt-photo-" + uuid.uuid4().bytes
sha = hashlib.sha256(photo).hexdigest()

def capture(sub, meter, with_photo=True, ref=None):
    return call("POST", "/api/v1/captures", {
        "submissionId": sub, "assetId": GEN, "templateVersionId": VER, "capturedAt": now,
        "responses": [{"itemId": ITEM(81), "bool": True, "numeric": None, "text": None},
                      {"itemId": ITEM(82), "bool": None, "numeric": 82.5, "text": None},
                      {"itemId": ITEM(85), "bool": None, "numeric": None, "text": "smoke test"}],
        "readings": [{"meterType": "Hours", "value": meter}],
        "attachments": [{"clientRef": ref or str(uuid.uuid4()), "itemId": ITEM(83), "contentType": "image/png",
                         "sizeBytes": len(photo), "sha256": sha, "capturedAt": now}] if with_photo else [],
        "notes": "smoke", "supersedesLogId": None, "correlationId": "smoke-" + sub[:8]}, tech)

meter = float(latest) + 50
sub, ref = str(uuid.uuid4()), str(uuid.uuid4())
c, r1, _ = capture(sub, meter, ref=ref)
if check(f"capture at meter {meter:g} -> 201", c == 201 and r1.get("alreadyExisted") is False, f"{c} {r1}"):
    c, r2, _ = capture(sub, meter, ref=ref)
    check("same submissionId -> 200 alreadyExisted", c == 200 and r2.get("alreadyExisted") is True, f"{c} {r2}")
    check("replay returns the original logId", r2.get("logId") == r1["logId"])
    check("replay upload slots keep the device clientRef", [u["clientRef"] for u in r2.get("uploads", [])] == [ref])
    for u in r1["uploads"]:
        c, _, _ = call("PUT", u["putUrl"], raw=photo, ctype="image/png"); check("presigned PUT of the photo -> 200", c == 200, c)
        c, j, _ = call("POST", f"/api/v1/captures/{r1['logId']}/attachments/confirm", {"attachmentId": u["attachmentId"], "sha256": sha}, tech)
        check("confirm attachment -> 204", c == 204, f"{c} {j}")

c, j, _ = capture(str(uuid.uuid4()), 12000); check("meter 12000 -> 422 reading.decreasing", c == 422 and "reading.decreasing" in problems(j), f"{c} {j}")
c, j, _ = capture(str(uuid.uuid4()), meter + 10, with_photo=False); check("missing mandatory photo -> 422 capture.mandatory", c == 422 and "capture.mandatory" in problems(j), f"{c} {j}")

print("\n[admin]")
c, s, _ = call("POST", "/api/v1/auth/session", ADMIN)
if not check("admin password login -> 200", c == 200, f"{c} {s}"): sys.exit("cannot continue without an admin session")
adm = s["accessToken"]
c, d, _ = call("GET", "/api/v1/dashboard", token=adm)
SEEDED = {f"019930a0-0000-7000-8000-0000000000{n}" for n in range(41, 47)}   # registration checks add assets on every run
check("dashboard -> 200 with the 6 seeded assets", c == 200 and SEEDED <= {a["id"] for a in d.get("assets") or []}, f"{c} {str(d)[:160]}")
row = next((a for a in (d.get("assets") or []) if a["id"] == GEN), {})
check("GEN-02 is Compliant after the capture", row.get("compliance") == "Compliant", row.get("compliance"))
c, h, _ = call("GET", f"/api/v1/assets/{GEN}/history", token=adm)
top = h[0] if c == 200 and h else {}
check("history -> 200, newest entry is this capture", top.get("logId") == (r1 or {}).get("logId"), f"{c} {str(h)[:160]}")
check("history entry has the reading and a received photo",
      [x["value"] for x in top.get("readings", [])] == [meter] and any(a["received"] for a in top.get("attachments", [])))
c, _, _ = call("GET", "/api/v1/tags", token=tech); check("technician on a manage route -> 403", c == 403, c)

print("\n[registration policy] (KI-02)")
SITE, PUMP = "019930a0-0000-7000-8000-000000000011", "019930a0-0000-7000-8000-000000000036"
def new_asset(name, tag_id=None, **extra):
    dto = {"name": name, "siteId": SITE, "categoryId": PUMP, "location": None, "make": None, "model": None, "serialNumber": None,
           "criticality": "Medium", "installDate": None, "warrantyExpiry": None, "bindTagId": tag_id, "parentAssetId": None}
    dto.update(extra); return dto
c, j, _ = call("POST", "/api/v1/assets", new_asset("Smoke: technician attempt"), tech); check("technician registering an asset -> 403", c == 403, f"{c} {j}")
c, s, _ = call("POST", "/api/v1/auth/pin", SUPERVISOR)
if check("supervisor PIN login -> 200 (role Supervisor)", c == 200 and s.get("role") == "Supervisor", f"{c} {s}"):
    sup = s["accessToken"]
    c, b, _ = call("POST", "/api/v1/tags/batches", {"quantity": 1, "assetId": None}, adm)   # a blank pool tag, as stuck on the machine
    pool = b["tags"][0] if c == 200 else None
    name = f"Smoke pump {uuid.uuid4().hex[:6]}"
    c, j, _ = call("POST", "/api/v1/assets", new_asset(name, pool and pool["id"], make="Grundfos", model="CR 32", serialNumber=f"SMK-{uuid.uuid4().hex[:8]}", initialMeter=880), sup)
    check("supervisor registers an asset and binds the pool tag -> 201", c == 201 and isinstance(j, dict) and j.get("id"), f"{c} {j}")
    if pool:
        c, j, _ = call("GET", f"/api/v1/scan/{pool['token']}")
        a = j.get("asset") or {}
        check("the bound tag now resolves to the new asset", c == 200 and a.get("name") == name, f"{c} {str(j)[:160]}")
        print("\n[registration pack] (KI-03)")
        check("pack fields saved to the asset (make, model, serial)", a.get("make") == "Grundfos" and a.get("model") == "CR 32" and (a.get("serialNumber") or "").startswith("SMK-"), a)
        check("entered meter is the asset's first reading (880 hours)", j.get("latestMeter") == 880 and j.get("latestMeterType") == "Hours", f"{j.get('latestMeter')} {j.get('latestMeterType')}")
    FIRE = "019930a0-0000-7000-8000-000000000035"
    for label, dto, code in [("negative meter", new_asset(f"Smoke neg {uuid.uuid4().hex[:6]}", initialMeter=-5), "reading.negative"),
                             ("meter on a no-meter category", new_asset(f"Smoke fire {uuid.uuid4().hex[:6]}", categoryId=FIRE, initialMeter=10), "reading.no_meter")]:
        c, j, _ = call("POST", "/api/v1/assets", dto, sup)
        check(f"{label} -> 422 {code}", c == 422 and isinstance(j, dict) and j.get("code") == code, f"{c} {j}")
        c, found, _ = call("GET", f"/api/v1/assets?q={urllib.parse.quote(dto['name'])}", token=adm)
        check(f"... and no asset was created for the {label}", c == 200 and found == [], f"{c} {found}")
    c, _, _ = call("GET", "/api/v1/tags", token=sup); check("supervisor on a manage route -> 403", c == 403, c)

    print("\n[duplicate serial]")
    SEEDED_SERIAL = "CH-8842-A"   # Chiller -- main
    for serial in (SEEDED_SERIAL, SEEDED_SERIAL.lower()):
        nm = f"Smoke dup {uuid.uuid4().hex[:6]}"
        c, j, _ = call("POST", "/api/v1/assets", new_asset(nm, serialNumber=serial), sup)
        check(f"form: existing serial '{serial}' -> 422 asset.duplicate_serial", c == 422 and isinstance(j, dict) and j.get("code") == "asset.duplicate_serial", f"{c} {j}")
        c, found, _ = call("GET", f"/api/v1/assets?q={urllib.parse.quote(nm)}", token=adm); check("... and no asset was created", found == [], found)
    # Race: the same new serial from several devices at once. Exactly one wins; the rest are 422, never 500.
    from concurrent.futures import ThreadPoolExecutor
    race_serial = f"SMK-RACE-{uuid.uuid4().hex[:8]}"
    with ThreadPoolExecutor(8) as pool:
        codes = sorted(pool.map(lambda i: call("POST", "/api/v1/assets", new_asset(f"Smoke race {i} {race_serial}", serialNumber=race_serial), sup)[0], range(8)))
    check("form: 8 concurrent registrations of one new serial -> one 201, seven 422", codes == [201] + [422] * 7, codes)
    csv = lambda *rows: ("name,site,category,serial\n" + "\n".join(rows)).encode()
    c, j, _ = call("POST", "/api/v1/assets/import?dryRun=false", raw=csv(f"Smoke import {uuid.uuid4().hex[:6]},Colombo,Pump,{SEEDED_SERIAL}"), ctype="text/csv", token=adm)
    check("import: existing serial -> 422 asset.duplicate_serial", c == 422 and isinstance(j, dict) and j.get("code") == "asset.duplicate_serial", f"{c} {j}")
    check("... naming the line and serial", isinstance(j, dict) and any("line 2" in e and SEEDED_SERIAL in e for e in j.get("errors", [])), j)
    c, j, _ = call("POST", "/api/v1/assets/import?dryRun=true", raw=csv(f"Smoke import {uuid.uuid4().hex[:6]},Colombo,Pump,{SEEDED_SERIAL}"), ctype="text/csv", token=adm)
    check("import dry run: existing serial listed, nothing saved (200)", c == 200 and j.get("dryRun") is True and any(SEEDED_SERIAL in e for e in j.get("errors", [])), f"{c} {j}")
    tag6 = uuid.uuid4().hex[:6]
    c, j, _ = call("POST", "/api/v1/assets/import?dryRun=false", raw=csv(f"Smoke blank A {tag6},Colombo,Pump,", f"Smoke blank B {tag6},Colombo,Pump,"), ctype="text/csv", token=adm)
    check("import: two rows with a blank serial -> both created", c == 200 and j.get("created") == 2 and not j.get("errors"), f"{c} {j}")

print("\n[history export] (KI-04)")
def fetch_raw(path, token=None):
    req = urllib.request.Request(B + path, headers={"Authorization": f"Bearer {token}"} if token else {})
    try:
        with urllib.request.urlopen(req) as r: return r.status, r.read(), r.headers
    except urllib.error.HTTPError as e: return e.code, e.read(), e.headers
c, _, _ = fetch_raw("/api/v1/reports/history.xlsx"); check("export without a token -> 401", c == 401, c)
c, body, hdr = fetch_raw("/api/v1/reports/history.xlsx", adm)
check("export with the bearer token -> 200 xlsx", c == 200 and "spreadsheetml" in hdr.get("Content-Type", "") and body[:2] == b"PK", f"{c} {hdr.get('Content-Type')} {body[:8]!r}")
check("export names the file (Content-Disposition)", "service-history-" in hdr.get("Content-Disposition", ""), hdr.get("Content-Disposition"))

print("\n[revoked tag] (KI-01)")
# A fresh pool tag, revoked straight away: leaves the demo tags alone and never trips the one-active-tag index.
c, b, _ = call("POST", "/api/v1/tags/batches", {"quantity": 1, "assetId": None}, adm)
if check("issue a pool tag -> 200", c == 200 and len(b.get("tags", [])) == 1, f"{c} {b}"):
    t = b["tags"][0]
    c, _, _ = call("POST", f"/api/v1/tags/{t['id']}/revoke?reissue=false", token=adm); check("revoke it -> 200", c == 200, c)
    c, j, _ = call("GET", f"/api/v1/scan/{t['token']}")
    check("revoked token -> 410 outcome revoked with a message", c == 410 and isinstance(j, dict) and j.get("outcome") == "revoked" and bool(j.get("message")), f"{c} {j}")

print("\n[templates] (#28)")
# A fresh template with no category, so the scan context's per-category template lookup never picks it up.
c, t, _ = call("POST", "/api/v1/templates", {"name": f"Smoke template {uuid.uuid4().hex[:6]}", "categoryId": None, "purpose": "inspection"}, adm)
if check("create a template -> 201 with a draft v1", c == 201 and bool(t.get("versionId")), f"{c} {t}"):
    v1 = t["versionId"]
    item = lambda prompt, typ, **kw: {"prompt": prompt, "type": typ, "mandatory": True, "min": None, "max": None, "choices": None, "mapsTo": None, **kw}
    c, a, _ = call("POST", f"/api/v1/templates/versions/{v1}/items", item("Guard in place?", "bool"), adm)
    check("add an item to the draft -> 201, sequence 1", c == 201 and a.get("sequence") == 1, f"{c} {a}")
    c, a, _ = call("POST", f"/api/v1/templates/versions/{v1}/items", item("Bearing temperature (C)", "numeric", min=10, max=90), adm)
    check("add a second item -> 201, sequence 2", c == 201 and a.get("sequence") == 2, f"{c} {a}")
    c, _, _ = call("POST", f"/api/v1/templates/versions/{v1}/publish", token=adm); check("publish v1 -> 204", c == 204, c)
    c, j, _ = call("POST", f"/api/v1/templates/versions/{v1}/items", item("Too late", "text"), adm)
    check("add an item to the published v1 -> 422 template.published", c == 422 and isinstance(j, dict) and j.get("code") == "template.published", f"{c} {j}")
    c, n, _ = call("POST", f"/api/v1/templates/versions/{v1}/next", token=adm)
    if check("next draft -> 201 v2", c == 201 and n.get("version") == 2, f"{c} {n}"):
        c, a, _ = call("POST", f"/api/v1/templates/versions/{n['versionId']}/items", item("Belt tension OK?", "bool"), adm)
        check("add an item to v2 -> 201, sequence 3 after the two copied items", c == 201 and a.get("sequence") == 3, f"{c} {a}")
        c, ts, _ = call("GET", "/api/v1/templates", token=adm)
        mine = next((x for x in ts if x.get("id") == t["templateId"]), {}) if c == 200 else {}
        counts = [len(v["dto"]["items"]) for v in mine.get("versions", [])]
        check("list: v1 still has 2 items, v2 has 3", counts == [2, 3], f"{c} {counts}")

print("\n[schedules] (design note 0001, #17)")
GENERATOR, BENTOTA = "019930a0-0000-7000-8000-000000000031", "019930a0-0000-7000-8000-000000000012"
FIRE_CAT = "019930a0-0000-7000-8000-000000000035"
run = uuid.uuid4().hex[:6]
code_of = lambda j: j.get("code") if isinstance(j, dict) else None

def new_draft_template(name, category):
    # Drafts only: adding items to a new template is the template editor's job (issue #7), the seeded 500-hour service is the published one.
    c, t, _ = call("POST", "/api/v1/templates", {"name": name, "categoryId": category, "purpose": "Inspection"}, adm)
    return t["templateId"] if c == 201 else None

def new_generator(name, site=SITE, meter=None):
    c, a, _ = call("POST", "/api/v1/assets", new_asset(name, categoryId=GENERATOR, siteId=site, initialMeter=meter), adm)
    return a["id"] if c == 201 else None

tpl = "019930a0-0000-7000-8000-000000000061"   # seeded 500-hour service: Generator, inspection, v1 published
tpl_draft = new_draft_template(f"Smoke draft {run}", GENERATOR)
tpl_pump = new_draft_template(f"Smoke pump {run}", PUMP)
gen_a = new_generator(f"Smoke gen A {run}", meter=1000)
if not check("fixtures: generator draft + pump draft template, generator with a 1000 h reading", all([tpl, tpl_draft, tpl_pump, gen_a])):
    sys.exit("cannot continue the schedule checks without fixtures")

def sched(asset, template, **kw):
    dto = {"assetId": asset, "templateId": template, "name": f"Smoke 500 h {run}", "trigger": "WhicheverFirst", "intervalDays": 90, "meterInterval": 500,
           "leadTimeDays": 14, "lastCompletedOn": None, "lastCompletedMeter": None}
    dto.update(kw); return call("POST", "/api/v1/schedules", dto, adm)

# options: what the form offers
c, o, _ = call("GET", f"/api/v1/schedules/options?assetId={gen_a}", token=adm)
check("options by asset -> 200 with the category, its meter type, the site zone and the latest meter",
      c == 200 and o.get("categoryId") == GENERATOR and o.get("meterType") == "Hours" and o.get("siteTimeZoneId") == "Asia/Colombo" and o.get("latestMeter") == 1000, f"{c} {o}")
ids = [t["id"] for t in o.get("templates", [])] if isinstance(o, dict) else []
check("options list the published inspection template, not the unpublished draft", tpl in ids and tpl_draft not in ids and tpl_pump not in ids, ids)
c, o, _ = call("GET", f"/api/v1/schedules/options?categoryId={GENERATOR}", token=adm)
check("options by category -> 200 (no asset, no meter)", c == 200 and o.get("assetId") is None and o.get("latestMeter") is None and tpl in [t["id"] for t in o.get("templates", [])], f"{c} {o}")
c, o, _ = call("GET", "/api/v1/schedules/options", token=adm); check("options with neither asset nor category -> 422 validation.required", c == 422 and code_of(o) == "validation.required", f"{c} {o}")
c, _, _ = call("GET", f"/api/v1/schedules/options?assetId={gen_a}", token=tech); check("options for a technician -> 200 (read)", c == 200, c)

# a new asset has no schedule: Unscheduled, and it flips once one is created
c, found, _ = call("GET", f"/api/v1/assets?q={urllib.parse.quote(f'Smoke gen A {run}')}", token=adm)
check("an asset with no schedule is Unscheduled", c == 200 and [a["compliance"] for a in found] == ["Unscheduled"], f"{c} {found}")

# create
c, s1, _ = sched(gen_a, tpl)
ok = check("create (whichever first, baseline today) -> 201", c == 201 and isinstance(s1, dict) and s1.get("id"), f"{c} {s1}")
if ok:
    check("... carries the asset, template, category meter type and both limits",
          s1["assetId"] == gen_a and s1["templateId"] == tpl and s1["meterType"] == "Hours" and s1["trigger"] == "WhicheverFirst" and s1["intervalDays"] == 90 and s1["meterInterval"] == 500 and s1["isActive"] is True, s1)
    check("... baseline is the latest reading, so next due is +500 h and ~90 days ahead",
          s1["lastCompletedMeter"] == 1000 and s1["nextDueMeter"] == 1500 and s1["nextDueAt"] is not None and s1["compliance"]["status"] == "Compliant", s1)
    c, found, _ = call("GET", f"/api/v1/assets?q={urllib.parse.quote(f'Smoke gen A {run}')}", token=adm)
    check("the asset list now shows it Compliant", [a["compliance"] for a in found] == ["Compliant"], found)
    c, j, _ = call("GET", f"/api/v1/schedules?assetId={gen_a}", token=adm)
    check("list by asset -> 200 with the schedule", c == 200 and [x["id"] for x in j] == [s1["id"]], f"{c} {j}")
    c, j, _ = call("GET", f"/api/v1/schedules?categoryId={GENERATOR}&siteId={SITE}", token=adm)
    check("list by category and site includes it", c == 200 and s1["id"] in [x["id"] for x in j], f"{c} {str(j)[:160]}")
    c, j, _ = call("GET", f"/api/v1/schedules?siteId={BENTOTA}&categoryId={GENERATOR}", token=adm)
    check("list filtered to another site excludes it", c == 200 and s1["id"] not in [x["id"] for x in j], f"{c} {str(j)[:160]}")
    seeded = next((x for x in call("GET", f"/api/v1/schedules?assetId={GEN}", token=adm)[1] or [] if x["id"] == "019930a0-0000-7000-8000-000000000091"), {})
    check("the seeded GEN-02 schedule is listed, whichever-first, advanced by the capture above (Compliant)",
          seeded.get("trigger") == "WhicheverFirst" and seeded.get("meterType") == "Hours" and seeded.get("lastCompletedMeter") == meter and seeded.get("compliance", {}).get("status") == "Compliant", seeded)
    c, j, _ = sched(gen_a, tpl, name="Same template again"); check("same asset + template again -> 422 schedule.duplicate", c == 422 and code_of(j) == "schedule.duplicate", f"{c} {j}")

c, j, _ = sched(gen_a, tpl_pump, name="Wrong category"); check("template of another category -> 422 schedule.template_mismatch", c == 422 and code_of(j) == "schedule.template_mismatch", f"{c} {j}")
c, j, _ = sched(gen_a, tpl_draft, name="Draft only"); check("template with no published version -> 422 schedule.template_unpublished", c == 422 and code_of(j) == "schedule.template_unpublished", f"{c} {j}")
c, j, _ = sched(gen_a, str(uuid.uuid4()), name="No such template"); check("unknown template -> 422 template.not_found", c == 422 and code_of(j) == "template.not_found", f"{c} {j}")
c, j, _ = sched(str(uuid.uuid4()), tpl, name="No such asset"); check("unknown asset -> 422 asset.not_found", c == 422 and code_of(j) == "asset.not_found", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="Bad trigger", trigger="Sometimes"); check("unknown trigger -> 422 schedule.trigger", c == 422 and code_of(j) == "schedule.trigger", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="No interval", trigger="Time", intervalDays=None); check("time trigger without days -> 422 schedule.interval_days", c == 422 and code_of(j) == "schedule.interval_days", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="Huge interval", trigger="Time", intervalDays=99999); check("interval over 10 years -> 422 schedule.interval_days", c == 422 and code_of(j) == "schedule.interval_days", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="Lead", leadTimeDays=400); check("lead time over 90 days -> 422 schedule.lead_time", c == 422 and code_of(j) == "schedule.lead_time", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="  "); check("blank name -> 422 validation.required", c == 422 and code_of(j) == "validation.required", f"{c} {j}")
c, j, _ = sched(gen_a, tpl, name="x" * 161); check("name over 160 characters -> 422 validation.too_long", c == 422 and code_of(j) == "validation.too_long", f"{c} {j}")
fire_asset = None
c, a, _ = call("POST", "/api/v1/assets", new_asset(f"Smoke fire ext {run}", categoryId=FIRE_CAT), adm)
if check("fixture: a fire extinguisher (no meter)", c == 201, f"{c} {a}"):
    c, j, _ = sched(a["id"], tpl, name="Meter on fire", trigger="Meter", intervalDays=None)
    check("meter trigger on a no-meter category -> 422 schedule.meter_type", c == 422 and code_of(j) == "schedule.meter_type", f"{c} {j}")
gen_b = new_generator(f"Smoke gen B {run}")
if check("fixture: a generator with no reading", bool(gen_b)):
    c, j, _ = sched(gen_b, tpl, name="Future", trigger="Time", meterInterval=None, lastCompletedOn=(datetime.date.today() + datetime.timedelta(days=3)).isoformat())
    check("baseline date in the future -> 422 schedule.baseline_future", c == 422 and code_of(j) == "schedule.baseline_future", f"{c} {j}")
    c, j, _ = sched(gen_b, tpl, name="Needs a reading", trigger="Meter", intervalDays=None)
    check("meter trigger with no reading and no baseline meter -> 422 schedule.meter_required", c == 422 and code_of(j) == "schedule.meter_required", f"{c} {j}")
    c, j, _ = sched(gen_b, tpl, name="Time only", trigger="Time", meterInterval=None, lastCompletedOn=(datetime.date.today() - datetime.timedelta(days=100)).isoformat())
    check("time-only schedule with a baseline 100 days ago -> 201 and Overdue", c == 201 and j["compliance"]["status"] == "Overdue", f"{c} {j}")
c, j, _ = call("POST", "/api/v1/schedules", {"assetId": gen_a}, adm); check("malformed body -> 4xx, never 500", 400 <= c < 500, c)

# roles
c, _, _ = call("POST", "/api/v1/schedules", {}, tech); check("technician creating a schedule -> 403", c == 403, c)
c, _, _ = call("POST", "/api/v1/schedules", {}, sup); check("supervisor creating a schedule -> 403", c == 403, c)
c, _, _ = call("GET", "/api/v1/schedules"); check("list without a token -> 401", c == 401, c)

# update + deactivate
if ok:
    c, u, _ = call("PUT", f"/api/v1/schedules/{s1['id']}", {"assetId": gen_a, "templateId": tpl, "name": f"Smoke 250 h {run}", "trigger": "Meter", "intervalDays": None,
                   "meterInterval": 250, "leadTimeDays": 7, "lastCompletedOn": None, "lastCompletedMeter": None}, adm)
    check("update to a meter-only 250 h schedule -> 200, next due recomputed from the same baseline",
          c == 200 and u["trigger"] == "Meter" and u["intervalDays"] is None and u["meterInterval"] == 250 and u["nextDueMeter"] == 1250 and u["nextDueAt"] is None and u["name"].endswith("250 h " + run), f"{c} {u}")
    c, j, _ = call("PUT", f"/api/v1/schedules/{s1['id']}", {"assetId": GEN, "templateId": tpl, "name": "Move", "trigger": "Time", "intervalDays": 30, "meterInterval": None,
                   "leadTimeDays": 7, "lastCompletedOn": None, "lastCompletedMeter": None}, adm)
    check("update that tries to move the schedule to another asset -> 422 schedule.asset_immutable", c == 422 and code_of(j) == "schedule.asset_immutable", f"{c} {j}")
    c, j, _ = call("PUT", f"/api/v1/schedules/{uuid.uuid4()}", {"assetId": gen_a, "templateId": tpl, "name": "x", "trigger": "Time", "intervalDays": 30, "meterInterval": None,
                   "leadTimeDays": 7, "lastCompletedOn": None, "lastCompletedMeter": None}, adm)
    check("update of an unknown schedule -> 422 schedule.not_found", c == 422 and code_of(j) == "schedule.not_found", f"{c} {j}")
    c, _, _ = call("PUT", f"/api/v1/schedules/{s1['id']}", {}, tech); check("technician updating a schedule -> 403", c == 403, c)
    c, _, _ = call("POST", f"/api/v1/schedules/{s1['id']}/deactivate", token=tech); check("technician deactivating a schedule -> 403", c == 403, c)
    c, _, _ = call("POST", f"/api/v1/schedules/{s1['id']}/deactivate", token=adm); check("deactivate -> 204", c == 204, c)
    c, _, _ = call("POST", f"/api/v1/schedules/{s1['id']}/deactivate", token=adm); check("deactivate again -> 204 (idempotent)", c == 204, c)
    c, j, _ = call("GET", f"/api/v1/schedules?assetId={gen_a}", token=adm); check("inactive schedules are hidden from the default list", c == 200 and j == [], f"{c} {j}")
    c, j, _ = call("GET", f"/api/v1/schedules?assetId={gen_a}&includeInactive=true", token=adm)
    check("... and shown with includeInactive=true, Unscheduled", c == 200 and len(j) == 1 and j[0]["isActive"] is False and j[0]["compliance"]["status"] == "Unscheduled", f"{c} {j}")
    c, j, _ = call("PUT", f"/api/v1/schedules/{s1['id']}", {"assetId": gen_a, "templateId": tpl, "name": "Revive", "trigger": "Time", "intervalDays": 30, "meterInterval": None,
                   "leadTimeDays": 7, "lastCompletedOn": None, "lastCompletedMeter": None}, adm)
    check("editing a deactivated schedule -> 422 schedule.inactive", c == 422 and code_of(j) == "schedule.inactive", f"{c} {j}")
    c, j, _ = sched(gen_a, tpl, name="Replacement", trigger="Time", meterInterval=None)
    check("a deactivated schedule frees the template: create again -> 201", c == 201, f"{c} {j}")

# bulk: every generator at Bentota (a site the demo data keeps to itself); one already has a schedule, one has no reading
b1 = new_generator(f"Smoke bulk 1 {run}", site=BENTOTA, meter=200)
b2 = new_generator(f"Smoke bulk 2 {run}", site=BENTOTA)
b3 = new_generator(f"Smoke bulk 3 {run}", site=BENTOTA, meter=300)
if check("fixtures: three generators at Bentota (reading, no reading, reading)", all([b1, b2, b3])):
    c, pre, _ = sched(b3, tpl, name="Already scheduled")
    check("fixture: b3 already has the schedule", c == 201, f"{c} {pre}")
    bulk = lambda dry, **kw: call("POST", "/api/v1/schedules/bulk", {"categoryId": GENERATOR, "siteId": BENTOTA, "templateId": tpl, "name": f"Bulk 500 h {run}", "trigger": "Meter",
                                  "intervalDays": None, "meterInterval": 500, "leadTimeDays": 14, "lastCompletedOn": None, "dryRun": dry, **kw}, adm)
    c, d, _ = bulk(True)
    out = {i["assetId"]: i["outcome"] for i in d.get("items", [])} if isinstance(d, dict) else {}
    check("bulk dry run -> 200, dryRun true; reading -> created, no reading -> meter_required, already scheduled -> exists",
          c == 200 and d.get("dryRun") is True and out.get(b1) == "created" and out.get(b2) == "meter_required" and out.get(b3) == "exists", f"{c} {d}")
    check("... counts add up", d.get("created") == sum(v == "created" for v in out.values()) and d.get("skipped") == sum(v != "created" for v in out.values()), d)
    c, j, _ = call("GET", f"/api/v1/schedules?assetId={b1}", token=adm); check("a dry run wrote nothing", c == 200 and j == [], f"{c} {j}")
    c, d2, _ = bulk(False)
    check("bulk commit -> 200, same outcomes, dryRun false", c == 200 and d2.get("dryRun") is False and {i["assetId"]: i["outcome"] for i in d2.get("items", [])} == out, f"{c} {d2}")
    c, j, _ = call("GET", f"/api/v1/schedules?assetId={b1}", token=adm)
    check("... the schedule now exists on b1 (meter, baseline 200 so due at 700) and not on b2",
          len(j) == 1 and j[0]["nextDueMeter"] == 700 and j[0]["trigger"] == "Meter" and call("GET", f"/api/v1/schedules?assetId={b2}", token=adm)[1] == [], f"{c} {j}")
    c, d3, _ = bulk(False); check("bulk again -> nothing new created (idempotent)", c == 200 and d3.get("created") == 0, f"{c} {d3}")
    c, j, _ = bulk(False, categoryId=str(uuid.uuid4())); check("bulk with an unknown category -> 422 category.not_found", c == 422 and code_of(j) == "category.not_found", f"{c} {j}")
    c, j, _ = bulk(False, siteId=str(uuid.uuid4())); check("bulk with an unknown site -> 422 site.not_found", c == 422 and code_of(j) == "site.not_found", f"{c} {j}")
    c, j, _ = bulk(True, templateId=tpl_pump); check("bulk with a template of another category -> 422 schedule.template_mismatch", c == 422 and code_of(j) == "schedule.template_mismatch", f"{c} {j}")
    c, _, _ = call("POST", "/api/v1/schedules/bulk", {}, tech); check("technician bulk -> 403", c == 403, c)

print(f"\n{'OK' if not failures else 'FAILED'}: {len(failures)} failure(s)" + "".join(f"\n  - {f}" for f in failures))
sys.exit(1 if failures else 0)
