import { ImageResponse } from "next/og";
import { brandDomain, brandName } from "@/lib/brand";

export const alt = "Premarex";
export const size = { width: 1200, height: 630 };
export const contentType = "image/png";

export default function OpenGraphImage() {
  return new ImageResponse(
    (
      <div
        style={{
          width: "100%",
          height: "100%",
          display: "flex",
          flexDirection: "column",
          justifyContent: "space-between",
          padding: "72px 80px",
          background: "#080b0d",
          color: "#f1f4ed",
        }}
      >
        <div style={{ display: "flex", alignItems: "center", gap: 22 }}>
          <svg width="72" height="72" viewBox="0 0 32 32" fill="none">
            <rect width="32" height="32" rx="8" fill="#C9FF65" />
            <path fill="#0A1005" d="M8.4 8c0-.66.54-1.2 1.2-1.2h4.7c5.16 0 8.7 3.02 8.7 7.35 0 4.28-3.54 7.3-8.7 7.3h-3.5V25.2c0 .66-.54 1.2-1.2 1.2H9.6c-.66 0-1.2-.54-1.2-1.2V8Z" />
            <path fill="#C9FF65" d="M12.8 10.35h1.95c2.78 0 4.45 1.52 4.45 3.8 0 2.24-1.67 3.75-4.45 3.75H12.8V10.35Z" />
            <circle cx="23.55" cy="10.05" r="2.2" fill="#0A1005" />
          </svg>
          <div style={{ display: "flex", fontSize: 56, fontWeight: 800, letterSpacing: "-0.04em" }}>{brandName}</div>
        </div>
        <div style={{ display: "flex", flexDirection: "column", gap: 18, maxWidth: 860 }}>
          <div style={{ display: "flex", fontSize: 44, fontWeight: 620, letterSpacing: "-0.035em", lineHeight: 1.15 }}>
            Automatic prediction markets
          </div>
          <div style={{ display: "flex", fontSize: 26, color: "#8d9a9f", lineHeight: 1.4 }}>
            Cryptocurrency, Forex, CFD, economic-release, and natural-event markets with an open order book.
          </div>
        </div>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", color: "#C9FF65", fontSize: 22, fontWeight: 700 }}>
          <span>{brandDomain}</span>
          <span>VUSD · no cash value</span>
        </div>
      </div>
    ),
    size,
  );
}
