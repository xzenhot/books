from __future__ import annotations

import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import write  # noqa: E402


def _make_chapter(tmp_path: Path) -> tuple[Path, Path]:
    pipeline = tmp_path / "pipeline"
    chapter = pipeline / "chapters" / "1"
    chapter.mkdir(parents=True)
    model_file = chapter / "chapter.json"
    model_file.write_text("{}", encoding="utf-8")
    return model_file, chapter


def test_load_override_prefers_chapter_override_at_twenty_words(tmp_path):
    model_file, chapter = _make_chapter(tmp_path)
    chapter_override = " ".join(f"chapter{i}" for i in range(20))
    (chapter / "override.md").write_text(chapter_override, encoding="utf-8")
    (model_file.parents[2] / "override.md").write_text("book override", encoding="utf-8")

    assert write.load_override(model_file) == chapter_override


def test_load_override_falls_back_to_book_for_missing_or_short_chapter_file(tmp_path):
    model_file, chapter = _make_chapter(tmp_path)
    book_override = "Book-level instructions remain the fallback."
    (model_file.parents[2] / "override.md").write_text(book_override, encoding="utf-8")

    assert write.load_override(model_file) == book_override

    (chapter / "override.md").write_text("", encoding="utf-8")
    assert write.load_override(model_file) == book_override

    (chapter / "override.md").write_text(" ".join(f"word{i}" for i in range(19)), encoding="utf-8")
    assert write.load_override(model_file) == book_override


def test_load_override_ignores_default_book_placeholder(tmp_path):
    model_file, _ = _make_chapter(tmp_path)
    (model_file.parents[2] / "override.md").write_text(
        "No transform required.\n", encoding="utf-8"
    )

    assert write.load_override(model_file) == ""


def test_load_gist_requires_a_nonempty_pipeline_source(tmp_path):
    model_file, _ = _make_chapter(tmp_path)
    gist_file = model_file.parents[2] / "gist.md"

    with pytest.raises(FileNotFoundError, match="Required story guardrail"):
        write.load_gist(model_file)

    gist_file.write_text("   \n", encoding="utf-8")
    with pytest.raises(ValueError, match="Required story guardrail is empty"):
        write.load_gist(model_file)

    gist_file.write_text("The canonical story premise.", encoding="utf-8")
    assert write.load_gist(model_file) == "The canonical story premise."


def test_write_chapter_stops_before_drafting_without_gist(tmp_path):
    model_file, chapter = _make_chapter(tmp_path)

    with pytest.raises(FileNotFoundError, match="Required story guardrail"):
        write.write_chapter(model_file)

    assert not (chapter / "chapter.md").exists()


def test_gist_conflict_response_stops_instead_of_becoming_chapter_text():
    with pytest.raises(ValueError, match="Gist conflict in chapter 5, segment 2"):
        write.raise_on_gist_conflict(
            "GIST_CONFLICT: the requested plot contradicts the book premise.",
            5,
            2,
        )

    write.raise_on_gist_conflict("A compatible draft.", 5, 2)
