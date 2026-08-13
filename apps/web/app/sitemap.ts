import type { MetadataRoute } from "next";
import { predictionMarketApi } from "@/lib/api";
import { absoluteUrl } from "@/lib/site-url";

// Prerendering would bake the build-time origin into every URL, which is exactly the
// localhost leak this route has to avoid. The public origin is only known at runtime.
export const dynamic = "force-dynamic";

const staticRoutes: Array<{ path: string; priority: number; changeFrequency: MetadataRoute.Sitemap[number]["changeFrequency"] }> = [
  { path: "/", priority: 1, changeFrequency: "hourly" },
  { path: "/leaderboard", priority: 0.6, changeFrequency: "daily" },
  { path: "/login", priority: 0.3, changeFrequency: "monthly" },
  { path: "/register", priority: 0.5, changeFrequency: "monthly" },
];

export default async function sitemap(): Promise<MetadataRoute.Sitemap> {
  const now = new Date();
  const entries: MetadataRoute.Sitemap = staticRoutes.map((route) => ({
    url: absoluteUrl(route.path),
    lastModified: now,
    changeFrequency: route.changeFrequency,
    priority: route.priority,
  }));

  // Hourly markets come and go, so an unreachable API must degrade to the static routes
  // instead of failing the whole sitemap.
  try {
    const home = await predictionMarketApi.getHome();
    for (const market of home.markets) {
      entries.push({
        url: absoluteUrl(`/markets/${encodeURIComponent(market.slug)}`),
        lastModified: now,
        changeFrequency: "hourly",
        priority: 0.8,
      });
    }
  } catch {
    // Static routes above are still a valid sitemap.
  }

  return entries;
}
