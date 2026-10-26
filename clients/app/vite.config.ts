import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { VitePWA } from "vite-plugin-pwa";

// The capture portal is an offline-first PWA: the app shell is precached; template versions and documents are
// immutable so they are cached first; API data is network-first with a cached fallback.
// Ports come from the environment so several people can run the app side by side: ASSETLOGGER_WEB_PORT for this dev server,
// ASSETLOGGER_API_PORT for the API it proxies to. strictPort: a taken port fails loudly instead of drifting to the next one.
const webPort = Number(process.env.ASSETLOGGER_WEB_PORT ?? 5173);
const api = `http://localhost:${process.env.ASSETLOGGER_API_PORT ?? 8080}`;

export default defineConfig({
  plugins: [
    react(),
    VitePWA({
      registerType: "autoUpdate",
      includeAssets: ["favicon.svg"],
      manifest: {
        name: "AssetLogger",
        short_name: "AssetLogger",
        description: "Scan the tag. Log the service. Prove it later.",
        theme_color: "#1D1C1A",
        background_color: "#FAF9F6",
        display: "standalone",
        start_url: "/",
        icons: [{ src: "favicon.svg", sizes: "any", type: "image/svg+xml", purpose: "any maskable" }],
      },
      workbox: {
        navigateFallback: "/index.html",
        navigateFallbackDenylist: [/^\/api\//, /^\/dev-blob\//, /^\/healthz/],
        runtimeCaching: [
          { urlPattern: /\/api\/v1\/scan\//, handler: "NetworkFirst", options: { cacheName: "scan-context", networkTimeoutSeconds: 4, expiration: { maxEntries: 200, maxAgeSeconds: 60 * 60 * 24 * 30 } } },
          { urlPattern: /\/api\/v1\/meta$/, handler: "StaleWhileRevalidate", options: { cacheName: "meta" } },
          { urlPattern: /\/dev-blob\/|r2\.cloudflarestorage\.com/, handler: "CacheFirst", options: { cacheName: "documents", expiration: { maxEntries: 60, maxAgeSeconds: 60 * 60 * 24 * 90 } } },
        ],
      },
    }),
  ],
  server: { port: webPort, strictPort: true, proxy: { "/api": api, "/dev-blob": api } },
  build: { sourcemap: false, target: "es2020" },
});
