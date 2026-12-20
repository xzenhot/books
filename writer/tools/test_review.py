from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import quality  # noqa: E402
import review  # noqa: E402


def _chapter(tmp_path: Path, planned: tuple[int, ...]) -> tuple[Path, Path]:
    chapter_dir = tmp_path / "chapters" / "1"
    chapter_dir.mkdir(parents=True)
    (chapter_dir / "chapter.md").write_text("Chapter draft", encoding="utf-8")
    (chapter_dir / "chapter.json").write_text(
        json.dumps({
            "segments": [
                {"segment_index": index, "segment_title": f"Part {index}"}
                for index in planned
            ],
        }),
        encoding="utf-8",
    )
    return chapter_dir, chapter_dir / "chapter.md"


def _write_publish_segment(chapter_dir: Path, index: int, text: str) -> None:
    segment = chapter_dir / "segments" / str(index) / "latest" / "segment.md"
    segment.parent.mkdir(parents=True, exist_ok=True)
    segment.write_text(text, encoding="utf-8")


def test_editor_segment_sync_does_not_archive_identical_review(
    tmp_path: Path,
) -> None:
    chapter_dir = tmp_path / "chapters" / "1"
    editor = chapter_dir / "segments" / "1" / "editor" / "segment.md"
    latest = chapter_dir / "segments" / "1" / "latest" / "segment.md"
    editor.parent.mkdir(parents=True)
    latest.parent.mkdir(parents=True)
    editor.write_text("Same reviewed poem\n", encoding="utf-8")
    latest.write_text("Stale latest poem\n", encoding="utf-8")

    written = review._write_editor_segment(chapter_dir, 1, "Same reviewed poem")

    assert written == editor
    assert editor.read_text(encoding="utf-8") == "Same reviewed poem\n"
    assert latest.read_text(encoding="utf-8") == "Same reviewed poem\n"
    assert not (chapter_dir / "segments" / "1" / "version").exists()


def test_review_does_not_pass_segmented_chapter_with_no_publish_poems(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch,
) -> None:
    chapter_dir, chapter_md = _chapter(tmp_path, (1, 2))
    monkeypatch.setattr(
        review,
        "audit_chapter",
        lambda *_args: pytest.fail("must not audit chapter.md as a fallback"),
    )

    result, segmented = review.audit_chapter_for_review(
        {}, chapter_dir, chapter_md, "2026-01-01T00:00:00Z"
    )

    assert segmented
    assert result["status"] == "incomplete"
    assert result["notes"] == [
        "Review incomplete: missing or empty publish-stage segment(s): 1, 2."
    ]


def test_review_marks_partial_publish_stage_incomplete(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch,
) -> None:
    chapter_dir, chapter_md = _chapter(tmp_path, (1, 2))
    _write_publish_segment(chapter_dir, 1, "First poem")
    monkeypatch.setattr(
        review,
        "audit_chapter",
        lambda *_args: {
            "status": "passed",
            "sha256": "draft",
            "reviewer": "quality-agent",
            "reviewed_at": "2026-01-01T00:00:00Z",
            "notes": [],
        },
    )

    result, _ = review.audit_chapter_for_review(
        {}, chapter_dir, chapter_md, "2026-01-01T00:00:00Z"
    )

    assert result["status"] == "incomplete"
    assert result["notes"] == [
        "Review incomplete: missing or empty publish-stage segment(s): 2."
    ]


def test_review_passes_only_when_all_planned_publish_segments_exist(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch,
) -> None:
    chapter_dir, chapter_md = _chapter(tmp_path, (1, 2))
    _write_publish_segment(chapter_dir, 1, "First poem")
    _write_publish_segment(chapter_dir, 2, "Second poem")
    monkeypatch.setattr(
        review,
        "audit_chapter",
        lambda *_args: {
            "status": "passed",
            "sha256": "draft",
            "reviewer": "quality-agent",
            "reviewed_at": "2026-01-01T00:00:00Z",
            "notes": [],
        },
    )

    result, segmented = review.audit_chapter_for_review(
        {}, chapter_dir, chapter_md, "2026-01-01T00:00:00Z"
    )

    assert segmented
    assert result["status"] == "passed"
    assert result["sha256"] == quality.digest(
        b"# Part 1\n\nFirst poem\n\n# Part 2\n\nSecond poem\n"
    )


def test_publish_completeness_checks_planned_indices_not_just_count(
    tmp_path: Path,
) -> None:
    chapter_dir, _ = _chapter(tmp_path, (1, 2))
    _write_publish_segment(chapter_dir, 1, "First poem")
    _write_publish_segment(chapter_dir, 3, "Unexpected poem")

    assert quality.missing_publish_segments(chapter_dir) == [2]
    assert not quality.publish_stage_is_complete(chapter_dir)
