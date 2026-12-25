from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import scaffold  # noqa: E402


def test_scaffold_seeds_blank_chapter_override_and_preserves_existing(tmp_path, monkeypatch):
    # ROOT is the book-data root (the repo root): it holds `workspaces/`, and the
    # engine — `.framework/`, `tools/` — is its `writer/` child.
    root = tmp_path / "workspace"
    bookname = "testbook"
    backlog = root / "workspaces" / "projects" / bookname / "backlog"
    backlog.mkdir(parents=True)
    chain = [
        "workshop", "research", "genre", "history", "spatality", "movement",
        "correctness", "override", "quality",
    ]
    plan = {
        "book_name": bookname,
        "form": "poetry",
        "style": "pijush",
        "chapter_count": 1,
        "filter_chain": chain,
        "chapters": [{
            "name": "1",
            "chapter_index": 1,
            "chapter_title": "Title",
            "chapter_summary": "Summary",
            "word_target": 100,
            "further_references": [],
            "segment_count": 1,
        }],
    }
    (backlog / "book.json").write_text(json.dumps(plan), encoding="utf-8")
    writer = root / "writer"
    for filter_name in chain:
        skill = writer / ".framework" / "editor" / "poetry" / "filters" / filter_name / "SKILL.md"
        skill.parent.mkdir(parents=True, exist_ok=True)
        skill.write_text("", encoding="utf-8")

    monkeypatch.setattr(scaffold, "ROOT", str(root))
    monkeypatch.setattr(scaffold, "sync_progress", lambda _pipeline: None)
    monkeypatch.setattr(scaffold, "write_for_pipeline", lambda *args, **kwargs: False)

    scaffold.scaffold(bookname)
    chapter_override = (
        root / "workspaces" / "projects" / bookname / "pipeline"
        / "chapters" / "1" / "override.md"
    )
    assert chapter_override.is_file()
    assert chapter_override.read_text(encoding="utf-8") == ""

    human_text = "Human-authored chapter override."
    chapter_override.write_text(human_text, encoding="utf-8")
    scaffold.scaffold(bookname)
    assert chapter_override.read_text(encoding="utf-8") == human_text
