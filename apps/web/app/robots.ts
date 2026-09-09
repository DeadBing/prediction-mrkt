import type { MetadataRoute } from "next";
import { publicOrigin } from "@/lib/seo";

export default function robots(): MetadataRoute.Robots {
  return {
    rules: {
      // Keep identical public/service boundaries for named agents and all other crawlers.
      // Google-Extended controls Gemini grounding AND training; it is not an HTTP crawler identity.
      // xAI does not specify a crawler token in the web-search documentation we verified; use *.
      userAgent: [
        "*", "Googlebot", "Google-Extended", "bingbot",
        "OAI-SearchBot", "ChatGPT-User",
        "Claude-SearchBot", "Claude-User",
        "PerplexityBot", "Perplexity-User",
      ],
      allow: "/",
      // HTML noindex pages stay crawlable so engines can read their exclusion directives.
      disallow: ["/api/", "/hubs/", "/health/", "/admin"],
    },
    sitemap: `${publicOrigin}/sitemap.xml`,
  };
}
