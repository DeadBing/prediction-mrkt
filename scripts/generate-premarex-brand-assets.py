#!/usr/bin/env python3
"""Rasterize Premarex mark, favicon, app icon, and social preview."""

from __future__ import annotations

from pathlib import Path
import os
import subprocess

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[1]
WEB_PUBLIC = ROOT / "apps/web/public"
WEB_APP = ROOT / "apps/web/app"
ADMIN_APP = ROOT / "apps/admin/src/app"
def font_path(style: str) -> Path:
    override = os.environ.get(f"PREMAREX_INTER_{style.upper()}")
    if override:
        return Path(override)
    name = f"Inter-{style}.ttf"
    for folder in (Path.home() / "Library/Fonts", Path("/Library/Fonts"), Path("/usr/share/fonts/truetype/inter")):
        if (folder / name).is_file():
            return folder / name
    try:
        family, filename = subprocess.check_output(["fc-match", "-f", "%{family}\n%{file}", f"Inter:style={style}"], text=True).splitlines()
        if "Inter" in family and Path(filename).is_file():
            return Path(filename)
    except (FileNotFoundError, ValueError, subprocess.CalledProcessError):
        pass
    raise SystemExit(f"Set PREMAREX_INTER_{style.upper()} to the installed Inter {style} font.")



LIME = (201, 255, 101, 255)
DARK = (10, 16, 5, 255)
CANVAS = (8, 11, 13, 255)
LIGHT_TILE = (63, 106, 18, 255)
LIGHT_GLYPH = (243, 245, 240, 255)
ADMIN_LIME = (184, 237, 112, 255)
ADMIN_DARK = (17, 24, 43, 255)
MUTED = (141, 154, 159, 255)


def draw_mark(size: int, tile: tuple[int, int, int, int], glyph: tuple[int, int, int, int]) -> Image.Image:
    image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    radius = max(2, round(size * 8 / 32))
    draw.rounded_rectangle((0, 0, size - 1, size - 1), radius=radius, fill=tile)

    stroke = max(2, round(size * 3 / 32))
    node = max(1, round(size * 2.4 / 32))
    left = size * 8.6 / 32
    right = size * 23.4 / 32
    top = size * 8.5 / 32
    bottom = size * 23.5 / 32
    mid_x = size / 2
    upper_join = size * 15.9 / 32
    lower_join = size * 16.1 / 32

    draw.line([(left, top), (mid_x, upper_join), (right, top)], fill=glyph, width=stroke, joint="curve")
    draw.line([(left, bottom), (mid_x, lower_join), (right, bottom)], fill=glyph, width=stroke, joint="curve")
    # Round the stroke ends to match the SVG caps.
    cap = max(1, stroke // 2)
    for x, y in ((left, top), (right, top), (left, bottom), (right, bottom)):
        draw.ellipse((x - cap, y - cap, x + cap, y + cap), fill=glyph)
    draw.ellipse((mid_x - node, size / 2 - node, mid_x + node, size / 2 + node), fill=glyph)
    return image


def draw_app_icon(size: int, tile: tuple[int, int, int, int], glyph: tuple[int, int, int, int]) -> Image.Image:
    """Full-bleed square for iOS/Android masks; do not pre-round the canvas."""
    image = Image.new("RGBA", (size, size), tile)
    draw = ImageDraw.Draw(image)
    stroke = max(2, round(size * 3 / 32))
    node = max(1, round(size * 2.4 / 32))
    left = size * 8.6 / 32
    right = size * 23.4 / 32
    top = size * 8.5 / 32
    bottom = size * 23.5 / 32
    mid_x = size / 2
    upper_join = size * 15.9 / 32
    lower_join = size * 16.1 / 32
    draw.line([(left, top), (mid_x, upper_join), (right, top)], fill=glyph, width=stroke, joint="curve")
    draw.line([(left, bottom), (mid_x, lower_join), (right, bottom)], fill=glyph, width=stroke, joint="curve")
    cap = max(1, stroke // 2)
    for x, y in ((left, top), (right, top), (left, bottom), (right, bottom)):
        draw.ellipse((x - cap, y - cap, x + cap, y + cap), fill=glyph)
    draw.ellipse((mid_x - node, size / 2 - node, mid_x + node, size / 2 + node), fill=glyph)
    return image


def save_ico(path: Path, tile: tuple[int, int, int, int], glyph: tuple[int, int, int, int]) -> None:
    source = draw_mark(256, tile, glyph)
    source.save(path, format="ICO", sizes=[(16, 16), (32, 32), (48, 48)])


def save_png(path: Path, size: int, tile: tuple[int, int, int, int], glyph: tuple[int, int, int, int]) -> None:
    draw_app_icon(size, tile, glyph).save(path, format="PNG")


def write_wordmark_svg(path: Path, word_fill: str, tile: str, glyph: str) -> None:
    path.write_text(
        f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 220 40" role="img" aria-label="Premarex">
  <rect x="0" y="4" width="32" height="32" rx="8" fill="{tile}"/>
  <path d="M8.6 12.5 16 19.9 23.4 12.5" fill="none" stroke="{glyph}" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M8.6 27.5 16 20.1 23.4 27.5" fill="none" stroke="{glyph}" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>
  <circle cx="16" cy="20" r="2.4" fill="{glyph}"/>
  <text x="42" y="27" fill="{word_fill}" font-family="Inter, ui-sans-serif, system-ui, sans-serif" font-size="22" font-weight="750" letter-spacing="-0.6">Premarex</text>
</svg>
""",
        encoding="utf-8",
    )


def generate_social_preview(path: Path) -> None:
    width, height = 1200, 630
    image = Image.new("RGBA", (width, height), CANVAS)
    glow = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    glow_draw = ImageDraw.Draw(glow)
    glow_draw.ellipse((620, -80, 1280, 520), fill=(201, 255, 101, 42))
    glow_draw.ellipse((40, 280, 420, 720), fill=(201, 255, 101, 18))
    image = Image.alpha_composite(image, glow.filter(ImageFilter.GaussianBlur(48)))

    mark = draw_mark(148, LIME, DARK)
    image.alpha_composite(mark, (96, 168))

    draw = ImageDraw.Draw(image)
    title_font = ImageFont.truetype(str(font_path("Bold")), 92)
    tag_font = ImageFont.truetype(str(font_path("SemiBold")), 28)
    domain_font = ImageFont.truetype(str(font_path("SemiBold")), 22)
    draw.text((280, 188), "Premarex", font=title_font, fill=(241, 244, 237, 255))
    draw.text((280, 300), "Automatic prediction markets", font=tag_font, fill=MUTED)
    draw.text((96, 540), "premarex.com", font=domain_font, fill=LIME)
    image.convert("RGB").save(path, format="PNG", optimize=True)


def main() -> None:
    WEB_PUBLIC.mkdir(parents=True, exist_ok=True)
    WEB_APP.mkdir(parents=True, exist_ok=True)
    ADMIN_APP.mkdir(parents=True, exist_ok=True)

    save_ico(WEB_PUBLIC / "favicon.ico", LIME, DARK)
    save_ico(WEB_APP / "favicon.ico", LIME, DARK)
    save_ico(ADMIN_APP / "favicon.ico", ADMIN_LIME, ADMIN_DARK)
    save_png(WEB_PUBLIC / "apple-touch-icon.png", 180, LIME, DARK)
    save_png(WEB_APP / "apple-icon.png", 180, LIME, DARK)
    save_png(ADMIN_APP / "apple-icon.png", 180, ADMIN_LIME, ADMIN_DARK)
    write_wordmark_svg(WEB_PUBLIC / "premarex-logo.svg", "#f1f4ed", "#c9ff65", "#0a1005")
    write_wordmark_svg(WEB_PUBLIC / "premarex-logo-on-dark.svg", "#f1f4ed", "#c9ff65", "#0a1005")
    write_wordmark_svg(WEB_PUBLIC / "premarex-logo-on-light.svg", "#141a16", "#3f6a12", "#f3f5f0")
    generate_social_preview(WEB_PUBLIC / "premarex-social-preview.png")
    print("Premarex brand assets written")


if __name__ == "__main__":
    main()
