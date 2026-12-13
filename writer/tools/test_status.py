from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import status  # noqa: E402


def _make_book(tmp_path: Path, monkeypatch) -> Path:
    pipeline = tmp_path / "pipeline"
    pipeline.mkdir(parents=True)
    (pipeline / "book.json").write_text(json.dumps({
        "book_long_title": "Demo Book",
        "form": "poetry",
        "language": "Bengali",
        "style": "pijush",
        "factory": "online",
        "chapter_count": 1,
        "filter_chain": ["workshop", "quality"],
        "chapters": [{
            "chapter_index": 1,
            "name": "1",
            "chapter_title": "One",
            "chapter_summary": "Summary",
            "segment_count": 1,
        }],
    }), encoding="utf-8")
    (pipeline / "progress.json").write_text(json.dumps({
        "published_version": 0,
        "chapters": [{
            "chapter_number": 1,
            "written": False,
            "validated": False,
            "published": False,
        }],
    }), encoding="utf-8")
    (pipeline / "filters" / "filters.json").parent.mkdir(parents=True)
    (pipeline / "filters" / "filters.json").write_text(json.dumps({
        "filters": [
            {"name": "workshop", "autorun": True},
            {"name": "quality", "autorun": False},
        ],
    }), encoding="utf-8")
    chapter_dir = pipeline / "chapters" / "1"
    chapter_dir.mkdir(parents=True)
    (chapter_dir / "chapter.json").write_text(json.dumps({
        "chapter_index": 1,
        "name": "1",
        "chapter_title": "One",
        "state": "scaffolded",
    }), encoding="utf-8")
    monkeypatch.setattr(status, "REPO_ROOT", tmp_path)
    monkeypatch.setattr(status, "_pipeline", lambda bookname: tmp_path / "pipeline")
    monkeypatch.setattr(status, "_published_root", lambda bookname: tmp_path / "published")
    return pipeline


def test_status_reports_book(capsys, tmp_path, monkeypatch):
    _make_book(tmp_path, monkeypatch)
    assert status.report("demo") == 0
    out = capsys.readouterr().out
    assert "Demo Book" in out
    assert "poetry" in out
    assert "workshop" in out
    assert "quality(off)" in out


def test_status_missing_book_returns_error(capsys, tmp_path, monkeypatch):
    monkeypatch.setattr(status, "REPO_ROOT", tmp_path)
    monkeypatch.setattr(status, "_pipeline", lambda bookname: tmp_path / "pipeline")
    assert status.report("missing") == 1
    err = capsys.readouterr().err
    assert "no book plan" in err
