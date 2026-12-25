#!/usr/bin/env python3
"""status.py — report a complete, read-only status of a book pipeline.

Implements the `/book status <bookname>` command: a single, human-readable
snapshot of the book plan, its filter chain, its per-chapter write/validate/
publish readiness, its segment coverage, and its published versions.

    python writer/tools/status.py status <bookname>

Read-only: it never creates, edits, or deletes any file.

Exit code 0 on success; 1 when the pipeline is missing or unreadable.
"""

from __future__ import annotations

# Load the workspace .env and force UTF-8 output (see writer/tools/env.py).
import os as _os
import sys as _sys

_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from env import bootstrap as _env_bootstrap  # noqa: E402

_env_bootstrap()
from argorder import normalize as _normalize_arg_order  # noqa: E402

import json
import sys
from pathlib import Path

from quality import (  # noqa: E402
    assemble_publish_md,
    digest,
    missing_publish_segments,
    planned_segment_count,
    publish_stage_is_complete,
    read_book_plan,
    read_chapter_model,
)

REPO_ROOT = Path(__file__).resolve().parent.parent
BOOKS_ROOT = REPO_ROOT.parent


def _pipeline(bookname: str) -> Path:
    return BOOKS_ROOT / "workspaces" / "projects" / bookname / "pipeline"


def _published_root(bookname: str) -> Path:
    return BOOKS_ROOT / "workspaces" / "projects" / bookname / "published"


def _read_json(path: Path):
    if not path.is_file():
        return None
    try:
        return json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError):
        return None


def _chapter_model(chapter_dir: Path):
    for name in ("chapter.json", "model.json"):
        candidate = chapter_dir / name
        if candidate.is_file():
            return _read_json(candidate)
    return None


def _filters_status(pipeline: Path):
    registry = _read_json(pipeline / "filters" / "filters.json")
    if not registry:
        return None, []
    entries = registry.get("filters", [])
    names = [entry.get("name") for entry in entries if entry.get("name")]
    return entries, names


def report(bookname: str) -> int:
    pipeline = _pipeline(bookname)
    try:
        book = read_book_plan(pipeline)
    except FileNotFoundError:
        print(f"ERROR: no book plan found under {pipeline}", file=sys.stderr)
        return 1

    if not book:
        print(f"ERROR: no book plan found under {pipeline}", file=sys.stderr)
        return 1

    form = book.get("form", "poetry")
    language = book.get("language", "")
    style = book.get("style", "")
    chapter_count = book.get("chapter_count")
    chapters_plan = book.get("chapters", [])

    progress = _read_json(pipeline / "progress.json") or {}
    progress_rows = progress.get("chapters", [])

    # ---- Header -----------------------------------------------------------
    print("=" * 72)
    print(f"Book status — {bookname}")
    print("=" * 72)
    print(f"  title            : {book.get('book_long_title') or bookname}")
    print(f"  form             : {form}")
    print(f"  language         : {language or '(not declared)'}")
    print(f"  style            : {style or '(default by form)'}")
    print(f"  factory          : {book.get('factory') or 'online'}")
    print(f"  chapter_count    : {chapter_count}")
    print(f"  published_version: {progress.get('published_version', 0)}")
    published_at = progress.get("published_at")
    if published_at:
        print(f"  published_at     : {published_at}")

    # ---- Filter chain -----------------------------------------------------
    entries, names = _filters_status(pipeline)
    if entries is None:
        chain = book.get("filter_chain", [])
        if isinstance(chain, list) and chain and isinstance(chain[0], dict):
            chain = [entry.get("name") for entry in chain]
        print(f"  filter chain     : {' -> '.join(chain) if chain else '(none)'}")
    else:
        autorun = [f"{name}{'' if entry.get('autorun') else '(off)'}"
                   for entry, name in zip(entries, names)]
        print(f"  filter chain     : {' -> '.join(autorun)}")

    # ---- Per-chapter table ------------------------------------------------
    print()
    print("Chapters:")
    print("-" * 72)
    header = (
        f"{'#':>3}  {'title':<28} {'state':<10} {'written':>7} "
        f"{'valid':>5} {'publish':>7} {'segments':>8}"
    )
    print(header)
    print("-" * 72)

    chapters_dir = pipeline / "chapters"
    plan_by_name = {str(entry.get("name")): entry for entry in chapters_plan}

    if not chapters_dir.is_dir():
        print("  (no chapters directory)")
    else:
        names = sorted(
            (d.name for d in chapters_dir.iterdir() if d.is_dir() and d.name.isdecimal()),
            key=int,
        )
        for name in names:
            chapter_dir = chapters_dir / name
            model = _chapter_model(chapter_dir)
            title = (model or {}).get("chapter_title") or name
            state = (model or {}).get("state", "unknown")

            chapter_md = chapter_dir / "chapter.md"
            draft_bytes = chapter_md.read_bytes() if chapter_md.is_file() else b""
            draft_hash = digest(draft_bytes) if draft_bytes.strip() else None
            recorded_hash = (model or {}).get("draft", {}).get("sha256")
            written = bool(draft_bytes.strip()) and recorded_hash == draft_hash

            review = (model or {}).get("quality_review", {})
            segmented = planned_segment_count(chapter_dir) > 0
            if segmented:
                staged = assemble_publish_md(chapter_dir)
                if staged:
                    staged_hash = digest(staged.encode("utf-8"))
                    validated = (
                        review.get("status") == "passed"
                        and review.get("sha256") == staged_hash
                        and publish_stage_is_complete(chapter_dir)
                    )
                else:
                    validated = False
            else:
                validated = (
                    written
                    and review.get("status") == "passed"
                    and review.get("sha256") == draft_hash
                )

            published = False
            for row in progress_rows:
                if str(row.get("chapter_number")) == name:
                    published = bool(row.get("published"))
                    break

            if segmented:
                planned = planned_segment_count(chapter_dir)
                staged_count = planned - len(missing_publish_segments(chapter_dir))
                segment_str = f"{staged_count}/{planned}"
            else:
                segment_str = "-"

            print(
                f"{int(name):>3}  {title:<28} {state:<10} "
                f"{'yes' if written else 'no':>7} "
                f"{'yes' if validated else 'no':>5} "
                f"{'yes' if published else 'no':>7} "
                f"{segment_str:>8}"
            )

    # ---- Totals -----------------------------------------------------------
    print("-" * 72)
    rows = progress.get("chapters", [])
    written_total = sum(1 for r in rows if r.get("written"))
    validated_total = sum(1 for r in rows if r.get("validated"))
    published_total = sum(1 for r in rows if r.get("published"))
    print(f"  totals: written {written_total} / validated {validated_total} "
          f"/ published {published_total}")

    # ---- Published versions ----------------------------------------------
    published_root = _published_root(bookname)
    print()
    print("Published versions:")
    if not published_root.is_dir():
        print("  (none)")
    else:
        versions = sorted(
            (d.name for d in published_root.iterdir() if d.is_dir()),
            key=lambda v: (len(v), v),
        )
        if not versions:
            print("  (none)")
        else:
            for version in versions:
                book_md = published_root / version / "book.md"
                marker = "  (book.md present)" if book_md.is_file() else "  (no book.md)"
                print(f"  {version}{marker}")

    print()
    return 0


if __name__ == "__main__":
    _argv = _normalize_arg_order(sys.argv[1:], {"status"}, tool="status.py")
    if len(_argv) != 1 or _argv[0].startswith("-"):
        sys.exit("Usage: python writer/tools/status.py status <bookname>")
    try:
        sys.exit(report(_argv[0]))
    except FileNotFoundError as error:
        print(f"ERROR: {error}", file=sys.stderr)
        sys.exit(1)
