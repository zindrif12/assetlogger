import { createHash } from "node:crypto";
import { test, expect, type APIRequestContext, type Page } from "@playwright/test";

// The Phase 1 capture loop on a phone, end to end against the real API, Postgres and blob store:
// scan a label → sign in → lose the network → reload and complete the checklist offline (meter + photo) → hold to submit
// → the record waits on the phone → network back → it syncs by itself → the manager sees it in the asset's history,
// and the photo on the server is byte-for-byte the one the phone hashed.
// Needs a freshly reset database (seeded demo tenant). Each run appends one real service log to GEN-02 (append-only).

const TOKEN = "GEN02demoTokenAbc123XYZq";                     // seeded: Generator 2, "500-hour service", hours meter
const TECH = { email: "ruwan@serendib.example", pin: "2468" };
const ADMIN = { email: "admin@serendib.example", password: "Admin123!" };
// A real 1×1 PNG: the client decodes, re-encodes (JPEG, EXIF stripped) and hashes it, so it must be a valid image.
const PNG = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==", "base64");

type ScanContext = { outcome: string; asset: { id: string; name: string }; latestMeter: number | null; template: { name: string } | null };

async function scan(request: APIRequestContext): Promise<ScanContext> {
  const r = await request.get(`/api/v1/scan/${TOKEN}`);
  expect(r.status(), "scan of the GEN-02 demo tag").toBe(200);
  return r.json();
}

const item = (page: Page, prompt: string) => page.locator(".qitem", { hasText: prompt });

/** HoldButton commits only after 700 ms of continuous press (pocket-tap guard); a click must not submit. */
async function holdToSubmit(page: Page) {
  const btn = page.getByRole("button", { name: "Hold to submit" });
  await expect(btn).toBeEnabled();
  await btn.click();                                           // a tap is not enough
  await expect(page).toHaveURL(/\/capture$/);
  await btn.hover();
  await page.mouse.down();
  await page.waitForTimeout(1_200);
  await page.mouse.up();
}

test("scan → capture offline → sync → history", async ({ page, context, request }) => {
  const before = await scan(request);
  expect(before.outcome).toBe("resolved");
  expect(before.latestMeter, "seed gives GEN-02 a meter baseline").not.toBeNull();
  const reading = before.latestMeter! + 50;
  const note = `e2e ${new Date().toISOString()}`;

  await test.step("scan the label online", async () => {
    await page.goto(`/t/${TOKEN}`);
    await expect(page.getByRole("heading", { level: 2, name: before.asset.name })).toBeVisible();
    // The service worker must control the page before the network goes, or nothing can load offline.
    await page.waitForFunction(() => navigator.serviceWorker?.controller != null, undefined, { timeout: 30_000 });
  });

  await test.step("sign in with a PIN and land on the checklist", async () => {
    await page.getByRole("button", { name: `Start ${before.template!.name}` }).click();
    await expect(page).toHaveURL(/\/login\?next=/);
    await page.locator('input[autocomplete="username"]').fill(TECH.email);
    await page.locator('input[autocomplete="current-password"]').fill(TECH.pin);
    await page.getByRole("button", { name: "Continue" }).click();
    await expect(page).toHaveURL(new RegExp(`/t/${TOKEN}/capture$`));
    await expect(item(page, "Oil level within marks?")).toBeVisible();
  });

  await test.step("lose the network: the checklist still loads", async () => {
    await context.setOffline(true);
    await expect(page.getByText(/^OFFLINE/)).toBeVisible();
    const reachable = await page.evaluate(() => fetch(`/api/v1/meta?probe=${Date.now()}`).then(() => true, () => false));
    expect(reachable, "the API must be unreachable from the page while offline").toBe(false);
    await page.reload();                                       // app shell from the service worker, context from IndexedDB
    await expect(item(page, "Oil level within marks?")).toBeVisible();
    await expect(page.getByText(/queues until you're back online/)).toBeVisible();
  });

  let submissionId = "";
  await test.step("complete it offline, with a meter reading and a photo, and hold to submit", async () => {
    await item(page, "Meter reading").locator("input").fill(String(reading));
    await expect(item(page, "Meter reading").getByText("+50 since last reading.")).toBeVisible();
    await item(page, "Oil level within marks?").getByRole("button", { name: "Yes" }).click();
    await item(page, "Coolant temperature").locator("input").fill("82");
    await item(page, "Photograph belt condition").locator('input[type="file"]').setInputFiles({ name: "belt.png", mimeType: "image/png", buffer: PNG });
    await expect(item(page, "Photograph belt condition").locator(".shot img")).toHaveCount(1);
    await item(page, "Air filter").getByRole("button", { name: "Cleaned" }).click();
    await page.getByPlaceholder("Optional notes").fill(note);
    await holdToSubmit(page);

    await expect(page).toHaveURL(/\/synced\/[0-9a-f-]{36}$/);
    submissionId = page.url().split("/").pop()!;
    await expect(page.getByRole("heading", { name: "Saved on this phone" })).toBeVisible();
    await expect(page.locator(".meta")).toContainText(`submission_id ${submissionId}`);
    await expect(page.locator(".meta")).toContainText("state queued");
  });

  await test.step("while offline the record waits on the phone and the server has nothing", async () => {
    await page.getByRole("link", { name: "Sync queue" }).click();
    await expect(page).toHaveURL(/\/queue$/);
    await expect(page.locator("a.card", { hasText: before.asset.name })).toContainText("queued");
    await expect(page.getByRole("button", { name: "Sync now" })).toBeDisabled();
    expect((await scan(request)).latestMeter, "nothing may reach the server while offline").toBe(before.latestMeter);
  });

  await test.step("network back: it syncs by itself", async () => {
    await context.setOffline(false);
    const card = page.locator("a.card", { hasText: before.asset.name });
    await expect(card).toContainText("synced", { timeout: 30_000 });
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/synced/${submissionId}$`));
    await expect(page.getByRole("heading", { name: "Logged" })).toBeVisible();
    await expect(page.locator(".meta")).toContainText("state synced");
    await expect(page.locator(".meta")).toContainText("log_id");
    await expect(page.locator(".meta")).not.toContainText("deduplicated");
    expect((await scan(request)).latestMeter).toBe(reading);
  });

  await test.step("the manager sees it in the asset's history", async () => {
    await page.goto("/login");
    await page.getByRole("button", { name: "Password" }).click();
    await page.locator('input[autocomplete="username"]').fill(ADMIN.email);
    await page.locator('input[autocomplete="current-password"]').fill(ADMIN.password);
    await page.getByRole("button", { name: "Continue" }).click();
    await expect(page).toHaveURL(/\/admin$/);
    await page.goto("/admin/assets");
    await page.getByRole("row", { name: new RegExp(before.asset.name) }).click();
    const entry = page.locator(".drawer .tl", { hasText: note });
    await expect(entry).toHaveCount(1);
    await expect(entry).toContainText(`${before.template!.name} v`);
    await expect(entry).toContainText(reading.toLocaleString("en-US"));
    await expect(entry).toContainText("1 photo");
    await expect(entry).toContainText("Oil level within marks: yes");
  });

  await test.step("the photo on the server is the one the phone hashed", async () => {
    const session = await page.evaluate(() => JSON.parse(localStorage.getItem("al.session")!) as { accessToken: string });
    const r = await request.get(`/api/v1/assets/${before.asset.id}/history`, { headers: { Authorization: `Bearer ${session.accessToken}` } });
    expect(r.status()).toBe(200);
    const history = (await r.json()) as { notes: string | null; attachments: { url: string; sha256: string; received: boolean }[] }[];
    const log = history.find((h) => h.notes === note);
    expect(log, "the synced log is in the history").toBeDefined();
    expect(log!.attachments).toHaveLength(1);
    const att = log!.attachments[0];
    expect(att.received, "upload confirmed by the server").toBe(true);
    const blob = await request.get(att.url);
    expect(blob.status()).toBe(200);
    expect(createHash("sha256").update(await blob.body()).digest("hex")).toBe(att.sha256);
  });
});
