#!/usr/bin/env python3
"""cover_art.py - generate surreal cover and back-cover art for a printed book.

The images are **purely pictorial**: no title, no author, no lettering of any
kind. They are composed procedurally from the book's declared mood, so a print
run is deterministic and needs no external image service.

Both images use the page geometry recorded in the print profile, so they drop
straight into ``profile/pages/cover/front.jpg`` and
``profile/pages/backcover/back.jpg``.
"""

from __future__ import annotations

import hashlib
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

# Fallback geometry: the profile template's front cover (1679 x 2558 px).
DEFAULT_SIZE = (1679, 2558)

# Named colours the agent may use in a brief instead of raw RGB triples. They
# describe the palette of a forest threshold: moss, wet stone, old light.
PALETTE = {
    "deep_forest": (30, 48, 40),
    "night_green": (7, 12, 11),
    "moss": (58, 74, 52),
    "wet_stone": (72, 78, 72),
    "old_gold": (226, 208, 158),
    "pale_bone": (232, 226, 208),
    "bone": (214, 206, 188),
    "ash_blue": (176, 186, 190),
    "river_steel": (96, 110, 116),
    "mist": (150, 168, 152),
    "dusk_violet": (54, 48, 66),
    "indigo": (36, 40, 64),
    "ember": (168, 86, 48),
    "rust": (122, 64, 40),
    "teal": (40, 70, 70),
    "near_black": (5, 8, 9),
    "white": (255, 255, 255),
}


def resolve_colour(value, fallback):
    """Accept ``[r, g, b]``, ``"#rrggbb"``, or a PALETTE name; else *fallback*."""
    if isinstance(value, (list, tuple)) and len(value) >= 3:
        try:
            rgb = tuple(int(max(0, min(255, float(c)))) for c in value[:3])
            return rgb
        except (TypeError, ValueError):
            return fallback
    if isinstance(value, str):
        text = value.strip().lower()
        if text in PALETTE:
            return PALETTE[text]
        if text.startswith("#") and len(text) == 7:
            try:
                return tuple(int(text[i:i + 2], 16) for i in (1, 3, 5))
            except ValueError:
                return fallback
    return fallback


def load_brief(path: Path) -> dict:
    """Read an art brief written by the print agent.

    A brief lets the agent describe the cover in words — palette, mood, motifs,
    composition — instead of hard-coding colours here. Only recognised keys are
    honoured; anything missing falls back to the built-in composition, so an
    empty or partial brief still produces a valid cover.
    """
    import json

    try:
        data = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        return {}
    return data if isinstance(data, dict) else {}



def _rng(bookname: str, salt: str) -> np.random.Generator:
    """Stable per-book randomness, so re-running print yields the same art."""
    digest = hashlib.sha256(f"{bookname}:{salt}".encode("utf-8")).digest()
    return np.random.default_rng(int.from_bytes(digest[:8], "big"))


def _canvas(size: tuple[int, int], top, bottom) -> np.ndarray:
    width, height = size
    ramp = np.linspace(0.0, 1.0, height)[:, None, None]
    top = np.array(top, float).reshape(1, 1, 3)
    bottom = np.array(bottom, float).reshape(1, 1, 3)
    column = top * (1 - ramp) + bottom * ramp
    return np.repeat(column, width, axis=1)


def _blur(mask: np.ndarray, radius: float) -> np.ndarray:
    img = Image.fromarray(np.clip(mask * 255, 0, 255).astype(np.uint8))
    return np.asarray(img.filter(ImageFilter.GaussianBlur(radius)), dtype=float) / 255.0


def _glow(mask: np.ndarray, radius: float, strength: float) -> np.ndarray:
    return _blur(mask, radius) * strength


def _grain(shape: tuple[int, int], rng: np.random.Generator, amount: float) -> np.ndarray:
    """Soft organic mottling, not pixel noise."""
    height, width = shape
    low = rng.normal(0, 1, (max(2, height // 10), max(2, width // 10)))
    low = (low - low.min()) / max(1e-6, np.ptp(low))
    band = Image.fromarray((low * 255).astype(np.uint8)).resize((width, height), Image.BICUBIC)
    band = band.filter(ImageFilter.GaussianBlur(radius=max(2, width // 260)))
    return (np.asarray(band, dtype=float) - 128.0) / 128.0 * amount


def _vignette(shape: tuple[int, int], strength: float = 0.55) -> np.ndarray:
    height, width = shape
    yy, xx = np.mgrid[0:height, 0:width]
    cx, cy = width / 2, height * 0.46
    dist = np.sqrt(((xx - cx) / (width * 0.78)) ** 2 + ((yy - cy) / (height * 0.78)) ** 2)
    return 1.0 - np.clip(dist, 0, 1.4) ** 2 * strength


def _orb_layer(shape, rng, centre, radius, colour, halo):
    """A luminous disc, like a moon seen through canopy haze."""
    height, width = shape
    yy, xx = np.mgrid[0:height, 0:width]
    cx, cy = centre
    dist = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2)
    disc = np.clip((radius - dist) / 3.0, 0, 1)
    corona = np.exp(-((dist - radius) / (radius * 1.9)) ** 2) * halo
    alpha = np.clip(disc + corona, 0, 1)[:, :, None]
    return np.array(colour, float)[None, None, :], alpha


def _arch_silhouette(size, rng, *, base_frac: float, width_frac: float,
                     pillar_top_frac: float, jag: float):
    """A broken arch/wall silhouette: weathered, uneven, unmistakably ruined.

    Coordinates are fractions of the image height so the arch can be scaled to
    frame the luminous body rather than sit beside it.
    """
    width, height = size
    mask = Image.new("L", size, 0)
    draw = ImageDraw.Draw(mask)

    span = width * width_frac
    left = (width - span) / 2
    right = left + span
    base = height * base_frac
    thickness = max(10, int(width * 0.030))

    # Two pillars, tops broken unevenly.
    for px in (left, right - thickness):
        top = height * (pillar_top_frac + rng.uniform(0.0, jag))
        draw.rectangle([px, top, px + thickness, base], fill=255)
        for _ in range(12):
            notch = int(rng.integers(3, max(4, thickness // 2)))
            y0 = int(top + rng.integers(0, 40))
            draw.rectangle([px - notch, y0, px + thickness + notch, y0 + int(rng.integers(6, 36))],
                           fill=0)

    # Arch springing from the pillar tops.
    arch_top = height * (pillar_top_frac - 0.14 + rng.uniform(0.0, jag * 0.4))
    draw.pieslice([left, arch_top, right, base + (base - arch_top) * 0.9],
                  180, 360, fill=255, width=thickness)
    # Collapse the crown so the arch never reads as intact.
    for _ in range(16):
        cx = int(rng.integers(int(left) + int(span * 0.12), int(right) - int(span * 0.12)))
        draw.arc([cx - 110, arch_top - 60, cx + 110, arch_top + 150], 180, 360,
                 fill=0, width=int(thickness * 2.6))

    return np.asarray(mask, dtype=float) / 255.0


def _trunks(size, rng, count: int, *, height_frac: float):
    """Foreground trunks as near-black vertical masses."""
    width, height = size
    mask = Image.new("L", size, 0)
    draw = ImageDraw.Draw(mask)
    for _ in range(count):
        x = int(rng.integers(int(width * 0.03), int(width * 0.97)))
        w = int(rng.integers(int(width * 0.012), int(width * 0.045)))
        lean = rng.uniform(-0.03, 0.03) * width
        top = height * (1.0 - height_frac) + rng.uniform(-0.04, 0.05) * height
        draw.polygon(
            [(x, height), (x + w, height), (x + w + lean, top), (x + lean, top)],
            fill=255,
        )
    return np.asarray(mask, dtype=float) / 255.0


def _mist_bands(shape, rng, count: int, colour, opacity: float) -> tuple[np.ndarray, np.ndarray]:
    """Horizontal haze bands, blurred so they read as vapour, not stripes."""
    height, width = shape
    mask = np.zeros(shape, dtype=float)
    yy = np.arange(height)[:, None]
    for _ in range(count):
        centre = rng.uniform(height * 0.35, height * 0.92)
        spread = rng.uniform(height * 0.012, height * 0.055)
        mask += np.exp(-((yy - centre) ** 2) / (2 * spread ** 2)) * rng.uniform(0.4, 1.0)
    mask = _blur(np.clip(mask / max(1, count), 0, 1), max(2, width // 90)) * opacity
    return np.array(colour, float)[None, None, :], mask[:, :, None]


def _num(value, fallback, *, lo=None, hi=None):
    """Coerce a brief value to a bounded float, falling back on garbage.

    An art brief is authored by a language model, so a key may arrive as a
    string, a list, or ``None``. A broken value must degrade to the default
    rather than abort a print run.
    """
    try:
        number = float(value)
    except (TypeError, ValueError):
        return fallback
    if number != number:  # NaN
        return fallback
    if lo is not None:
        number = max(lo, number)
    if hi is not None:
        number = min(hi, number)
    return number


def _wash(size, *, rng, sky, ground, front_brief: dict,
          fallback_sky, fallback_ground) -> Image.Image:
    """Render the back cover: a soft abstract wash in the cover's palette.

    The back is deliberately *not* a scene. It carries the front's colour world
    as an evenly distributed, heavily blurred pattern — no arch, no luminous
    body, no trunks, no horizon, nothing for the eye to fix on. It reads as paper
    texture behind the blurb, and it never competes with the front cover.

    The theme colour is inherited from the front cover so the pair reads as one
    set; an explicit back palette in the brief overrides it.
    """
    width, height = size[0], size[1]

    sky = resolve_colour(sky, resolve_colour(front_brief.get("sky"), fallback_sky))
    ground = resolve_colour(ground, resolve_colour(front_brief.get("ground"), fallback_ground))

    # A near-flat field: the front's theme colour with only a whisper of shading,
    # so no part of the back draws the eye and no horizon forms.
    base = np.array(sky, float)
    top = base * 1.03
    bottom = np.array(ground, float) * 0.10 + base * 0.90
    img = _canvas(size, top, bottom)

    # Evenly distributed mottling: low-frequency fields summed with equal weight
    # so the pattern has no centre, then blurred until it is a soft paper grain.
    pattern = np.zeros((height, width), dtype=float)
    bands = 3
    for index in range(bands):
        field = rng.normal(0, 1, (max(2, height // 12), max(2, width // 12)))
        field = (field - field.min()) / max(1e-6, np.ptp(field))
        layer = Image.fromarray((field * 255).astype(np.uint8)).resize(
            (width, height), Image.BICUBIC
        ).filter(ImageFilter.GaussianBlur(radius=max(3, width // 40)))
        pattern += np.asarray(layer, dtype=float) / bands
    pattern = (pattern - pattern.mean()) / max(1e-6, pattern.std())

    # A little warmth variation across the field, still evenly spread.
    colour = np.array(sky, float)[None, None, :]
    img = img * 0.86 + colour * 0.14
    img += (pattern * 7.0)[:, :, None]

    # Even, symmetric edge falloff — not a vignette aimed at a subject.
    yy, xx = np.mgrid[0:height, 0:width]
    edge = np.minimum(
        np.minimum(xx, width - 1 - xx) / (width * 0.5),
        np.minimum(yy, height - 1 - yy) / (height * 0.5),
    )
    img *= (0.90 + 0.10 * np.clip(edge, 0, 1))[:, :, None]

    return Image.fromarray(np.clip(img, 0, 255).astype(np.uint8), "RGB")


def _metallic(img: np.ndarray, rng, *, strength: float = 1.0,
              tint: tuple[float, float, float] = (1.0, 1.0, 1.0)) -> np.ndarray:
    """Give a flat render a metallic sheen.

    Metal is not a gradient: it is *directional* microstructure. Three passes, all
    low-frequency so the result still reads as a printed abstract rather than
    noise:

    1. **Brushed grain** — fine streaks along a diagonal, the marks of an abrasive.
    2. **Anisotropic specular** — a broad sheet highlight that catches one corner
       and falls away, like light on a curved plate.
    3. **Oxidised mottling** — slow tonal drift so the surface looks patinated,
       not machine-flat.

    The result is remapped around the original mean, so the palette is preserved
    and the treatment adds sheen rather than contrast.
    """
    height, width = img.shape[0], img.shape[1]
    luminance = img.mean(axis=2, keepdims=True)

    # 1. Brushed grain: stretched noise, blurred along one axis only.
    streak_h, streak_w = max(2, height // 6), max(2, width // 3)
    brushed = rng.normal(0, 1, (streak_h, streak_w))
    brushed = (brushed - brushed.min()) / max(1e-6, np.ptp(brushed))
    brushed = Image.fromarray((brushed * 255).astype(np.uint8)).resize(
        (width, height), Image.BICUBIC
    ).filter(ImageFilter.GaussianBlur(radius=max(1.0, width / 900)))
    brushed = np.asarray(brushed, dtype=float) / 255.0 - 0.5

    # 2. Anisotropic specular sheet: a soft diagonal sweep across the plate, with
    # a bright leading edge that falls off toward the far corner.
    yy, xx = np.mgrid[0:height, 0:width]
    sheet = (xx / width) * 0.62 + (yy / height) * 0.38
    sheet = np.exp(-((sheet - 0.38) / 0.46) ** 2)[:, :, None]

    # 3. Patina: slow tonal drift, blurred hard so it never becomes a blotch.
    patina = rng.normal(0, 1, (max(2, height // 40), max(2, width // 40)))
    patina = (patina - patina.min()) / max(1e-6, np.ptp(patina))
    patina = Image.fromarray((patina * 255).astype(np.uint8)).resize(
        (width, height), Image.BICUBIC
    ).filter(ImageFilter.GaussianBlur(radius=max(4, width / 24)))
    patina = np.asarray(patina, dtype=float)[:, :, None] / 255.0 - 0.5

    # Metal adds light where it catches, and only slightly darkens where it does
    # not. Keep the sheet positive so the plate brightens rather than dims.
    sheen = (brushed[:, :, None] * 6.0
             + sheet * 14.0
             + patina * 8.0) * strength
    out = img + sheen * np.array(tint, float)[None, None, :]
    # Let the sheen actually light the plate: blend toward it rather than
    # cancelling its mean, which would remove every highlight it just added.
    weight = min(1.0, 0.55 * strength)
    return img * (1 - weight) + out * weight


def _title_safe_zone(size, *, top_frac: float = 0.06, bottom_frac: float = 0.46,
                      softness: float = 0.06, tail: float = 0.0) -> np.ndarray:
    """A 0..1 mask marking the area that must stay quiet for the title.

    The bookname is embossed into the upper part of the cover, so that band has
    to carry the colour evenly: no highlight, no focal object, no steep gradient.
    The mask ramps softly at both edges so the flattening is invisible.

    *tail* extends a gentle decay below *bottom_frac*, so the artwork beneath is
    eased in rather than starting at a hard cliff — the eye must never catch the
    edge of the reserved band.
    """
    height = size[1]
    yy = np.arange(height, dtype=float) / height
    ramp_in = np.clip((yy - top_frac) / max(1e-6, softness), 0, 1)
    ramp_out = np.clip((bottom_frac - yy) / max(1e-6, softness), 0, 1)
    mask = np.minimum(ramp_in, ramp_out)
    # Smoothstep for a gentle roll-off rather than a visible band edge.
    mask = mask * mask * (3 - 2 * mask)
    if tail > 0:
        # A long, low tail that fades the flattening gradually into the artwork.
        # The tail starts at the band's *inner* edge and decays slowly, so the tone
        # the band holds has time to meet the artwork's tone rather than stepping.
        beyond = np.clip((yy - (bottom_frac - softness)) / max(1e-6, tail), 0, 1)
        decay = np.clip(1 - beyond, 0, 1)
        decay = decay * decay * (3 - 2 * decay)
        mask = np.maximum(mask, decay)
    return np.repeat(mask[:, None], size[0], axis=1)


def _flatten_zone(img: np.ndarray, mask: np.ndarray, target: np.ndarray) -> np.ndarray:
    """Pull a region toward a flat target colour, preserving the overall hue."""
    blend = mask[:, :, None]
    return img * (1 - blend) + target * blend


_MOTIFS = ("arch", "ruin", "temple", "threshold_gate",
           "waterfall", "moss_wall", "canopy", "blossom", "still_water")


def _waterfall(size, rng, mask_scale: float = 1.0) -> np.ndarray:
    """A vertical falling-water column: bright streaks over a dark gorge."""
    width, height = size
    column = Image.new("L", size, 0)
    draw = ImageDraw.Draw(column)
    cx = int(width * 0.5)
    half = int(width * 0.14 * mask_scale)
    draw.rectangle([cx - half, int(height * 0.10), cx + half, int(height * 0.74)], fill=255)
    # Fray the edges so the fall never reads as a painted stripe.
    for _ in range(160):
        x = int(rng.integers(cx - half, cx + half))
        y0 = int(rng.integers(int(height * 0.10), int(height * 0.74)))
        draw.line([(x, y0), (x, y0 + int(rng.integers(20, 130)))], fill=0,
                  width=int(rng.integers(1, 4)))
    body = np.asarray(column, dtype=float) / 255.0
    return _blur(body, max(2.0, width / 120))


def _canopy_veil(size, rng, density: float = 1.0) -> np.ndarray:
    """Leaf-mass covering the top of the frame, thinning downward."""
    width, height = size
    veil = Image.new("L", size, 0)
    draw = ImageDraw.Draw(veil)
    count = int(420 * density)
    for _ in range(count):
        x = int(rng.integers(-40, width + 40))
        y = int(rng.integers(-40, int(height * 0.52)))
        r = int(rng.integers(int(width * 0.008), int(width * 0.045)))
        draw.ellipse([x - r, y - r, x + r, y + int(r * 0.7)], fill=255)
    mask = np.asarray(veil, dtype=float) / 255.0
    # Fade out with depth so the canopy has an edge, not a hard band.
    yy = np.arange(height, dtype=float)[:, None] / height
    mask *= np.clip(1.0 - (yy - 0.28) / 0.32, 0, 1)
    return _blur(mask, max(3.0, width / 60))


def _blossom_field(size, rng, count: int = 70) -> np.ndarray:
    """Scattered small blooms: a flower season, evenly spread, no single subject."""
    width, height = size
    field = Image.new("L", size, 0)
    draw = ImageDraw.Draw(field)
    for _ in range(count):
        x = int(rng.integers(0, width))
        y = int(rng.integers(int(height * 0.18), height))
        r = int(rng.integers(int(width * 0.004), int(width * 0.016)))
        draw.ellipse([x - r, y - r, x + r, y + r], fill=255)
    mask = np.asarray(field, dtype=float) / 255.0
    return _blur(mask, max(1.5, width / 260))


def _moss_patch(size, rng) -> np.ndarray:
    """Low moss growth creeping up stone from the bottom."""
    width, height = size
    patch = Image.new("L", size, 0)
    draw = ImageDraw.Draw(patch)
    for _ in range(260):
        x = int(rng.integers(0, width))
        y = int(rng.integers(int(height * 0.55), height))
        r = int(rng.integers(int(width * 0.012), int(width * 0.055)))
        draw.ellipse([x - r, y - r, x + r, y + r], fill=255)
    mask = np.asarray(patch, dtype=float) / 255.0
    yy = np.arange(height, dtype=float)[:, None] / height
    mask *= np.clip((yy - 0.45) / 0.35, 0, 1)
    return _blur(mask, max(3.0, width / 70))


def _compose(size, *, rng, sky, ground, orb_colour, ground_water: bool,
             arch: bool, front: bool, brief: dict | None = None) -> Image.Image:
    width, height = size[0], size[1]
    brief = brief or {}
    front_brief = brief.get("front" if front else "back", {}) or {}

    # --- brief-driven palette and motifs (all optional)
    sky = resolve_colour(front_brief.get("sky"), sky)
    ground = resolve_colour(front_brief.get("ground"), ground)
    orb_colour = resolve_colour(front_brief.get("light"), orb_colour)
    fog_colour = resolve_colour(front_brief.get("haze"), (150, 168, 152))
    motif = str(front_brief.get("motif") or "").strip() or ("arch" if arch else "still_water")
    mood = str(front_brief.get("mood") or "").strip().lower()
    if not isinstance(front_brief.get("mood"), (str, type(None))):
        mood = ""

    # Motifs the composition understands. Anything unrecognised degrades to the
    # default for that side rather than producing an empty frame.
    # Objects named by the book's storyline. Each draws its own form, so the cover
    # shows what the book is actually about.
    # Objects named by the book's storyline. A book usually declares several, so
    # both `motif` (one) and `motifs` (a list) are honoured; each draws its own form.
    motif_list = front_brief.get("motifs")
    if isinstance(motif_list, str):
        motif_list = [motif_list]
    if not isinstance(motif_list, list):
        motif_list = [motif]
    motif_list = [str(m).strip().lower() for m in motif_list if str(m).strip()]

    show_waterfall = "waterfall" in motif_list
    show_canopy = "canopy" in motif_list
    show_blossom = "blossom" in motif_list
    show_moss = "moss_wall" in motif_list

    # An arch frames the light — but never occludes the book's own object. A ruined
    # arch in front of a waterfall would simply hide it, so the two are exclusive.
    arch = bool({"arch", "ruin", "temple", "threshold_gate"} & set(motif_list))
    if show_waterfall or show_canopy or show_blossom:
        arch = False
    trunk_count = int(_num(front_brief.get("trunks"), 4 if front else 3, lo=0, hi=8))
    shaft_width = _num(front_brief.get("shaft_width"), 0.42 if front else 0.52, lo=0.15, hi=0.95)
    # Glow is the halo around the luminous body. It may be switched off entirely:
    # a cover lit uniformly has no focal light at all.
    uniform = bool(front_brief.get("uniform_light"))
    glow = 0.0 if uniform else _num(front_brief.get("glow"), 1.35 if front else 1.0,
                                    lo=0.0, hi=2.2)
    vignette_strength = _num(front_brief.get("vignette"), 0.58 if front else 0.50, lo=0.1, hi=0.9)
    if mood in {"still", "quiet", "calm"}:
        vignette_strength = min(0.75, vignette_strength + 0.06)
    elif mood in {"ominous", "storm", "heavy"}:
        vignette_strength = min(0.85, vignette_strength + 0.14)

    # A front cover is printed full bleed, so the composition must reach all four
    # edges: the focal object sits low and large enough to fill the page, and the
    # arch spans wider than a portrait crop would suggest.
    focal_y = 0.60 if front else 0.335
    arch_width_frac = 0.92 if front else 0.72
    trunk_height_frac = 0.72 if front else 0.55

    img = _canvas(size, sky, ground)

    yy, xx = np.mgrid[0:height, 0:width]
    # Light shaft through the canopy. Skipped when the cover asks for uniform
    # light: a single directional beam is exactly the contrast to avoid.
    if not uniform:
        shaft_cx = width * (0.34 if front else 0.68)
        shaft = np.exp(-(((xx - shaft_cx) / (width * shaft_width)) ** 2
                         + ((yy - height * 0.10) / (height * 0.62)) ** 2))
        img += (shaft * 26)[:, :, None]

    # Distant haze behind the subject.
    colour, mask = _mist_bands((height, width), rng, 5, fog_colour, 0.30)
    img = img * (1 - mask) + colour * mask

    # Leaf mass overhead is the background layer: it must sit behind the objects
    # the book leads with, or the forest simply hides them.
    if show_canopy:
        veil = _canopy_veil(size, rng)
        leaf = np.array([16, 30, 20], float)
        img = img * (1 - veil[:, :, None] * 0.90) + leaf * (veil[:, :, None] * 0.90)

    # The luminous body, held inside the arch. Under uniform light there is no orb
    # and no corona: the scene is lit evenly by the whole sky, not from one point.
    if not uniform:
        orb_centre = (width * 0.50, height * focal_y)
        orb_radius = width * _num(front_brief.get("orb_radius"),
                                  0.105 if front else 0.052, lo=0.015, hi=0.16)
        orb_rgb = np.array(orb_colour, float)
        disc_rgb, disc_a = _orb_layer((height, width), rng, orb_centre, orb_radius,
                                      orb_rgb, glow)
        img = img * (1 - disc_a) + disc_rgb * disc_a

    # A waterfall leads the book: a pale falling column over a dark gorge.
    if show_waterfall:
        fall = _waterfall(size, rng)
        pale = np.array([214, 226, 220], float)
        strength = fall[:, :, None] * _num(front_brief.get("waterfall"), 0.86, lo=0.0, hi=1.0)
        img = img * (1 - strength) + pale * strength
        # Spray where the fall lands.
        spray = _blur(fall, max(6.0, width / 26))
        img = img * (1 - spray[:, :, None] * 0.35) + pale * (spray[:, :, None] * 0.35)

    # Ruined arch framing the body.
    if arch:
        mask = _arch_silhouette(size, rng, base_frac=0.94 if front else 0.875,
                                width_frac=arch_width_frac,
                                pillar_top_frac=0.44 if front else 0.50, jag=0.16)
        mask = _blur(mask, 1.4)
        shadow = np.array([7, 11, 10], float)
        img = img * (1 - mask[:, :, None] * 0.97) + shadow * (mask[:, :, None] * 0.97)

    # Moss creeping up the stone.
    if show_moss:
        moss = _moss_patch(size, rng)
        moss_rgb = np.array(resolve_colour("moss", (58, 74, 52)), float)
        img = img * (1 - moss[:, :, None] * 0.72) + moss_rgb * (moss[:, :, None] * 0.72)

    # Flower season: scattered blooms, evenly spread.
    if show_blossom:
        blooms = _blossom_field(size, rng)
        bloom_rgb = np.array(orb_colour, float)
        img = img * (1 - blooms[:, :, None] * 0.80) + bloom_rgb * (blooms[:, :, None] * 0.80)

    # Foreground trunks.
    trunks = _blur(_trunks(size, rng, max(0, trunk_count), height_frac=trunk_height_frac), 1.6)
    img = img * (1 - trunks[:, :, None] * 0.92) + np.array([6, 9, 8], float) * (trunks[:, :, None] * 0.92)

    # Water: mirror the lower third and smear it vertically.
    if ground_water:
        horizon = int(height * 0.875)
        below = img[horizon:, :, :]
        mirrored = below[::-1, :, :]
        smear = Image.fromarray(np.clip(mirrored, 0, 255).astype(np.uint8))
        smear = smear.filter(ImageFilter.GaussianBlur(radius=max(2, width // 200)))
        smear = np.asarray(smear, dtype=float)
        depth = np.linspace(0.12, 1.0, smear.shape[0])[:, None, None]
        streak = _grain((smear.shape[0], width), rng, 10.0)[:, :, None]
        smear = smear * (1 - 0.30 * depth) + streak * depth * 0.55
        img[horizon:, :, :] = img[horizon:, :, :] * 0.30 + smear * 0.70

    # Final atmosphere: grain, vignette, slight cool shift in shadow.
    img += _grain((height, width), rng, 11.0)[:, :, None]
    img *= _vignette((height, width), vignette_strength)[:, :, None]

    if front:
        # Metallic plate finish: brushed grain, a specular sheet, and patina. The
        # treatment adds sheen without raising contrast.
        metallic_strength = _num(front_brief.get("metallic"), 1.0, lo=0.0, hi=2.0)
        if metallic_strength > 0:
            img = _metallic(img, rng, strength=metallic_strength)

        # Title-safe band: the bookname is embossed into the upper part of the
        # cover, so that area is flattened to an even tone. No highlight, no focal
        # object, no steep gradient can sit under the embossing.
        zone = _title_safe_zone(size,
                                top_frac=_num(front_brief.get("title_top"), 0.055,
                                              lo=0.0, hi=0.30),
                                bottom_frac=_num(front_brief.get("title_bottom"), 0.46,
                                                 lo=0.05, hi=0.9),
                                softness=_num(front_brief.get("title_softness"), 0.07,
                                              lo=0.01, hi=0.25),
                                tail=_num(front_brief.get("title_tail"), 0.20,
                                          lo=0.0, hi=0.45))
        # Flatten the band toward a strongly blurred copy of the image, then keep
        # the band's own vertical falloff. The image darkens toward the bottom, so
        # a band flattened to one constant tone would step down at its edge; the
        # blurred target carries that falloff and blends seamlessly.
        from PIL import Image as _Image
        blurred = _Image.fromarray(np.clip(img, 0, 255).astype(np.uint8)).filter(
            ImageFilter.GaussianBlur(radius=max(8.0, height * 0.10))
        )
        flat = np.asarray(blurred, dtype=float)

        # Row-wise mean over the middle of the cover: the tone the artwork holds
        # at each height, independent of the local detail the blur removes.
        core = img[:, int(width * 0.15):int(width * 0.85), :]
        row_tone = core.mean(axis=1, keepdims=True)
        row_tone = np.repeat(row_tone, width, axis=1)
        # Smooth the profile so it varies gently rather than row by row.
        prof = _Image.fromarray(np.clip(row_tone, 0, 255).astype(np.uint8)).filter(
            ImageFilter.GaussianBlur(radius=max(6.0, height * 0.06))
        )
        profile = np.asarray(prof, dtype=float)

        # Inside the band: the smooth profile. Outside: the real image.
        img = img * (1 - zone[:, :, None]) + profile * zone[:, :, None]

    return Image.fromarray(np.clip(img, 0, 255).astype(np.uint8), "RGB")


def render(bookname: str, size: tuple[int, int] | None = None,
           brief: dict | None = None) -> tuple[Image.Image, Image.Image]:
    """Return ``(front, back)`` art derived from *bookname*.

    The **front** is a composed abstract scene. The **back** is only its colour
    world: an evenly distributed, heavily blurred wash with no focal object,
    inheriting the front's theme palette.

    *brief* is the art direction written by the print agent (see
    ``load_brief``). It only refines the built-in composition; a missing or
    partial brief still yields a complete pair.
    """
    size = size or DEFAULT_SIZE
    brief = brief or {}
    front_brief = brief.get("front", {}) or {}
    back_brief = brief.get("back", {}) or {}

    front_sky = (58, 78, 68)
    front = _compose(
        size,
        rng=_rng(bookname, "front"),
        sky=front_sky, ground=(14, 20, 19),
        orb_colour=(226, 208, 158),
        ground_water=True, arch=True, front=True,
        brief=brief,
    )
    back = _wash(
        size,
        rng=_rng(bookname, "back-wash"),
        sky=back_brief.get("sky"),
        ground=back_brief.get("ground"),
        front_brief=front_brief,
        fallback_sky=front_sky,
        fallback_ground=(5, 8, 9),
    )
    return front, back


def write(bookname: str, profile_dir: Path, size: tuple[int, int] | None = None,
          quality: int = 92, brief: dict | None = None) -> list[Path]:
    """Write ``front.jpg`` and ``back.jpg`` into the profile's page folders."""
    front, back = render(bookname, size, brief)
    written: list[Path] = []
    for image, relative in (
        (front, Path("pages") / "cover" / "front.jpg"),
        (back, Path("pages") / "backcover" / "back.jpg"),
    ):
        target = profile_dir / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        image.save(target, "JPEG", quality=quality, optimize=True, dpi=(300, 300))
        written.append(target)
    return written
