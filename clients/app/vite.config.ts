import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { VitePWA } from "vite-plugin-pwa";

// The capture portal is an offline-first PWA: the app shell is precached; template versions and documents are
// immutable so they are cached first; API data is network-first with a cached fallback.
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
  server: { port: 5173, proxy: { "/api": "http://localhost:8080", "/dev-blob": "http://localhost:8080" } },
  build: { sourcemap: false, target: "es2020" },
});
