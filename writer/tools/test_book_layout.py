from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import book  # noqa: E402

TEMPLATE = Path(__file__).resolve().parent.parent / ".framework" / "templates" / "backlog" / "v1" / "book.json"


def _template_keys() -> list[str]:
    return list(json.loads(TEMPLATE.read_text(encoding="utf-8-sig")))


@pytest.mark.skipif(not TEMPLATE.is_file(), reason="backlog template not present")
def test_make_book_json_carries_every_template_key():
    """A generated plan must have the template's key set — no missing properties.

    The template is the single source of truth for book-level properties, so a
    key added there (publisher, signature, source_terms, …) must reach every
    generated backlog book.json without a second edit.
    """
    chapters = book.make_chapters("sample", "poetry", [], 2)
    plan = book.make_book_json("sample", "poetry", "a gist", chapters, "2026-01-01T00:00:00Z")

    missing = [key for key in _template_keys() if key not in plan]
    assert missing == []


@pytest.mark.skipif(not TEMPLATE.is_file(), reason="backlog template not present")
def test_make_book_json_derives_its_own_values_before_inheriting():
    """Template inheritance must never overwrite a value layout derived itself."""
    chapters = book.make_chapters("sample", "poetry", [], 2)
    plan = book.make_book_json("sample", "poetry", "a gist", chapters, "2026-01-01T00:00:00Z")
    template = json.loads(TEMPLATE.read_text(encoding="utf-8-sig"))

    assert plan["book_name"] == "sample"
    assert plan["chapter_count"] == 2
    assert plan["form"] == "poetry"
    # The template's own book name must not leak into a generated plan.
    assert plan["book_name"] != template.get("book_name")


@pytest.mark.skipif(not TEMPLATE.is_file(), reason="backlog template not present")
def test_make_book_json_source_terms_are_the_chapter_titles():
    chapters = book.make_chapters("sample", "poetry", [], 3)
    plan = book.make_book_json("sample", "poetry", "a gist", chapters, "2026-01-01T00:00:00Z")

    assert plan["source_terms"] == [chapter["chapter_title"] for chapter in plan["chapters"]]


def test_make_book_json_stamps_the_audit_fields():
    chapters = book.make_chapters("sample", "poetry", [], 1)
    plan = book.make_book_json("sample", "poetry", "a gist", chapters, "2026-01-01T00:00:00Z")

    assert plan["updated_by"] == "layout"
    assert plan["updated_date"] == "2026-01-01T00:00:00Z"
    assert plan["updated_at"] == "2026-01-01T00:00:00Z"


@pytest.mark.skipif(not TEMPLATE.is_file(), reason="backlog template not present")
def test_generate_layout_falls_back_to_the_default_chapter_count(tmp_path, monkeypatch):
    """No explicit count and no existing plan must not crash; it defaults to 4.

    Regression: ``range(1, chapter_count + 1)`` raised TypeError when both sources
    of the count were absent.
    """
    monkeypatch.setattr(book, "_generate_chapter_one",
                        lambda epic, bookname, form, index, schema: book._placeholder_chapter(index, form))
    (tmp_path / "storyline.md").write_text("# Sample\n\nA story.\n", encoding="utf-8")

    book.generate_layout(tmp_path, "sample", form="poetry", chapter_count=None)

    plan = json.loads((tmp_path / "book.json").read_text(encoding="utf-8"))
    assert plan["chapter_count"] == book.DEFAULT_CHAPTER_COUNT
    assert len(plan["chapters"]) == book.DEFAULT_CHAPTER_COUNT
    assert [key for key in _template_keys() if key not in plan] == []
