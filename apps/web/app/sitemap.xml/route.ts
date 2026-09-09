import { publicOrigin, sitemapEntries, type SitemapEvent, type SitemapMarket } from "@/lib/seo";

export const dynamic = "force-dynamic";
const pageSize = 40_000;

export async function GET(request: Request) {
  const page = new URL(request.url).searchParams.get("page");
  if (page !== null && !/^(0|[1-9]\d{0,6})$/.test(page)) return new Response(null, { status: 404 });
  const base = process.env.INTERNAL_API_BASE_URL?.trim().replace(/\/+$/, "");
  if (!base) return new Response("Public catalog is not configured", { status: 503, headers: { "Cache-Control": "no-store" } });
  try {
    const read = async <T,>(path: string): Promise<T> => {
      const response = await fetch(`${base}${path}`, {
        headers: { Accept: "application/json" }, next: { revalidate: 300 }, signal: AbortSignal.timeout(10_000),
      });
      if (!response.ok) throw new Error(`Catalog returned ${response.status}`);
      return response.json() as Promise<T>;
    };
    const [markets, events] = await Promise.all([
      read<SitemapMarket[]>("/markets"), read<SitemapEvent[]>("/catalog/events"),
    ]);
    const entries = sitemapEntries(markets, events);
    const count = Math.ceil(entries.length / pageSize);
    if (page !== null && Number(page) >= count) return new Response(null, { status: 404 });
    // IDs are URL-encoded above; escape the resulting URLs for XML as well.
    const escape = (url: string) => url.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
    const index = page === null && count > 1;
    const body = index
      ? Array.from({ length: count }, (_, i) => `<sitemap><loc>${publicOrigin}/sitemap.xml?page=${i}</loc></sitemap>`).join("")
      : entries.slice(Number(page ?? 0) * pageSize, (Number(page ?? 0) + 1) * pageSize)
        .map(({ url }) => `<url><loc>${escape(url)}</loc></url>`).join("");
    const tag = index ? "sitemapindex" : "urlset";
    return new Response(`<?xml version="1.0" encoding="UTF-8"?><${tag} xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">${body}</${tag}>`, {
      headers: { "Content-Type": "application/xml; charset=utf-8", "Cache-Control": "public, max-age=300" },
    });
  } catch {
    // Do not replace a real catalog with mock URLs or a successful empty sitemap during an outage.
    return new Response("Public catalog temporarily unavailable", {
      status: 503, headers: { "Retry-After": "300", "Cache-Control": "no-store" },
    });
  }
}
