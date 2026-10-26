import { defineConfig, devices } from "@playwright/test";

// End-to-end tests run against the API serving the BUILT client (npm run build; ASPNETCORE_WEBROOT=clients/app/dist),
// the way production serves it: same origin, real service worker, real Postgres, local blob store. Not the Vite dev
// server, which has no service worker. The database must be freshly reset (seeded demo tenant and credentials).
//   E2E_BASE_URL=http://localhost:8083 npx playwright test        (default http://localhost:8080)
export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  workers: 1,                      // one shared demo database; the auth rate limit is 10 logins / minute / IP
  retries: 0,                      // a flaky evidence test is a failing evidence test
  timeout: 90_000,
  expect: { timeout: 15_000 },
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [["list"], ["html", { open: "never" }]] : [["list"]],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? "http://localhost:8080",
    serviceWorkers: "allow",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
  },
  projects: [{ name: "phone", use: { ...devices["Pixel 7"] } }],
});
