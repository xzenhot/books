from __future__ import annotations

import json
import sys
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent))

import book  # noqa: E402


class _FakeWriter:
    def __init__(self, chapters_root: Path) -> None:
        self.chapters_root = chapters_root

    def resolve_chapters_root(self, bookname: str) -> Path:
        return self.chapters_root

    def parse_chapter_input(self, target: str, chapters_root: Path) -> list[int]:
        return [1]


class _FakeWorkplan:
    def __init__(self) -> None:
        self.calls: list[tuple[str, str]] = []

    def sync_outputs(self, bookname: str, updated_by: str) -> tuple[bool, bool]:
        self.calls.append((bookname, updated_by))
        return False, False


def _sandbox(tmp_path: Path) -> tuple[Path, Path]:
    pipeline = tmp_path / "pipeline"
    chapter_dir = pipeline / "chapters" / "1"
    segment_dir = chapter_dir / "segments" / "1"
    segment_dir.mkdir(parents=True)
    (chapter_dir / "history").mkdir()
    (chapter_dir / "history" / "write.md").write_text("old", encoding="utf-8")
    (chapter_dir / "chapter.md").write_text("draft", encoding="utf-8")
    (chapter_dir / "context.md").write_text("context", encoding="utf-8")
    for stage in ("writer", "editor", "translator", "latest", "version"):
        folder = segment_dir / stage
        folder.mkdir()
        (folder / "segment.md").write_text("output", encoding="utf-8")

    (pipeline / "book.json").write_text(json.dumps({
        "chapters": [{
            "chapter_index": 1,
            "name": "1",
            "chapter_title": "One",
            "chapter_summary": "Summary",
            "segment_count": 1,
            "segments": [{
                "segment_index": 1,
                "name": "1",
                "segment_title": "One",
                "segment_summary": "Segment",
                "word_target": 220,
            }],
        }]
    }, ensure_ascii=False), encoding="utf-8")
    (chapter_dir / "chapter.json").write_text(json.dumps({
        "chapter_index": 1,
        "name": "1",
        "chapter_title": "One",
        "chapter_summary": "Summary",
        "segment_count": 1,
        "segments": [{"segment_title": "One"}],
        "creative_enrichment": {"variety_note": "Keep this"},
        "enrich": {"status": "enriched"},
        "draft": {"sha256": "old"},
        "quality_review": {"status": "passed", "sha256": "old"},
        "state": "completed",
    }, ensure_ascii=False), encoding="utf-8")
    (segment_dir / "segment.json").write_text(json.dumps({
        "level": "segment",
        "state": "completed",
        "segment_index": 1,
        "segment_enrichment": {"status": "enriched", "angle": "Keep this"},
    }), encoding="utf-8")
    return pipeline, chapter_dir


def _make_progress(pipeline: Path, published_version: int = 4) -> None:
    (pipeline / "progress.json").write_text(json.dumps({
        "total_chapters": 2,
        "published_version": published_version,
        "published_at": "2026-12-13T07:22:36+00:00",
        "chapters": [
            {
                "chapter_number": 1,
                "topic": "One",
                "status": "published",
                "written": True,
                "validated": True,
                "published": True,
                "published_sha256": "abc",
                "published_version": published_version,
            },
            {
                "chapter_number": 2,
                "topic": "Two",
                "status": "validated",
                "written": True,
                "validated": True,
                "published": False,
                "published_sha256": "def",
                "published_version": published_version,
            },
        ],
        "written_chapters": 2,
        "completed_chapters": 2,
        "published": False,
    }), encoding="utf-8")


def test_cleanup_resets_cleaned_chapter_progress_to_new(tmp_path, monkeypatch):
    pipeline, chapter_dir = _sandbox(tmp_path)
    _make_progress(pipeline)
    fake_writer = _FakeWriter(pipeline / "chapters")
    fake_workplan = _FakeWorkplan()
    monkeypatch.setattr(
        book,
        "_load_module",
        lambda name, filename: fake_writer if name == "writer_write_engine" else fake_workplan,
    )

    book.cleanup_workflow("sitabani", "all", cleanup_enrich=False)

    progress = json.loads((pipeline / "progress.json").read_text(encoding="utf-8"))
    cleaned = next(r for r in progress["chapters"] if r["chapter_number"] == 1)
    untouched = next(r for r in progress["chapters"] if r["chapter_number"] == 2)
    assert cleaned["status"] == "new"
    assert cleaned["written"] is False
    assert cleaned["validated"] is False
    assert cleaned["published"] is False
    assert cleaned["published_sha256"] is None
    assert cleaned["published_version"] == 0
    # Out-of-scope chapter is untouched.
    assert untouched["status"] == "validated"
    # Book-level marker is reset because a chapter was cleaned.
    assert progress["published_version"] == 0
    assert "published_at" not in progress
    assert progress["updated_by"] == "cleanup"


def test_cleanup_parser_accepts_enrich_switch():
    parser = book.build_parser()
    args = parser.parse_args(["cleanup", "sitabani", "all", "--enrich"])
    assert args.enrich is True


def test_cleanup_preserves_enrichment_by_default(tmp_path, monkeypatch):
    pipeline, chapter_dir = _sandbox(tmp_path)
    segment_dir = chapter_dir / "segments" / "1"
    fake_writer = _FakeWriter(pipeline / "chapters")
    fake_workplan = _FakeWorkplan()
    monkeypatch.setattr(
        book,
        "_load_module",
        lambda name, filename: fake_writer if name == "writer_write_engine" else fake_workplan,
    )

    book.cleanup_workflow("sitabani", "all", cleanup_enrich=False)

    chapter = json.loads((chapter_dir / "chapter.json").read_text(encoding="utf-8"))
    segment = json.loads((segment_dir / "segment.json").read_text(encoding="utf-8"))
    assert chapter["state"] == "enriched"
    assert chapter["creative_enrichment"]["variety_note"] == "Keep this"
    assert chapter["enrich"]["status"] == "enriched"
    assert "draft" not in chapter
    assert "quality_review" not in chapter
    assert segment["state"] == "enriched"
    assert segment["segment_enrichment"]["angle"] == "Keep this"
    assert not (chapter_dir / "chapter.md").exists()
    assert not list((chapter_dir / "history").iterdir())
    assert not list((segment_dir / "writer").iterdir())


def test_cleanup_enrich_switch_removes_enrichment(tmp_path, monkeypatch):
    pipeline, chapter_dir = _sandbox(tmp_path)
    segment_dir = chapter_dir / "segments" / "1"
    fake_writer = _FakeWriter(pipeline / "chapters")
    fake_workplan = _FakeWorkplan()
    monkeypatch.setattr(
        book,
        "_load_module",
        lambda name, filename: fake_writer if name == "writer_write_engine" else fake_workplan,
    )

    book.cleanup_workflow("sitabani", "all", cleanup_enrich=True)

    chapter = json.loads((chapter_dir / "chapter.json").read_text(encoding="utf-8"))
    segment = json.loads((segment_dir / "segment.json").read_text(encoding="utf-8"))
    assert chapter["state"] == "scaffolded"
    assert "creative_enrichment" not in chapter
    assert "enrich" not in chapter
    assert segment["state"] == "pending"
    assert "segment_enrichment" not in segment
