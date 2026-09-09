import assert from "node:assert/strict";
import { GET } from "../app/sitemap.xml/route";
import robots from "../app/robots";
import nextConfig from "../next.config";
import { jsonLd, pageMetadata, publicOrigin, sitemapEntries, websiteSchema } from "./seo";

async function main() {
  const market = (id: string, status = "Open") => ({ id, eventId: "group", status });
  const entries = sitemapEntries([market("a"), market("a"), market("b", "Settled"), market("secret", "Draft"), market("unknown", "Unknown")],
    [{ id: "group", grouping: "Independent" }, { id: "empty", grouping: "Independent" }]);
  assert(entries.some(({ url }) => url.endsWith("/events/id/group")));
  assert.equal(entries.filter(({ url }) => url.endsWith("/markets/id/a")).length, 1);
  assert(!entries.some(({ url }) => /secret|unknown|empty|localhost|gototrue/.test(url)));
  assert(!sitemapEntries([market("a"), market("a")], [{ id: "group", grouping: "Independent" }]).some(({ url }) => url.includes("/events/")));
  assert(!sitemapEntries([market("a"), market("b")], [{ id: "group", grouping: "None" }]).some(({ url }) => url.includes("/events/")));
  for (const status of ["Scheduled", "Suspended", "Closing", "Closed", "Resolving", "Settling", "Cancelled"]) {
    assert(sitemapEntries([market("a", status)], []).some(({ url }) => url.endsWith("/a")));
  }
  assert.deepEqual(entries, sitemapEntries([market("b", "Settled"), market("a")], [{ id: "group", grouping: "Independent" }]));
  const hostile = { name: '</script><script>alert("x")</script>' };
  assert(!jsonLd(hostile).includes("<"));
  assert.deepEqual(JSON.parse(jsonLd(hostile)), hostile);
  assert.equal(websiteSchema("en").name, "Premarex");
  assert.equal(websiteSchema("ru").url, "https://premarex.com/");
  const metadata = pageMetadata("/markets/id/a", "Question", "Description", "en");
  assert.equal(metadata.alternates?.canonical, `${publicOrigin}/markets/id/a`);
  assert.equal(metadata.openGraph?.title, "Question");
  assert.equal(metadata.twitter?.description, "Description");
  const directives = robots();
  assert.equal(directives.sitemap, `${publicOrigin}/sitemap.xml`);
  assert(!Array.isArray(directives.rules));
  assert.equal(directives.rules.allow, "/");
  assert(!directives.rules.disallow?.includes("/login"));
  assert(Array.isArray(directives.rules.userAgent));
  for (const agent of ["*", "Googlebot", "Google-Extended", "bingbot", "OAI-SearchBot", "ChatGPT-User",
    "Claude-SearchBot", "Claude-User", "PerplexityBot", "Perplexity-User"]) {
    assert(directives.rules.userAgent.includes(agent), `${agent} must inherit the public crawl policy`);
  }
  // A specific bot group must not accidentally expose service routes by overriding the wildcard group.
  assert.deepEqual(directives.rules.disallow, ["/api/", "/hubs/", "/health/", "/admin"]);
  const redirects = await nextConfig.redirects!();
  assert.equal(redirects.length, 3);
  for (const redirect of redirects) {
    assert.equal(redirect.destination, `${publicOrigin}/:path*`);
    assert(redirect.permanent);
    assert(redirect.has?.every((condition) => !new RegExp(`^${condition.value}$`).test("premarex.com")));
  }

  const originalFetch = globalThis.fetch;
  const originalBase = process.env.INTERNAL_API_BASE_URL;
  try {
    delete process.env.INTERNAL_API_BASE_URL;
    assert.equal((await GET(new Request(`${publicOrigin}/sitemap.xml`))).status, 503);
    process.env.INTERNAL_API_BASE_URL = "http://catalog.test/api";
    let catalog = [market("a"), market("b"), market("draft", "Draft")];
    globalThis.fetch = async (input) => Response.json(String(input).endsWith("/markets") ? catalog : [{ id: "group", grouping: "Independent" }]);
    const response = await GET(new Request(`${publicOrigin}/sitemap.xml`));
    assert.equal(response.status, 200);
    assert(response.headers.get("content-type")?.includes("application/xml"));
    const xml = await response.text();
    assert(xml.includes("/markets/id/a"));
    assert(!xml.includes("draft"));
    assert.equal((await GET(new Request(`${publicOrigin}/sitemap.xml?page=-1`))).status, 404);
    assert.equal((await GET(new Request(`${publicOrigin}/sitemap.xml?page=3`))).status, 404);
    catalog = Array.from({ length: 40_001 }, (_, i) => market(String(i).padStart(6, "0")));
    const index = await (await GET(new Request(`${publicOrigin}/sitemap.xml`))).text();
    assert(index.includes("<sitemapindex"));
    assert(index.includes("?page=1"));
    const lastPage = await (await GET(new Request(`${publicOrigin}/sitemap.xml?page=1`))).text();
    assert(lastPage.includes("<urlset"));
    assert(lastPage.includes("/markets/id/040000"));
    globalThis.fetch = async () => new Response(null, { status: 502 });
    const failed = await GET(new Request(`${publicOrigin}/sitemap.xml`));
    assert.equal(failed.status, 503);
    assert.equal(failed.headers.get("Cache-Control"), "no-store");
  } finally {
    globalThis.fetch = originalFetch;
    if (originalBase === undefined) delete process.env.INTERNAL_API_BASE_URL;
    else process.env.INTERNAL_API_BASE_URL = originalBase;
  }
  console.log("SEO tests passed");
}
void main();
