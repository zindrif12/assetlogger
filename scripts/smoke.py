"""AssetLogger API smoke test — run against a live API after every change.

    python scripts/smoke.py                      # http://localhost:8080
    python scripts/smoke.py --base http://host:port

Needs the dev seed with real hashes (scripts/reset-dev-db.ps1). Standard library only.
Re-runnable: the capture meter is taken from the scan context (latest + 50), so it always goes up.
Note that every run appends one real service log for GEN-02 (logs are append-only); reset the DB to start clean.
Exits 1 if any check fails.
"""
from concurrent.futures import ThreadPoolExecutor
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

print("\n[users] (design note 0001)")
run = uuid.uuid4().hex[:8]   # unique per run so smoke stays re-runnable (users are never deleted)
def u_create(email, role="Technician", **extra):
    dto = {"fullName": f"Smoke user {run}", "email": email, "phone": None, "role": role, "password": None, "pin": None}
    dto.update(extra); return call("POST", "/api/v1/users", dto, adm)
def code(j): return j.get("code") if isinstance(j, dict) else None
u_email = f"smoke.{run}@serendib.example"
c, u, _ = u_create(u_email, pin="3917")
if check("admin creates a technician with a PIN -> 201", c == 201 and u.get("role") == "Technician" and u.get("hasPin") is True and u.get("hasPassword") is False and u.get("isActive") is True, f"{c} {u}"):
    check("the response carries no credential or hash", not ({"pin", "password", "pinHash", "passwordHash"} & set(u)) and "3917" not in json.dumps(u), u)
    uid = u["id"]
    c, j, _ = call("POST", "/api/v1/auth/pin", {"email": u_email, "pin": "3917"}); check("the new technician's PIN signs in -> 200", c == 200, f"{c} {j}")
    c, j, _ = call("POST", f"/api/v1/users/{uid}/pin", {"pin": "7253"}, adm); check("reset the PIN -> 204", c == 204, f"{c} {j}")
    c, _, _ = call("POST", "/api/v1/auth/pin", {"email": u_email, "pin": "3917"}); check("... the old PIN -> 401", c == 401, c)
    c, _, _ = call("POST", "/api/v1/auth/pin", {"email": u_email, "pin": "7253"}); check("... the new PIN -> 200", c == 200, c)
    c, j, _ = call("POST", f"/api/v1/users/{uid}/pin", {"pin": "1234"}, adm); check("PIN 1234 -> 422 user.pin_weak", c == 422 and code(j) == "user.pin_weak", f"{c} {j}")
    c, j, _ = call("POST", f"/api/v1/users/{uid}/pin", {"pin": "12a4"}, adm); check("PIN 12a4 -> 422 user.pin_format", c == 422 and code(j) == "user.pin_format", f"{c} {j}")
    c, j, _ = call("POST", f"/api/v1/users/{uid}/password", {"password": "short"}, adm); check("short password -> 422 user.password_weak", c == 422 and code(j) == "user.password_weak", f"{c} {j}")
    c, j, _ = call("PUT", f"/api/v1/users/{uid}", {"fullName": f"Smoke user {run}", "phone": None, "role": "Admin"}, adm)
    check("technician -> Admin without a password -> 422 user.credential_required", c == 422 and code(j) == "user.credential_required", f"{c} {j}")
    c, j, _ = call("PUT", f"/api/v1/users/{uid}", {"fullName": f"Smoke renamed {run}", "phone": "0771234567", "role": "supervisor"}, adm)
    check("edit name, phone and role (case-insensitive) -> 200", c == 200 and j.get("fullName") == f"Smoke renamed {run}" and j.get("phone") == "0771234567" and j.get("role") == "Supervisor", f"{c} {j}")
    c, _, _ = call("POST", f"/api/v1/users/{uid}/deactivate", token=adm); check("deactivate -> 204", c == 204, c)
    c, _, _ = call("POST", f"/api/v1/users/{uid}/deactivate", token=adm); check("... again is idempotent -> 204", c == 204, c)
    c, _, _ = call("POST", "/api/v1/auth/pin", {"email": u_email, "pin": "7253"}); check("a deactivated user's PIN -> 401", c == 401, c)
    c, lst, _ = call("GET", "/api/v1/users", token=adm); check("the default list hides inactive users", c == 200 and uid not in [x["id"] for x in lst], c)
    c, lst, _ = call("GET", "/api/v1/users?includeInactive=true", token=adm); check("includeInactive=true lists them", c == 200 and uid in [x["id"] for x in lst], c)
    c, _, _ = call("POST", f"/api/v1/users/{uid}/reactivate", token=adm); check("reactivate -> 204", c == 204, c)
    c, _, _ = call("POST", f"/api/v1/users/{uid}/reactivate", token=adm); check("... again is idempotent -> 204", c == 204, c)
    c, _, _ = call("POST", "/api/v1/auth/pin", {"email": u_email, "pin": "7253"}); check("a reactivated user signs in again -> 200", c == 200, c)
    call("POST", f"/api/v1/users/{uid}/deactivate", token=adm)   # leave no live smoke accounts behind
c, j, _ = call("GET", "/api/v1/users", token=tech); check("technician on GET /users -> 403", c == 403, c)
c, j, _ = call("POST", "/api/v1/users", {"fullName": "x", "email": f"nope.{run}@serendib.example", "phone": None, "role": "Technician", "password": None, "pin": "7253"}, tech)
check("technician on POST /users -> 403", c == 403, c)
c, j, _ = call("GET", "/api/v1/users"); check("GET /users without a token -> 401", c == 401, c)
c, j, _ = u_create(u_email.upper(), pin="7253"); check("duplicate email in different case -> 422 user.duplicate_email", c == 422 and code(j) == "user.duplicate_email", f"{c} {j}")
c, j, _ = u_create(f"nocred.{run}@serendib.example"); check("technician without a PIN -> 422 user.credential_required", c == 422 and code(j) == "user.credential_required", f"{c} {j}")
c, j, _ = u_create(f"nopass.{run}@serendib.example", role="OpsManager", pin="7253"); check("manager with only a PIN -> 422 user.credential_required", c == 422 and code(j) == "user.credential_required", f"{c} {j}")
c, j, _ = u_create(f"bad.{run}@serendib.example", role="3", pin="7253"); check("numeric role '3' -> 422 validation.required", c == 422 and code(j) == "validation.required", f"{c} {j}")
c, j, _ = u_create(f"bad.{run}@serendib.example", role="Wizard", pin="7253"); check("unknown role -> 422 validation.required", c == 422 and code(j) == "validation.required", f"{c} {j}")
c, j, _ = u_create("not-an-email", pin="7253"); check("malformed email -> 422 validation.required", c == 422 and code(j) == "validation.required", f"{c} {j}")
c, j, _ = u_create(f"weak.{run}@serendib.example", pin="1111"); check("PIN 1111 -> 422 user.pin_weak", c == 422 and code(j) == "user.pin_weak", f"{c} {j}")
c, j, _ = call("GET", "/api/v1/users?includeInactive=true", token=adm)
check("... and none of the rejected users was created", c == 200 and not [x for x in j if run in x["email"] and x["email"].split(".")[0] in ("nocred", "nopass", "bad", "weak", "nope")], f"{c}")
c, j, _ = call("POST", f"/api/v1/users/{uuid.uuid4()}/pin", {"pin": "7253"}, adm); check("unknown user id -> 422 user.not_found", c == 422 and code(j) == "user.not_found", f"{c} {j}")
c, me, _ = call("GET", "/api/v1/auth/me", token=adm)
c, j, _ = call("PUT", f"/api/v1/users/{me['userId']}", {"fullName": "Disal (Admin)", "phone": None, "role": "OpsManager"}, adm); check("an Admin demoting themselves -> 422 user.self", c == 422 and code(j) == "user.self", f"{c} {j}")
c, j, _ = call("POST", f"/api/v1/users/{me['userId']}/deactivate", token=adm); check("an Admin deactivating themselves -> 422 user.self", c == 422 and code(j) == "user.self", f"{c} {j}")
# Last Admin: a second Admin is deactivated while still holding a valid 15-minute token (the accepted Phase 1 window) and tries to demote the seed Admin.
a2_email = f"admin2.{run}@serendib.example"
c, a2, _ = u_create(a2_email, role="Admin", password="Smoke-Admin-2!")
if check("create a second Admin (password) -> 201", c == 201 and a2.get("role") == "Admin" and a2.get("hasPassword") is True, f"{c} {a2}"):
    c, s2, _ = call("POST", "/api/v1/auth/session", {"email": a2_email, "password": "Smoke-Admin-2!"}); check("the second Admin signs in -> 200", c == 200, f"{c} {s2}")
    adm2 = s2.get("accessToken")
    c, _, _ = call("POST", f"/api/v1/users/{a2['id']}/deactivate", token=adm); check("the first Admin deactivates the second -> 204 (another Admin remains)", c == 204, c)
    c, j, _ = call("PUT", f"/api/v1/users/{me['userId']}", {"fullName": "Disal (Admin)", "phone": None, "role": "Auditor"}, adm2)
    check("demoting the last active Admin -> 422 user.last_admin", c == 422 and code(j) == "user.last_admin", f"{c} {j}")
    c, j, _ = call("POST", f"/api/v1/users/{me['userId']}/deactivate", token=adm2)
    check("deactivating the last active Admin -> 422 user.last_admin", c == 422 and code(j) == "user.last_admin", f"{c} {j}")
    c, lst, _ = call("GET", "/api/v1/users", token=adm)
    check("... and the seed Admin is still active and an Admin", any(x["id"] == me["userId"] and x["role"] == "Admin" and x["isActive"] for x in lst), f"{c}")
# Race: the same new email from several browsers at once. One wins, the rest are 422 user.duplicate_email, never 500.
race_email = f"race.{run}@serendib.example"
with ThreadPoolExecutor(8) as ex:
    results = list(ex.map(lambda i: u_create(race_email, pin="7253")[:2], range(8)))
check("8 concurrent creations of one new email -> one 201, seven 422", sorted(r[0] for r in results) == [201] + [422] * 7, sorted(r[0] for r in results))
check("... every loser is user.duplicate_email", all(code(r[1]) == "user.duplicate_email" for r in results if r[0] == 422), [r for r in results if r[0] == 422][:2])
winner = next((r[1] for r in results if r[0] == 201), None)
if winner: call("POST", f"/api/v1/users/{winner['id']}/deactivate", token=adm)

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

print(f"\n{'OK' if not failures else 'FAILED'}: {len(failures)} failure(s)" + "".join(f"\n  - {f}" for f in failures))
sys.exit(1 if failures else 0)
