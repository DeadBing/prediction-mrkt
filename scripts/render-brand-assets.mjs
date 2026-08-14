import { mkdir, readFile } from "node:fs/promises";
import path from "node:path";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const require = createRequire(import.meta.url);
const sharp = require("sharp");

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const markOnDark = path.join(root, "apps/web/public/brand/premarex-mark-on-dark.svg");
const markOnLight = path.join(root, "apps/web/public/brand/premarex-mark-on-light.svg");

async function rasterize(svgPath, destPath, size) {
  const svg = await readFile(svgPath);
  await mkdir(path.dirname(destPath), { recursive: true });
  await sharp(svg, { density: 384 }).resize(size, size).png().toFile(destPath);
}

async function writeSocialPreview(destPath) {
  const svg = `<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="630" viewBox="0 0 1200 630">
  <defs>
    <radialGradient id="glow" cx="18%" cy="0%" r="70%">
      <stop offset="0%" stop-color="#C9FF65" stop-opacity="0.16"/>
      <stop offset="55%" stop-color="#C9FF65" stop-opacity="0.03"/>
      <stop offset="100%" stop-color="#080B0D" stop-opacity="0"/>
    </radialGradient>
  </defs>
  <rect width="1200" height="630" fill="#080B0D"/>
  <rect width="1200" height="630" fill="url(#glow)"/>
  <g transform="translate(96 214)">
    <rect width="112" height="112" rx="28" fill="#0B1210" stroke="#C9FF65" stroke-width="3"/>
    <g transform="translate(12 12) scale(2.75)" fill="#C9FF65">
      <path fill-rule="evenodd" d="M5 4.5h10.2c5 0 8 3 8 7.3s-3 7.3-8 7.3H8.4V27.5H5V4.5Zm3.4 3.3v8h6.6c2.7 0 4.3-1.7 4.3-4s-1.6-4-4.3-4H8.4Z"/>
      <circle cx="25.8" cy="11.8" r="2.6"/>
    </g>
    <text x="140" y="76" fill="#F1F4ED" font-family="Inter" font-size="84" font-weight="700" letter-spacing="-2.4">Premarex</text>
    <text x="140" y="124" fill="#8D9A9F" font-family="Inter" font-size="28" font-weight="500">Automatic prediction markets</text>
  </g>
</svg>`;
  await mkdir(path.dirname(destPath), { recursive: true });
  await sharp(Buffer.from(svg), { density: 144 }).png().toFile(destPath);
}

await rasterize(markOnDark, path.join(root, "apps/web/app/apple-icon.png"), 180);
await rasterize(markOnDark, path.join(root, "apps/admin/src/app/apple-icon.png"), 180);
await rasterize(markOnDark, path.join(root, "apps/web/public/brand/premarex-mark-on-dark.png"), 512);
await rasterize(markOnLight, path.join(root, "apps/web/public/brand/premarex-mark-on-light.png"), 512);
await writeSocialPreview(path.join(root, "apps/web/public/premarex-social-preview.png"));

console.log("Rendered Premarex brand rasters");
