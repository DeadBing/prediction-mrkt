import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  workers: 1,
  use: { channel: process.env.PLAYWRIGHT_CHANNEL, baseURL: "http://127.0.0.1:3217" },
  webServer: {
    command: "npm run start -- --hostname 127.0.0.1 --port 3217",
    url: "http://127.0.0.1:3217",
    env: { INTERNAL_API_BASE_URL: "", WEB_MOCK_MODE: "true" },
    reuseExistingServer: false,
  },
});
