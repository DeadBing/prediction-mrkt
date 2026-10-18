import { createServer, type Server } from "node:http";
import { spawn, type ChildProcess } from "node:child_process";
import { expect, test } from "@playwright/test";
import type { ChatDetail } from "../src/lib/client-operations";

const chatId = "00000000-0000-0000-0000-000000000123";
const apiUrl = "http://127.0.0.1:5589";
const previewUrl = "http://127.0.0.1:3219";
let messages: ChatDetail["messages"] = [];
let server: Server;
let preview: ChildProcess;

function seedMessages(count: number) {
  messages = Array.from({ length: count }, (_, i) => ({ id: `message-${i + 1}`, authorId: chatId, isOperator: false,
    text: `Message ${i + 1}`, createdAt: new Date(Date.UTC(2026, 8, 23, 0, i)).toISOString() }));
}

// Exercise the production component and SSR refresh against a deterministic API, without external services.
test.beforeAll(async () => {
  server = createServer((request, response) => {
    response.setHeader("Content-Type", "application/json");
    const url = new URL(request.url ?? "/", apiUrl);
    if (url.pathname === "/api/admin/auth/me") return response.end(JSON.stringify({ id: chatId, email: "qa@example.test", displayName: "QA admin", role: "Admin", isPlatform: true, permissions: ["support.read", "support.manage"] }));
    if (url.pathname === "/api/admin/auth/csrf") return response.end(JSON.stringify({ token: "test", header: "X-CSRF-TOKEN" }));
    if (url.pathname.endsWith("/messages") && request.method === "POST") {
      let body = "";
      request.on("data", chunk => { body += chunk; });
      request.on("end", () => {
        const message = { id: `message-${messages.length + 1}`, authorId: chatId, isOperator: true,
          text: (JSON.parse(body) as { text: string }).text, createdAt: new Date().toISOString() };
        messages.push(message); response.end(JSON.stringify({ id: message.id }));
      });
      return;
    }
    if (url.pathname === `/api/admin/clients/support/${chatId}`) {
      const before = url.searchParams.get("before"); const end = before ? messages.findIndex(message => message.id === before) : messages.length;
      const start = Math.max(0, end - 100);
      return response.end(JSON.stringify({ conversation: { id: chatId, userId: chatId, subject: "History test", status: "Active", revision: messages.length },
        messages: messages.slice(start, end), next: start > 0 ? messages[start].id : null }));
    }
    response.statusCode = 404; response.end("{}");
  });
  await new Promise<void>(resolve => server.listen(5589, "127.0.0.1", resolve));
  preview = spawn(process.execPath, [require.resolve("next/dist/bin/next"), "start", "--hostname", "127.0.0.1", "--port", "3219"], {
    windowsHide: true, env: { ...process.env, ADMIN_API_URL: `${apiUrl}/api`, ADMIN_MOCK_MODE: "false" }, stdio: ["ignore", "pipe", "pipe"],
  });
  await new Promise<void>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("Support preview did not start")), 20000);
    preview.stdout?.on("data", data => { if (data.toString().includes("Ready")) { clearTimeout(timer); resolve(); } });
    preview.on("error", error => { clearTimeout(timer); reject(error); });
    preview.on("exit", code => { clearTimeout(timer); reject(new Error(`Support preview exited: ${code}`)); });
  });
});

test.afterAll(async () => {
  preview?.kill();
  if (server) { server.closeAllConnections(); await new Promise<void>(resolve => server.close(() => resolve())); }
});

test.beforeEach(async ({ page }) => {
  await page.route("**/api/**", async route => {
    const url = new URL(route.request().url());
    const response = await route.fetch({ url: `${apiUrl}${url.pathname}${url.search}` }); await route.fulfill({ response });
  });
});

test("the 101st message and refresh preserve the beginning of the conversation", async ({ page }) => {
  seedMessages(100); await page.goto(`${previewUrl}/admin/users/support/chat/${chatId}`);
  await expect(page.locator(".ops-message")).toHaveCount(100);
  await page.getByLabel("Ответ клиенту", { exact: true }).fill("Message 101"); await page.getByRole("button", { name: "Отправить", exact: true }).click();
  await expect(page.locator(".ops-message")).toHaveCount(101);
  await expect(page.getByRole("log").getByText("Message 1", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Обновить", exact: true }).click();
  await expect(page.locator(".ops-message")).toHaveCount(101);
});

test("refresh preserves loaded older pages and a gap can still be paged through", async ({ page }) => {
  seedMessages(201); await page.goto(`${previewUrl}/admin/users/support/chat/${chatId}`);
  const older = page.getByRole("button", { name: "Загрузить предыдущие сообщения", exact: true });
  await expect(page.locator(".ops-message")).toHaveCount(100); await older.click(); await expect(page.locator(".ops-message")).toHaveCount(200);
  await page.getByLabel("Ответ клиенту", { exact: true }).fill("Message 202"); await page.getByRole("button", { name: "Отправить", exact: true }).click();
  await expect(page.locator(".ops-message")).toHaveCount(201);
  await older.click(); await expect(page.locator(".ops-message")).toHaveCount(202); await expect(older).toHaveCount(0);
  seedMessages(403); await page.getByRole("button", { name: "Обновить", exact: true }).click();
  await expect(page.locator(".ops-message")).toHaveCount(100); await expect(older).toBeVisible();
  await older.click(); await expect(page.locator(".ops-message")).toHaveCount(200);
  await expect(page.getByRole("log").getByText("Message 204", { exact: true })).toBeVisible();
});
