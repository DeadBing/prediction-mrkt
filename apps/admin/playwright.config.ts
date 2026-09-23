import { defineConfig } from "@playwright/test";
export default defineConfig({
  testDir: "./e2e", fullyParallel: false, workers: 1,
  use: { channel: process.env.PLAYWRIGHT_CHANNEL, baseURL: "http://127.0.0.1:3218", viewport: { width: 1440, height: 1000 } },
  webServer: { command: "npx next start --hostname 127.0.0.1 --port 3218", url: "http://127.0.0.1:3218/admin",
    env: { ADMIN_API_URL: "", ADMIN_MOCK_MODE: "true" }, reuseExistingServer: false },
});
