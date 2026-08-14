import type { MetadataRoute } from "next";
import { brandName } from "@/lib/brand";

export default function manifest(): MetadataRoute.Manifest {
  return {
    name: brandName,
    short_name: brandName,
    description: "Automatic prediction markets using a virtual VUSD balance with no cash value.",
    start_url: "/",
    display: "standalone",
    background_color: "#080b0d",
    theme_color: "#c9ff65",
    icons: [
      { src: "/icon.svg", type: "image/svg+xml", sizes: "any", purpose: "any" },
    ],
  };
}
