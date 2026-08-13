import type { MetadataRoute } from "next";
import { absoluteUrl } from "@/lib/site-url";

// The sitemap link must use the runtime origin, so this must not be prerendered.
export const dynamic = "force-dynamic";

export default function robots(): MetadataRoute.Robots {
  return {
    rules: [
      {
        userAgent: "*",
        allow: "/",
        // Signed-in surfaces hold no public content and must not enter a search index.
        disallow: ["/api/", "/admin", "/portfolio"],
      },
    ],
    sitemap: absoluteUrl("/sitemap.xml"),
  };
}
