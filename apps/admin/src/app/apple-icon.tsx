import { ImageResponse } from "next/og";

export const size = { width: 180, height: 180 };
export const contentType = "image/png";

export default function AppleIcon() {
  return new ImageResponse(
    (
      <div
        style={{
          width: "100%",
          height: "100%",
          display: "flex",
          alignItems: "center",
          justifyContent: "center",
          background: "#C9FF65",
          borderRadius: 40,
        }}
      >
        <svg width="118" height="118" viewBox="0 0 32 32" fill="none">
          <path fill="#0A1005" d="M8.4 8c0-.66.54-1.2 1.2-1.2h4.7c5.16 0 8.7 3.02 8.7 7.35 0 4.28-3.54 7.3-8.7 7.3h-3.5V25.2c0 .66-.54 1.2-1.2 1.2H9.6c-.66 0-1.2-.54-1.2-1.2V8Z" />
          <path fill="#C9FF65" d="M12.8 10.35h1.95c2.78 0 4.45 1.52 4.45 3.8 0 2.24-1.67 3.75-4.45 3.75H12.8V10.35Z" />
          <circle cx="23.55" cy="10.05" r="2.2" fill="#0A1005" />
        </svg>
      </div>
    ),
    size,
  );
}
