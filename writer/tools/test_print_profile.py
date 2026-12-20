"""Tests for the `/book print` print-profile builder.

`print` requires a published book, always uses the latest version, and writes
only `profile/{preface,author,index}.md` — the published prose must stay
untouched.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import print_profile  # noqa: E402


def _printer_profile(bookname: str = "demo") -> Path:
    return print_profile.PRINTER_ROOT / bookname / "printer"


def _make_version(root: Path, bookname: str, version: str,
                  chapters: list[tuple[str, str, list[str]]]) -> Path:
    version_dir = root / bookname / version
    for name, title, poems in chapters:
        folder = version_dir / "chapters" / name
        folder.mkdir(parents=True)
        (folder / "chapter.json").write_text(
            json.dumps({
                "chapter_title": title,
                "chapter_summary": f"{title} summary.",
                "segments": [{"segment_title": poem} for poem in poems],
            }, ensure_ascii=False),
            encoding="utf-8",
        )
    (version_dir / "book.md").write_text(f"# {bookname} title\n", encoding="utf-8")
    return version_dir


@pytest.fixture()
def sandbox(tmp_path, monkeypatch):
    published = tmp_path / "published"
    pipeline = tmp_path / "pipeline"
    published.mkdir()
    pipeline.mkdir()
    monkeypatch.setattr(print_profile, "PUBLISHED_ROOT", published)
    monkeypatch.setattr(print_profile, "PIPELINE_ROOT", pipeline)
    monkeypatch.setattr(print_profile, "PRINTER_ROOT", tmp_path / "projects")
    return published, pipeline


def test_writes_the_full_print_page_set(sandbox, monkeypatch):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a", "b"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (240, 360))

    resolved, written = print_profile.build("demo")

    assert resolved == version
    expected = [
        "pages/cover/front.jpg", "pages/blurb/preface.md", "pages/author/author.md",
        "pages/publisher/title.rtf", "pages/publisher/copyright.rtf",
        "pages/publisher/dedicate.rtf", "pages/publisher/publisher.rtf",
        "pages/index/index.md", "pages/content/content.md",
        "pages/appendix/appendix.md", "pages/backcover/back.jpg",
    ]
    root = _printer_profile()
    assert [p.relative_to(root).as_posix() for p in written] == expected


def test_copies_published_progress_to_project_printer_folder(
    sandbox, monkeypatch, tmp_path,
):
    published, _ = sandbox
    version = _make_version(
        published, "demo", "version1", [("1", "One", ["a"])],
    )
    progress = version / "progress.json"
    progress.write_text(
        json.dumps({
            "book_name": "demo",
            "published_version": 1,
            "updated_by": "publish",
            "updated_date": "2026-12-13T00:00:00Z",
        }),
        encoding="utf-8",
    )
    printer_root = tmp_path / "projects"
    monkeypatch.setattr(print_profile, "PRINTER_ROOT", printer_root)

    print_profile.build("demo")

    copied = printer_root / "demo" / "printer" / "progress.json"
    assert copied.read_bytes() == progress.read_bytes()


def test_cover_art_is_image_only_and_has_no_text(sandbox, monkeypatch):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (320, 480))

    print_profile.build("demo")

    from PIL import Image
    import numpy as np

    front = Image.open(_printer_profile() / "pages" / "cover" / "front.jpg")
    assert front.format == "JPEG"
    # The front is a composed scene: real tonal range proves a rendered image.
    front_tone = np.asarray(front.convert("L"), dtype=float)
    assert front_tone.std() > 8, "front cover art is flat"
    assert front_tone.max() - front_tone.min() > 40, "front cover lacks tonal range"

    back = Image.open(_printer_profile() / "pages" / "backcover" / "back.jpg")
    assert back.format == "JPEG"
    # The back is a flat wash by contract: it must not be an empty black frame,
    # but it must carry no scene structure.
    back_tone = np.asarray(back.convert("L"), dtype=float)
    assert back_tone.mean() > 5, "back cover wash is effectively blank"
    assert back_tone.std() < 20, "back cover is not an even wash"

    # The publisher title page remains the only lettered cover, and it is separate.
    title_rtf = (_printer_profile() / "pages" / "publisher" / "title.rtf").read_text(encoding="utf-8")
    assert title_rtf.startswith("{\\rtf1")
    assert "\\u" in title_rtf


def test_cover_art_is_deterministic_per_book(sandbox, monkeypatch):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (240, 360))

    print_profile.build("demo")
    first = (_printer_profile() / "pages" / "cover" / "front.jpg").read_bytes()
    print_profile.build("demo")
    second = (_printer_profile() / "pages" / "cover" / "front.jpg").read_bytes()

    assert first == second


def test_markdown_pages_are_stamped_and_rtf_pages_are_not(sandbox):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])

    print_profile.build("demo")

    root = _printer_profile()
    for name in ("pages/blurb/preface.md", "pages/author/author.md",
                 "pages/index/index.md", "pages/content/content.md",
                 "pages/appendix/appendix.md"):
        text = (root / name).read_text(encoding="utf-8")
        assert text.startswith("# ")
        assert "updated_by:** print" in text
    for name in ("pages/publisher/title.rtf", "pages/publisher/copyright.rtf",
                 "pages/publisher/dedicate.rtf", "pages/publisher/publisher.rtf"):
        text = (root / name).read_text(encoding="utf-8")
        assert text.startswith("{\\rtf1")
        assert "updated_by" not in text


def test_rtf_pages_escape_bengali_and_balance_braces(sandbox):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "ড়াঢ়য়", ["a"])])

    print_profile.build("demo")

    for path in (_printer_profile() / "pages").glob("**/*.rtf"):
        text = path.read_text(encoding="utf-8")
        assert text.count("{") == text.count("}"), path.name
        # Bengali must never appear raw in an RTF stream.
        assert not any("\u0980" <= ch <= "\u09ff" for ch in text), path.name
        assert "\\u" in text, path.name


def test_pages_follow_the_declared_language(sandbox):
    published, pipeline = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    (pipeline / "demo").mkdir(parents=True)
    (pipeline / "demo" / "book.json").write_text(
        json.dumps({"language": "English"}), encoding="utf-8"
    )

    print_profile.build("demo")

    index = ((_printer_profile() / "pages" / "index" / "index.md")).read_text(encoding="utf-8")
    appendix = ((_printer_profile() / "pages" / "appendix" / "appendix.md")).read_text(encoding="utf-8")
    assert index.startswith("# Contents")
    assert appendix.startswith("# Appendix")


def test_uses_latest_version_not_first(sandbox):
    published, _ = sandbox
    _make_version(published, "demo", "version1", [("1", "Old", ["a"])])
    newest = _make_version(published, "demo", "version2", [("1", "New", ["a"])])

    resolved, _ = print_profile.build("demo")

    assert resolved == newest
    assert "New" in (_printer_profile() / "pages" / "index" / "index.md").read_text(encoding="utf-8")


def test_named_version_overrides_the_latest(sandbox):
    published, _ = sandbox
    older = _make_version(published, "demo", "version1", [("1", "Old", ["a"])])
    _make_version(published, "demo", "version2", [("1", "New", ["a"])])

    for selector in (1, "1", "version1"):
        resolved, _ = print_profile.build("demo", selector)
        assert resolved == older
        index = (_printer_profile() / "pages" / "index" / "index.md").read_text(encoding="utf-8")
        assert "Old" in index
        assert "New" not in index


def test_unknown_version_is_rejected(sandbox):
    published, _ = sandbox
    _make_version(published, "demo", "version1", [("1", "One", ["a"])])

    with pytest.raises(ValueError, match="not found"):
        print_profile.build("demo", 9)
    with pytest.raises(ValueError, match="Invalid print version"):
        print_profile.build("demo", "latest")


def test_unpublished_book_is_rejected(sandbox):
    with pytest.raises(ValueError, match="has not been published"):
        print_profile.build("missing")

    (print_profile.PUBLISHED_ROOT / "empty").mkdir()
    with pytest.raises(ValueError, match="No published version"):
        print_profile.build("empty")


def test_index_numbers_chapters_and_preface_lists_poems(sandbox):
    published, _ = sandbox
    version = _make_version(
        published, "demo", "version1",
        [("1", "One", ["first"]), ("2", "Two", ["second", "third"])],
    )

    print_profile.build("demo")

    index = ((_printer_profile() / "pages" / "index" / "index.md")).read_text(encoding="utf-8")
    assert "1. **One**" in index and "2. **Two**" in index
    assert "2 কবিতা" in index

    preface = ((_printer_profile() / "pages" / "blurb" / "preface.md")).read_text(encoding="utf-8")
    for poem in ("first", "second", "third"):
        assert poem in preface


def test_index_uses_published_version_progress_snapshot(sandbox):
    published, _ = sandbox
    version = _make_version(
        published, "demo", "version3",
        [("1", "One", ["first"]), ("2", "Two", ["second"]),
         ("3", "Three", ["third"])],
    )
    (version / "progress.json").write_text(
        json.dumps({
            "chapters": [
                {"chapter_number": 2, "status": "published",
                 "published": True, "published_version": 3},
                {"chapter_number": 1, "status": "published",
                 "published": True, "published_version": 3},
                {"chapter_number": 3, "status": "published",
                 "published": True, "published_version": 2},
            ],
        }),
        encoding="utf-8",
    )

    print_profile.build("demo")

    index = (_printer_profile() / "pages" / "index" / "index.md").read_text(
        encoding="utf-8",
    )
    assert "1. **Two**" in index
    assert "2. **One**" in index
    assert "Three" not in index


def test_published_prose_is_not_modified(sandbox):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    book_md = version / "book.md"
    before = book_md.read_bytes()

    print_profile.build("demo")

    assert book_md.read_bytes() == before


def test_author_from_profile_is_used(sandbox):
    published, pipeline = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    profile = pipeline / "demo" / "profile" / "publish" / "default"
    profile.mkdir(parents=True)
    (profile / "profile.json").write_text(
        json.dumps({"book": {"author": "Jane Doe", "about_author": "A poet."}}),
        encoding="utf-8",
    )

    print_profile.build("demo")

    author_page = (_printer_profile() / "pages" / "author" / "author.md").read_text(encoding="utf-8")
    assert "Jane Doe" in author_page
    assert "A poet." in author_page


def test_template_byline_outranks_a_folder_slug(sandbox):
    """`user_name` is a slug, never a byline: the template's real name wins."""
    published, pipeline = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    (pipeline / "demo").mkdir(parents=True)
    (pipeline / "demo" / "book.json").write_text(
        json.dumps({"user_name": "jane_doe"}), encoding="utf-8"
    )

    print_profile.build("demo")

    author_page = (_printer_profile() / "pages" / "author" / "author.md").read_text(encoding="utf-8")
    assert "jane_doe" not in author_page
    # The template ships a real byline, which must be used instead of the slug.
    assert print_profile._template_profile()["book"]["author"] in author_page


def test_cover_art_replaces_an_existing_image(sandbox, monkeypatch):
    """A cover already in the profile must never survive a print run."""
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (240, 360))

    front = _printer_profile() / "pages" / "cover" / "front.jpg"
    front.parent.mkdir(parents=True)
    front.write_bytes(b"stock-photo-placeholder")

    print_profile.build("demo")

    assert front.is_file()
    assert front.read_bytes() != b"stock-photo-placeholder"
    from PIL import Image
    assert Image.open(front).format == "JPEG"


def test_print_always_writes_a_cover_brief(sandbox, monkeypatch):
    """Every print run must materialise cover-brief.json beside the cover."""
    published, pipeline = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (200, 304))
    (pipeline / "demo").mkdir(parents=True)
    (pipeline / "demo" / "storyline.md").write_text(
        "ঝরনা ও ভাঙা মন্দির।", encoding="utf-8"
    )

    print_profile.build("demo")

    brief_path = _printer_profile() / "pages" / "cover" / "cover-brief.json"
    assert brief_path.is_file(), "print did not write cover-brief.json"
    brief = json.loads(brief_path.read_text(encoding="utf-8"))
    assert brief["thesis"], "the brief carries no thesis"
    assert "ঝরনা" in brief["thesis"], f"thesis ignores the book's objects: {brief['thesis']}"


def test_brief_is_rewritten_even_when_one_already_exists(sandbox, monkeypatch):
    """A stale thesis must be replaced by one describing the current book."""
    published, pipeline = sandbox
    version = _make_version(published, "demo", "version1", [("1", "One", ["a"])])
    monkeypatch.setattr(print_profile, "_art_size", lambda profile: (200, 304))
    (pipeline / "demo").mkdir(parents=True)
    (pipeline / "demo" / "storyline.md").write_text("ঝরনা।", encoding="utf-8")

    brief_path = _printer_profile() / "pages" / "cover" / "cover-brief.json"
    brief_path.parent.mkdir(parents=True)
    brief_path.write_text(
        json.dumps({"thesis": "STALE WORDING", "front": {"sky": "#a5302e"}}),
        encoding="utf-8",
    )

    print_profile.build("demo")

    brief = json.loads(brief_path.read_text(encoding="utf-8"))
    assert brief["thesis"] != "STALE WORDING", "the stale thesis survived"
    assert "ঝরনা" in brief["thesis"]
    # ...but a hand-set palette is preserved.
    assert brief["front"]["sky"] == "#a5302e"


def test_pages_are_normalized_to_decomposed_bengali(sandbox, monkeypatch):
    published, _ = sandbox
    version = _make_version(published, "demo", "version1", [("1", "ড়াঢ়য়", ["a"])])

    print_profile.build("demo")

    text = ((_printer_profile() / "pages" / "index" / "index.md")).read_text(encoding="utf-8")
    assert not any(ch in text for ch in "\u09dc\u09dd\u09df")
