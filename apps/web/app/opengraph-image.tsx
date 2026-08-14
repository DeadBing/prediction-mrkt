import { ImageResponse } from "next/og";
import { brandName } from "@/lib/brand";

export const alt = brandName;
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
          justifyContent: "center",
          padding: 96,
          background: "#080b0d",
          color: "#f1f4ed",
        }}
      >
        <div style={{ display: "flex", alignItems: "center", gap: 28 }}>
          <div
            style={{
              width: 112,
              height: 112,
              borderRadius: 28,
              background: "#0b1210",
              border: "3px solid #c9ff65",
              display: "flex",
              alignItems: "center",
              justifyContent: "center",
            }}
          >
            <svg width="80" height="80" viewBox="0 0 32 32" fill="#c9ff65">
              <path
                fillRule="evenodd"
                d="M5 4.5h10.2c5 0 8 3 8 7.3s-3 7.3-8 7.3H8.4V27.5H5V4.5Zm3.4 3.3v8h6.6c2.7 0 4.3-1.7 4.3-4s-1.6-4-4.3-4H8.4Z"
              />
              <circle cx="25.8" cy="11.8" r="2.6" />
            </svg>
          </div>
          <div style={{ display: "flex", flexDirection: "column" }}>
            <div style={{ fontSize: 84, fontWeight: 800, letterSpacing: "-0.04em", lineHeight: 1 }}>
              {brandName}
            </div>
            <div style={{ marginTop: 16, fontSize: 28, color: "#8d9a9f" }}>
              Automatic prediction markets
            </div>
          </div>
        </div>
      </div>
    ),
    { ...size },
  );
}
