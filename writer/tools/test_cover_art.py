"""Tests for the procedural cover-art renderer and its art brief.

The print agent writes `profile/cover-brief.json` describing the cover in words
and palette; the renderer must honour it, tolerate a broken brief, and never
produce a flat or text-bearing image.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import cover_art  # noqa: E402
import print_profile  # noqa: E402

SMALL = (200, 304)


def _luma(image) -> np.ndarray:
    return np.asarray(image.convert("L"), dtype=float)


def test_resolve_colour_accepts_hex_rgb_and_names():
    assert cover_art.resolve_colour("#ff0000", None) == (255, 0, 0)
    assert cover_art.resolve_colour([10, 20, 30], None) == (10, 20, 30)
    assert cover_art.resolve_colour("old_gold", None) == cover_art.PALETTE["old_gold"]


@pytest.mark.parametrize("bad", [None, "", "not_a_colour", "#zzzzzz", [1], 42, {}])
def test_resolve_colour_falls_back_on_garbage(bad):
    fallback = (1, 2, 3)
    assert cover_art.resolve_colour(bad, fallback) == fallback


def test_render_is_deterministic_per_book():
    a, _ = cover_art.render("demo", SMALL)
    b, _ = cover_art.render("demo", SMALL)
    assert a.tobytes() == b.tobytes()


def test_render_differs_between_books():
    a, _ = cover_art.render("demo", SMALL)
    b, _ = cover_art.render("other", SMALL)
    assert a.tobytes() != b.tobytes()


def test_back_cover_is_an_even_wash_with_no_focal_object():
    """The back must carry the theme colour flatly, with nothing to look at."""
    from PIL import ImageFilter
    _, back = cover_art.render("demo", (300, 456))
    tone = _luma(back)
    height, width = tone.shape

    # Even distribution: quadrant means must sit close together.
    quadrants = [
        tone[:height // 2, :width // 2].mean(), tone[:height // 2, width // 2:].mean(),
        tone[height // 2:, :width // 2].mean(), tone[height // 2:, width // 2:].mean(),
    ]
    assert max(quadrants) - min(quadrants) < 12, f"back cover is uneven: {quadrants}"

    # No focal object: a heavily smoothed copy has almost no hotspots.
    from PIL import Image
    smooth = np.asarray(Image.fromarray(tone.astype("uint8")).filter(ImageFilter.BoxBlur(40)),
                        dtype=float)
    assert smooth.max() - smooth.min() < 70, "back cover has a focal hotspot"


def test_back_cover_inherits_the_front_theme_colour():
    brief = {"front": {"sky": "#3060a0"}}  # a blue world
    _, back = cover_art.render("demo", (200, 304), brief)
    r, g, b = [np.asarray(back.getchannel(c), dtype=float).mean() for c in ("R", "G", "B")]
    assert b > r, "back cover did not inherit the blue theme colour"


def test_back_ignores_scene_keys():
    """Scene parameters are front-only; they must not structure the back."""
    plain = cover_art.render("demo", (200, 304))[1].tobytes()
    noisy = cover_art.render("demo", (200, 304), {
        "back": {"motif": "arch", "trunks": 8, "glow": 2.0, "orb_radius": 0.15},
    })[1].tobytes()
    assert plain == noisy, "back cover reacted to front-only scene keys"


def test_brief_changes_the_render():
    base, _ = cover_art.render("demo", SMALL)
    brief = {"front": {"sky": "#ff0000", "light": "pale_bone", "trunks": 0}}
    briefed, _ = cover_art.render("demo", SMALL, brief)
    assert base.tobytes() != briefed.tobytes()


def test_brief_trunks_zero_opens_the_clearing():
    open_frame, _ = cover_art.render("demo", SMALL, {"front": {"trunks": 0}})
    dense_frame, _ = cover_art.render("demo", SMALL, {"front": {"trunks": 7}})
    # Foreground trunks darken the lower frame, so more trunks means less light.
    assert _luma(dense_frame).mean() < _luma(open_frame).mean()


def test_broken_brief_never_breaks_the_render():
    brief = {"front": {"sky": "not_a_colour", "trunks": "many", "glow": None,
                       "motif": 123, "mood": object()}}
    front, back = cover_art.render("demo", SMALL, brief)
    for image in (front, back):
        tone = _luma(image)
        assert tone.std() > 5, "render collapsed to a flat fill"


def test_empty_brief_matches_no_brief():
    a, _ = cover_art.render("demo", SMALL, {})
    b, _ = cover_art.render("demo", SMALL, None)
    assert a.tobytes() == b.tobytes()


def test_load_brief_reads_json_and_tolerates_damage(tmp_path):
    good = tmp_path / "cover-brief.json"
    good.write_text(json.dumps({"front": {"motif": "arch"}}), encoding="utf-8")
    assert cover_art.load_brief(good) == {"front": {"motif": "arch"}}

    broken = tmp_path / "broken.json"
    broken.write_text("{not json", encoding="utf-8")
    assert cover_art.load_brief(broken) == {}

    assert cover_art.load_brief(tmp_path / "absent.json") == {}


def test_cover_is_dark_enough_to_carry_light_type():
    """Both covers stay printable; only the front needs a highlight."""
    front, back = cover_art.render("demo", SMALL)

    front_tone = _luma(front)
    assert front_tone.mean() < 120, "front is too bright for light typography"
    assert front_tone.max() > 90, "front has no highlight to hold the eye"

    # The back is a flat wash by contract: dark, and deliberately without a
    # highlight or any structure that would pull attention from the front.
    back_tone = _luma(back)
    assert back_tone.mean() < 120, "back is too bright for light typography"
    assert back_tone.max() < 120, "back should carry no highlight"


def test_front_has_a_quiet_title_band_for_embossing():
    """The reserved band must stay flat so the bookname can be embossed there."""
    front, _ = cover_art.render("demo", (300, 456))
    tone = _luma(front)
    height = tone.shape[0]

    # Measure the *reserved* band only. Below it the artwork fades back in by
    # design, so including that region would measure the picture, not the band.
    band = tone[int(height * 0.10):int(height * 0.38), :]
    assert band.std() < 8, f"title band is not calm enough to emboss: std={band.std():.1f}"
    assert band.max() - band.min() < 40, "title band carries too much contrast"

    # ...while the body below still carries real artwork.
    assert tone[int(height * 0.55):].std() > 5, "artwork body has no structure"


def test_title_band_fades_into_the_artwork_without_a_seam():
    """The reserved band must hand over to the artwork gradually, not in a step."""
    front, _ = cover_art.render("demo", (300, 456))
    tone = _luma(front)
    height = tone.shape[0]

    # Measure adjacent rows densely: a *step* would show as a single large jump.
    rows = np.arange(int(height * 0.10), int(height * 0.72))
    means = np.array([tone[y].mean() for y in rows])
    jumps = np.abs(np.diff(means))

    # A real seam is one discontinuity, not the artwork's gradual darkening. Allow
    # a smooth change of up to ~8 levels between neighbouring rows.
    assert jumps.max() < 8, (
        f"visible step at the band edge: max jump {jumps.max():.1f} between rows "
        f"{rows[int(jumps.argmax())]} and {rows[int(jumps.argmax()) + 1]}"
    )


def test_metallic_strength_is_honoured():
    matte, _ = cover_art.render("demo", SMALL, {"front": {"metallic": 0}})
    plate, _ = cover_art.render("demo", SMALL, {"front": {"metallic": 1.5}})
    assert _luma(plate).mean() > _luma(matte).mean(), "metallic finish added no light"


def test_front_fills_the_page_without_letterboxing():
    """A full-bleed cover must have colour at every edge, not a framed picture."""
    front, _ = cover_art.render("demo", (240, 360))
    tone = _luma(front)
    for edge in (tone[:4, :], tone[-4:, :], tone[:, :4], tone[:, -4:]):
        assert edge.mean() > 5, "edge is empty — cover is letterboxed"


def test_brief_is_derived_from_the_book_storyline(tmp_path, monkeypatch):
    """The cover must follow the book's own objects, not a generic default."""
    pipeline = tmp_path / "pipeline"
    book_dir = pipeline / "demo"
    book_dir.mkdir(parents=True)
    (book_dir / "storyline.md").write_text(
        "# demo\n\nঘন অরণ্যের মধ্যে ভাঙা মন্দিরের পাশে ঝরনা বয়ে চলে; "
        "শ্যাওলা পাথর ঢাকে, আর বসন্তে ফুল ফোটে।\n",
        encoding="utf-8",
    )
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", pipeline)

    brief = print_profile.derive_art_brief("demo", {"book_long_title": "ডেমো"})

    assert brief["source"] == "storyline"
    motifs = brief["front"]["motifs"]
    assert "waterfall" in motifs, f"storyline names a waterfall but got {motifs}"
    assert len(motifs) <= 2, "too many objects clutter the cover"


def test_specific_landmark_outranks_the_general_setting(tmp_path, monkeypatch):
    """A waterfall outranks the forest around it, even when the forest is named first."""
    pipeline = tmp_path / "pipeline"
    book_dir = pipeline / "demo"
    book_dir.mkdir(parents=True)
    (book_dir / "storyline.md").write_text(
        "প্রথমে শালবন, তারপর অনেক পরে ঝরনা।", encoding="utf-8"
    )
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", pipeline)

    brief = print_profile.derive_art_brief("demo", {})

    assert brief["front"]["motifs"][0] == "waterfall", (
        "a specific landmark must outrank the general setting"
    )


def test_waterfall_is_not_occluded_by_the_arch(tmp_path, monkeypatch):
    """A book about a waterfall must show the waterfall, not a wall in front of it."""
    pipeline = tmp_path / "pipeline"
    book_dir = pipeline / "demo"
    book_dir.mkdir(parents=True)
    (book_dir / "storyline.md").write_text("ঝরনা ও ভাঙা মন্দির।", encoding="utf-8")
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", pipeline)

    brief = print_profile.derive_art_brief("demo", {})
    front, _ = print_profile.cover_art.render("demo", (240, 360), brief)
    tone = np.asarray(front.convert("L"), dtype=float)
    width = tone.shape[1]

    centre = tone[:, int(width * 0.42):int(width * 0.58)].mean()
    edges = np.concatenate([tone[:, :int(width * 0.15)].ravel(),
                            tone[:, int(width * 0.85):].ravel()]).mean()
    assert centre - edges > 10, "the waterfall is hidden behind another motif"


def test_thesis_names_the_objects_actually_drawn(tmp_path, monkeypatch):
    pipeline = tmp_path / "pipeline"
    book_dir = pipeline / "demo"
    book_dir.mkdir(parents=True)
    (book_dir / "storyline.md").write_text("ঝরনা ও ভাঙা মন্দির।", encoding="utf-8")
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", pipeline)

    brief = print_profile.derive_art_brief("demo", {"language": "Bengali"})

    assert "ঝরনা" in brief["thesis"]
    assert "মন্দির" in brief["thesis"]


def test_brief_is_derived_even_without_a_storyline(tmp_path, monkeypatch):
    """A book with no storyline still gets a usable brief and thesis."""
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", tmp_path / "empty")

    brief = print_profile.derive_art_brief("demo", {"book_long_title": "কোনো বই"})

    assert brief["front"]["motifs"], "fallback brief has no motif"
    assert brief["thesis"], "fallback brief has no thesis"
    assert brief["source"] == "fallback"


def test_write_emits_both_covers_with_dpi(tmp_path):
    written = cover_art.write("demo", tmp_path, SMALL)

    assert [p.name for p in written] == ["front.jpg", "back.jpg"]
    from PIL import Image
    for path in written:
        image = Image.open(path)
        assert image.format == "JPEG"
        assert image.size == SMALL
        assert image.info.get("dpi") == (300, 300)
