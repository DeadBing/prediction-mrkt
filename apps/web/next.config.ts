import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  async redirects() {
    // Only web traffic reaches Next.js; API, OAuth and realtime routes keep their gateway contracts.
    return ["gototrue.com", "www.gototrue.com", "www.premarex.com"].map((host) => ({
      source: "/:path*", has: [{ type: "host" as const, value: host.replace(/\./g, "\\.") }],
      destination: "https://premarex.com/:path*", permanent: true,
    }));
  },
};

export default nextConfig;
