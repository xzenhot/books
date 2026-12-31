#!/usr/bin/env python3
"""book.py — Unified book workflow CLI for the writer agentic framework.

This tool manages the full book lifecycle from backlog creation through
pipeline scaffolding and chapter execution. It wraps Ollama for AI-assisted
layout generation and delegates enrichment, writing, and publishing to the
dedicated engine modules (enrich.py, write.py, publish.py).

USAGE
-----
    python writer/tools/book.py <verb> <bookname> [options...]

VERBS
-----
    init      Create backlog artifacts (gist.md, storyline.md, book.json) then
              generate book.json layout via Ollama.

              python writer/tools/book.py init <bookname> ["seed text"] [novel|poetry]

              python writer/tools/book.py init <bookname> idea   # rewrite the gist with AI

    build     Alias for init with an optional chapter count as the first
              positional argument after the verb.

              python writer/tools/book.py build <bookname> 20 novel

    layout    Regenerate book.json from an existing storyline.md via Ollama.
              Does not touch gist.md or storyline.md.

              python writer/tools/book.py layout <bookname> [novel|poetry]

    scaffold  Build the pipeline folder structure (workspaces/projects/<bookname>/pipeline/)
              from the backlog book.json. Requires init to have run first.

              python writer/tools/book.py scaffold <bookname> [count] [novel|poetry]

    enrich    Run the enrich engine (enrich.py) on selected chapters.

              python writer/tools/book.py enrich <bookname> [all|1|1-5|continue]

    write     Run the chapter writer (write.py) on selected chapters.

              python writer/tools/book.py write <bookname> [all|1|1-5|continue]

    publish   Promote pipeline segments to workspaces/projects/<bookname>/published/ via publish.py.

              python writer/tools/book.py publish <bookname>

    preview   Assemble the same output as publish, but skip the quality gate
              and review. Equivalent to publish --draft.

              python writer/tools/book.py preview <bookname>

    cleanup   Reset selected pipeline chapters back to their scaffolded
              baseline: delete chapter.md/context.md, clear history/ and
              segment output folders, and reinitialize chapter.json +
              segment.json. Preserve enrichment by default; --enrich also
              removes enrichment state and segment creative profiles.

              python writer/tools/book.py cleanup <bookname> [all|1|1-5|continue]

COMMON FLAGS
------------
    -t, --type  poetry|novel   Override book form (default: poetry)
    -r, --refresh              Overwrite existing gist.md when running init
    --gist "text"              Explicit seed text (alternative to positional arg)

EXAMPLES
--------
    # Create a Bengali poetry book from scratch
    python writer/tools/book.py init cosmos "মহাবিশ্বের অসীম রহস্য" poetry

    # Regenerate layout from an existing epic (large book, batched)
    python writer/tools/book.py layout cosmos 30 poetry

    # Scaffold novel pipeline then enrich all chapters
    python writer/tools/book.py scaffold mynovel 15 novel
    python writer/tools/book.py enrich mynovel all

    # Write chapters 1–5 then publish
    python writer/tools/book.py write mynovel 1-5
    python writer/tools/book.py publish mynovel
"""

from __future__ import annotations

# Load the workspace .env and force UTF-8 output (see writer/tools/env.py).
import os as _os, sys as _sys
_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from env import bootstrap as _env_bootstrap  # noqa: E402
_env_bootstrap()
import appconfig  # noqa: E402

import argparse
import copy
import importlib.util
import json
import re
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

from promptkit import PromptSet, framework_layout_dir, render
from pipeline_readme import write_for_pipeline
from quality import (audit_timestamp, read_json, stamp_markdown_file,
                     stamp_json, write_json)
from chatmodel import anychat

# Reconfigure stdio for UTF-8 so status arrows (e.g. U+2192) never crash on a
# Windows console whose default codec (cp1252/charmap) cannot encode them.
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")

# ---------------------------------------------------------------------------
# Repository paths
# ---------------------------------------------------------------------------

BASE_DIR = Path(__file__).resolve().parent          # writer/tools/
REPO_ROOT = BASE_DIR.parent                          # writer root (engine)
# The engine root (REPO_ROOT) holds .framework, templates, and the tools. The
# book data root is the configured workspace, resolved by appconfig and exported
# into the environment for every engine that book.py loads or spawns. Engine
# assets stay engine-relative; book data always asks appconfig.
BOOKS_ROOT = appconfig.workspace_root()
BACKLOG_V1_TEMPLATE = REPO_ROOT / ".framework" / "templates" / "backlog" / "v1"
BOOK_TEMPLATE = BACKLOG_V1_TEMPLATE / "book.json"
BOOK_MIN_TEMPLATE = BACKLOG_V1_TEMPLATE / "book.min.json"
BOOK_PROMPTS = PromptSet(framework_layout_dir(REPO_ROOT), "book")


def _template_model_provider() -> tuple[str, str]:
    """Read the LLM ``model`` and ``provider`` defaults from the backlog template.

    The template (``.framework/templates/backlog/v1/book.json``) is the single
    source of truth for these fields. They flow: template → backlog ``book.json``
    (via ``make_book_json`` / layout) → scaffold copies verbatim → pipeline
    ``book.json`` → consumed by enrich/write. Returns
    ``("gemma4:latest", "ollama")`` when the template is absent or lacks them.
    """
    model, provider = "gemma4:latest", "ollama"
    if BOOK_TEMPLATE.is_file():
        try:
            data = json.loads(BOOK_TEMPLATE.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            data = {}
        if isinstance(data.get("model"), str) and data["model"].strip():
            model = data["model"].strip()
        if isinstance(data.get("provider"), str) and data["provider"].strip():
            provider = data["provider"].strip()
    return model, provider


# Keys whose values describe THIS book and must always be derived by layout, never
# inherited from the template. Everything else the template declares is inherited.
DERIVED_BOOK_KEYS = frozenset({
    "book_name", "book_long_title", "generic", "era", "target_audience",
    "chapter_count", "form", "book_summary", "displayName", "displayChapter",
    "created_at", "updated_by", "updated_date", "updated_at", "user_name",
    "gist", "word_target", "register", "quality", "themes", "reference", "index",
    "sacred_vocabulary", "translation_guide", "all_characters", "filter_chain",
    "quality_chain", "chapters", "source_terms", "history", "epic_path",
})

# Derived keys that carry a neutral placeholder when layout cannot fill them, so the
# generated plan always has the same key set as the template. An empty list/string is
# a legitimate default; a missing key is not.
PLACEHOLDER_BOOK_KEYS = {
    "displayName": "",
    "displayChapter": "0",
    "register": "",
    "quality": "",
    "themes": [],
    "reference": "",
    "index": "",
    "sacred_vocabulary": [],
    "translation_guide": "",
}


def _template_book_defaults() -> dict[str, object]:
    """Read the template's book-level defaults, minus the per-book derived keys.

    The template (``.framework/templates/backlog/v1/book.json``) is the single
    source of truth for every book-level property that is *not* specific to one
    book: the published identity (``author``, ``publisher``, prices, ``isbn``,
    ``copyright`` …) plus engine settings (``model``, ``provider``, ``style``,
    ``signature``, ``language``, ``factory``). Layout must carry them into every
    generated ``book.json`` so two books never end up with different schemas.

    The keys in ``DERIVED_BOOK_KEYS`` are removed: layout derives them from the
    gist, the storyline, and the command arguments. Returns an empty dict when
    the template is absent or malformed.
    """
    if not BOOK_TEMPLATE.is_file():
        return {}
    try:
        data = json.loads(BOOK_TEMPLATE.read_text(encoding="utf-8-sig"))
    except (json.JSONDecodeError, OSError):
        return {}
    if not isinstance(data, dict):
        return {}
    return {k: v for k, v in data.items() if k not in DERIVED_BOOK_KEYS}


def _merge_template_defaults(plan: dict[str, object]) -> dict[str, object]:
    """Give *plan* every key the template declares, preserving layout's own values.

    Template values fill only keys the plan does not already define, so a derived
    value always wins over a template default. The plan keeps its key order and
    the template-only keys are appended in the template's order. Derived keys the
    plan left out are filled from ``PLACEHOLDER_BOOK_KEYS`` so the emitted plan is
    never missing a template key.
    """
    for key, value in _template_book_defaults().items():
        plan.setdefault(key, value)
    if BOOK_TEMPLATE.is_file():
        try:
            declared = json.loads(BOOK_TEMPLATE.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            declared = {}
        if isinstance(declared, dict):
            for key in declared:
                if key not in plan and key in PLACEHOLDER_BOOK_KEYS:
                    placeholder = PLACEHOLDER_BOOK_KEYS[key]
                    plan[key] = list(placeholder) if isinstance(placeholder, list) else placeholder
    return plan


def _template_source_terms(plan: dict[str, object]) -> list[str]:
    """The plan's chapter titles — the canonical ``source_terms`` for a book."""
    chapters = plan.get("chapters")
    if not isinstance(chapters, list):
        return []
    terms: list[str] = []
    for chapter in chapters:
        if not isinstance(chapter, dict):
            continue
        title = chapter.get("chapter_title") or chapter.get("name")
        if isinstance(title, str) and title.strip():
            terms.append(title.strip())
    return terms


def _template_filter_chain() -> list[str]:
    """Read the canonical ``filter_chain`` from the backlog template.

    The template (``.framework/templates/backlog/v1/book.json``) is the single
    source of truth for the ordered filter sequence. It is stored there as a
    list of ``{sl, filter, autorun, reference}`` objects; this helper normalizes
    it to the list of filter-name strings the pipeline consumes. Returns an
    empty list when the template is absent or lacks a valid chain.
    """
    if BOOK_TEMPLATE.is_file():
        try:
            data = json.loads(BOOK_TEMPLATE.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            data = {}
        chain = data.get("filter_chain")
        if isinstance(chain, list):
            names: list[str] = []
            for entry in chain:
                if isinstance(entry, str):
                    names.append(entry)
                elif isinstance(entry, dict) and entry.get("filter"):
                    names.append(str(entry["filter"]))
            return [name for name in names if name]
    return []

# ---------------------------------------------------------------------------
# LLM configuration and routing
#
# book.py is the orchestrator: it builds exactly one ChatContext per command,
# resets it at command start, and passes it to every engine module. The engines
# never build a URL, read provider env vars, or run a retry loop themselves --
# all of that lives in writer/tools/chatmodel/anychat.py.
# ---------------------------------------------------------------------------

OLLAMA_BATCH_SIZE = 10     # chapters per model call when count > 10
OLLAMA_TEMPERATURE = 0.2   # low temperature → consistent, structured output
OLLAMA_TOP_P = 0.9
OLLAMA_MAX_RETRIES = 3     # retries per chapter batch and completeness pass
SUMMARY_MIN_WORDS = 150    # minimum chapter_summary length in words (target 150–200)
GIST_MIN_WORDS = 400       # minimum gist.md seed length in words (canonical gist + expansion)

# The active command's LLM context. ``None`` until the command resolves a book.
_CHAT: "anychat.ChatContext | None" = None


def chat_context(bookname: str) -> "anychat.ChatContext":
    """Return this command's LLM context, building it on first use.

    Provider/model resolve from ``book.json`` first, then the environment, so a
    book that declares no model still gets a usable one. A provider other than
    ``ollama`` raises here instead of failing later with a confusing HTTP error.
    """
    global _CHAT
    if _CHAT is None:
        _CHAT = anychat.ChatContext.for_book(bookname)
    return _CHAT


def reset_chat_context() -> None:
    """Drop the command's LLM context (called at the start of every command)."""
    global _CHAT
    _CHAT = None

# ---------------------------------------------------------------------------
# Filter chains — canonical defaults per form
# ---------------------------------------------------------------------------

FILTER_CHAIN_NOVEL = [
    "workshop", "research", "seeds", "genre", "history", "spatality", "movement",
    "correctness", "override", "quality",
]
FILTER_CHAIN_POETRY = [
    "workshop", "research", "genre", "history", "spatality", "movement",
    "correctness", "override", "quality",
]

# Quality chains — canonical defaults per form (the qualities counterpart of the
# filter chain). See `.framework/what_i_need.md` Part 2 and
# `.framework/rules/style-signature-quality.md`. `theme` and `syntax` moved here
# from the filter chain; poetry assigns subject, genre, theme, syntax, and
# signature; novels assign genre, theme, syntax, and signature.
QUALITY_CHAIN_POETRY = ["subject", "genre", "theme", "syntax", "signature"]
QUALITY_CHAIN_NOVEL = ["genre", "theme", "syntax", "signature"]

# Default chapter count when neither the caller nor an existing plan declares one.
# This is the documented default (`.framework/workflows/backlog.md`): layout derives
# 4 chapters unless an explicit count overrides it.
DEFAULT_CHAPTER_COUNT = 4

# ---------------------------------------------------------------------------
# System prompt for layout generation
# ---------------------------------------------------------------------------

LAYOUT_SYSTEM_PROMPT = BOOK_PROMPTS.text("layout_system_prompt.md")

EPIC_SYSTEM_PROMPT = BOOK_PROMPTS.text("epic_system_prompt.md")

# Minimal chapter schema description sent in batch prompts
BATCH_CHAPTER_SCHEMA = BOOK_PROMPTS.text("batch_chapter_schema.json").strip()

# User-prompt templates (rendered with render(...) at call time)
_EPIC_USER_PROMPT = BOOK_PROMPTS.text("epic_user_prompt.md")
_CHAPTER_BATCH_PROMPT = BOOK_PROMPTS.text("chapter_batch_prompt.md")
_CHAPTER_ONE_PROMPT = BOOK_PROMPTS.text("chapter_one_prompt.md")
_LAYOUT_SINGLE_PROMPT = BOOK_PROMPTS.text("layout_single_prompt.md")
_GIST_IDEA_PROMPT = BOOK_PROMPTS.text("gist_idea_prompt.md")
_GIST_SEED_PROMPT = BOOK_PROMPTS.text("gist_seed_prompt.md")


# ---------------------------------------------------------------------------
# Input validation
# ---------------------------------------------------------------------------

def validate_bookname(bookname: str) -> str:
    """Reject booknames that would produce unsafe or ambiguous folder names.

    Raises ValueError if the name is blank, a relative path component,
    or contains any character that is illegal in a cross-platform filename.
    Returns the stripped name on success.
    """
    stripped = bookname.strip()
    illegal_chars = set('/\\:<">|?*')
    if not stripped or stripped in {".", ".."} or illegal_chars.intersection(stripped):
        raise ValueError(
            f"Invalid bookname {bookname!r}. "
            "Use a single safe folder name with no path separators or special characters."
        )
    return stripped


def resolve_form(candidates: list[str | None], fallback: str = "poetry") -> str:
    """Return the first 'novel' or 'poetry' value found in *candidates*, else *fallback*.

    Useful for resolving form from multiple positional argument slots without
    repeating the same next()-pattern throughout the dispatcher.
    """
    for value in candidates:
        if value in {"novel", "poetry"}:
            return value
    return fallback


def resolve_count(candidates: list[str | None]) -> int | None:
    """Return the first decimal-only string in *candidates* as an int, or None."""
    for value in candidates:
        if value and value.isdecimal():
            return int(value)
    return None


# ---------------------------------------------------------------------------
# Backlog content helpers
# ---------------------------------------------------------------------------

def read_seed(book_dir: Path) -> list[str]:
    """Read non-empty lines from seed.txt if it exists, else return empty list.

    seed.txt is an optional human-authored topic list — one topic per line.
    When present it seeds the chapter titles instead of generating them.
    """
    seed_file = book_dir / "seed.txt"
    if not seed_file.exists():
        return []
    return [
        line.strip()
        for line in seed_file.read_text(encoding="utf-8-sig").splitlines()
        if line.strip()
    ]


def read_materials(book_dir: Path) -> str:
    """Read the user's research materials from materials/ into one text block.

    Concatenates the text of every file under materials/ (recursively), each
    preceded by its relative path, so the storyline/layout prompt can ground
    itself in the user's sources. Returns an empty string when the folder is
    absent or empty.
    """
    materials_dir = book_dir / "materials"
    if not materials_dir.is_dir():
        return ""
    parts: list[str] = []
    for path in sorted(materials_dir.rglob("*")):
        if not path.is_file():
            continue
        try:
            text = path.read_text(encoding="utf-8-sig").strip()
        except (OSError, UnicodeDecodeError):
            continue
        if text:
            rel = path.relative_to(materials_dir).as_posix()
            parts.append(f"--- {rel} ---\n{text}")
    return "\n\n".join(parts)


def default_gist(bookname: str, form: str) -> str:
    """Generate a placeholder Bengali gist when the user has not provided one."""
    if form == "poetry":
        return (
            f"একটি আত্মঅনুসন্ধানী কবিতার সংকলন, যেখানে {bookname} "
            "মানুষের অভিজ্ঞতার রূপক হয়ে ওঠে।"
        )
    return (
        f"{bookname}কে কেন্দ্র করে মানুষের পরিবর্তন, সংঘাত ও অর্থের "
        "একটি সাহিত্যিক কাহিনি।"
    )


def _gist_word_count(text: str) -> int:
    """Count whitespace-separated words in a gist.md body.

    The seed is the author's declared world and the actual starting point of
    every downstream stage, so it must carry enough information to stand alone.
    """
    return len(text.split())


def _gist_too_short(text: str) -> bool:
    """True when a gist.md body falls below the minimum seed length."""
    return _gist_word_count(text) < GIST_MIN_WORDS


def _expand_gist_seed(seed: str, bookname: str = "") -> tuple[str, str, str] | None:
    """Expand a short seed into a dense, information-rich gist via Ollama.

    The gist is the actual starting point and seed for every later stage
    (storyline, layout, enrichment, writing), so a short seed is grown into a
    ``gist`` one-liner plus a concrete ``expansion`` of at least ``GIST_MIN_WORDS``
    combined words. Returns ``(gist, expansion, comment)`` on success, or ``None``
    when Ollama fails after every attempt (callers fall back to writing the seed
    verbatim).
    """
    prompt = render(_GIST_SEED_PROMPT, seed=seed)
    last_error: Exception | None = None
    for attempt in range(1, OLLAMA_MAX_RETRIES + 1):
        try:
            raw = _generate(prompt, system=IDEA_SYSTEM_PROMPT, bookname=bookname)
            data = extract_json(raw, expect_list=False)
            if not isinstance(data, dict):
                raise ValueError("gist seed response must be a JSON object.")
            gist = str(data.get("gist", "")).strip()
            expansion = str(data.get("expansion", "")).strip()
            comment = str(data.get("comment", "")).strip()
            if not gist or not expansion:
                raise ValueError("gist seed response is missing 'gist' or 'expansion'.")
            if _gist_word_count(f"{gist} {expansion}") < GIST_MIN_WORDS:
                raise ValueError(
                    f"gist seed too short "
                    f"({_gist_word_count(gist + ' ' + expansion)} words; "
                    f"need {GIST_MIN_WORDS})."
                )
            return gist, expansion, comment
        except (RuntimeError, ValueError) as exc:
            last_error = exc
            print(f"  [gist seed] attempt {attempt}/{OLLAMA_MAX_RETRIES} failed: {exc}")
    print(f"  warning: gist seed expansion failed after "
          f"{OLLAMA_MAX_RETRIES} attempts ({last_error}); using seed verbatim.")
    return None


def make_title(bookname: str, form: str) -> str:
    """Produce a Bengali book title from the book name and form."""
    suffix = "এর কবিতা" if form == "poetry" else "এর কাহিনি"
    return f"{bookname}: {suffix}"


def format_gist_md(bookname: str, form: str, gist: str, expansion: str = "",
                   comment: str = "") -> str:
    """Render gist.md in the canonical structure.

    Format:
        # <bookname> — <title>
        ## Canonical gist
        <gist>
        ## Expansion
        <expansion>
        ## Author Comment
        <comment>
    """
    title = make_title(bookname, form)
    lines = [f"# {bookname} — {title}", "", "## Canonical gist", "", gist]
    lines += ["", "## Expansion", ""]
    if expansion:
        lines.append(expansion)
    lines += ["", "## Author Comment", ""]
    if comment:
        lines.append(comment)
    return "\n".join(lines).rstrip() + "\n"


def make_chapters(
    bookname: str,
    form: str,
    seed: list[str],
    chapter_count: int | None = None,
) -> list[dict[str, object]]:
    """Build the chapters array for the backlog book plan.

    Topics come from seed.txt when available; remaining slots are filled with
    numbered placeholders.  *chapter_count* overrides both seed length and the
    default of 15.
    """
    count = chapter_count or len(seed) or 15
    topics = list(seed[:count])
    # Pad with numbered placeholders if seed is shorter than requested count
    topics.extend(
        f"{bookname} — পর্ব {i}"
        for i in range(len(topics) + 1, count + 1)
    )
    word_target = 500 if form == "poetry" else 4500
    chapters = [
        {
            "chapter_index": idx,
            "name": str(idx),
            "word_target": word_target,
            "chapter_title": topic,
            "chapter_summary": (
                f"{topic}কে কেন্দ্র করে {bookname}-এর মূল ভাবনা, মানবিক অভিজ্ঞতা "
                "এবং একটি খোলা প্রশ্ন অনুসরণ করা হবে।"
            ),
            "further_references": [],
        }
        for idx, topic in enumerate(topics, 1)
    ]
    if form == "poetry":
        for chapter in chapters:
            chapter["segment_count"] = 8
            chapter["segments"] = _placeholder_segments(chapter, 8, word_target)
    return chapters


def make_book_json(
    bookname: str,
    form: str,
    gist: str,
    chapters: list[dict[str, object]],
    now: str,
) -> dict[str, object]:
    """Assemble the full book.json dict from its component parts.

    This is the backlog book plan — the blueprint scaffold reads.
    Ollama may later replace it with a richer version via generate_layout().
    """
    model, provider = _template_model_provider()
    plan = {
        "book_name": bookname,
        "book_long_title": make_title(bookname, form),
        "generic": "আত্মঅনুসন্ধানী কবিতা" if form == "poetry" else "সাহিত্যিক কাহিনি",
        "era": "সমকালীন ও রূপক সময়",
        "language": "বাংলা",
        "target_audience": "বাংলা সাহিত্য ও মননশীল পাঠের পাঠক",
        "chapter_count": len(chapters),
        "form": form,
        "model": model,
        "provider": provider,
        "book_summary": gist,
        "created_at": now,
        "updated_by": "layout",
        "updated_date": now,
        "updated_at": now,
        "user_name": "pijush",
        "gist": gist,
        "chapters": chapters,
        "all_characters": [],
        "filter_chain": FILTER_CHAIN_POETRY if form == "poetry" else FILTER_CHAIN_NOVEL,
        "quality_chain": QUALITY_CHAIN_POETRY if form == "poetry" else QUALITY_CHAIN_NOVEL,
        "word_target": 500 if form == "poetry" else 4500,
        "source_terms": _template_source_terms({"chapters": chapters}),
    }
    # Inherit every remaining book-level property the template declares (published
    # identity, style, signature, language, factory …) so the generated plan is
    # schema-identical to the template.
    return _merge_template_defaults(plan)


def write_backlog_progress(book_dir: Path) -> Path:
    """Create the backlog ``progress.json`` from the template, customized to the plan.

    Copies the shape of ``.framework/templates/backlog/v1/progress.json`` and re-seeds it
    with the book's actual chapters (topic, category, pending status) so the backlog
    holds a ready-made progress plan. ``scaffold`` later copies this file verbatim into
    the pipeline as the initial progress state.

    Args:
        book_dir: Path to the backlog folder (must already contain ``book.json``).
    """
    template = REPO_ROOT / ".framework" / "templates" / "backlog" / "v1" / "progress.json"
    plan_file = book_dir / "book.json"
    plan = json.loads(plan_file.read_text(encoding="utf-8-sig"))
    chapters = plan.get("chapters", [])

    template_data: dict = {}
    if template.is_file():
        try:
            template_data = json.loads(template.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            template_data = {}

    factory = plan.get("factory") or template_data.get("factory") or "online"
    model = plan.get("model") or template_data.get("model") or "gemma4:latest"
    provider = plan.get("provider") or template_data.get("provider") or "ollama"
    progress = {
        "total_chapters": len(chapters),
        "completed_chapters": 0,
        "current_chapter": 1,
        "factory": factory,
        "model": model,
        "provider": provider,
        "book_name": plan.get("book_name") or template_data.get("book_name"),
        "form": plan.get("form") or template_data.get("form"),
        "chapters": [
            {
                "chapter_number": ch.get("chapter_index", i),
                "topic": ch.get("chapter_title") or ch.get("name") or f"Chapter {i}",
                "category": "",
                "status": "pending",
                "file_path": f"chapters/{ch.get('name', i)}/chapter.md",
                "completed_date": None,
            }
            for i, ch in enumerate(chapters, 1)
        ],
    }

    out = book_dir / "progress.json"
    out.write_text(json.dumps(progress, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return out


def ensure_backlog_bookseed(book_dir: Path) -> Path:
    """Stage the book's vocabulary seed in the backlog.

    Layout copies ``.framework/templates/backlog/v1/bookseed.md`` into
    ``workspaces/projects/<bookname>/backlog/bookseed.md`` so the book has its own
    editable vocabulary and phrase list. ``scaffold`` later copies it into the
    pipeline. An existing backlog copy is always preserved — it may be
    human-edited — so seeding is create-if-missing only.

    Args:
        book_dir: Path to the backlog folder for this book.
    """
    template = REPO_ROOT / ".framework" / "templates" / "backlog" / "v1" / "bookseed.md"
    staged = book_dir / "bookseed.md"
    if staged.exists():
        return staged
    if not template.is_file():
        print("  bookseed.md: template missing; skipped")
        return staged
    book_dir.mkdir(parents=True, exist_ok=True)
    shutil.copy2(template, staged)
    return staged


def make_epic(
    bookname: str,
    form: str,
    gist: str,
    chapters: list[dict[str, object]],
    now: str,
) -> str:
    """Render a Bengali storyline.md from the backlog plan.

    The epic is the narrative source of truth for the book.  This function
    produces the initial scaffold version; human editing or Ollama can
    enrich it later.
    """
    form_label = "কবিতা" if form == "poetry" else "উপন্যাস"
    lines = [
        f"# {make_title(bookname, form)}",
        "",
        f"- **Book name:** {bookname}",
        f"- **Storyline path:** workspaces/projects/{bookname}/backlog/storyline.md",
        f"- **Created:** {now}",
        f"- **Updated:** {now}",
        "- **Updated by:** book.py",
        f"- **Form:** {form}",
        "- **Language:** বাংলা",
        f"- **Genre:** {form_label}",
        "- **Era:** সমকালীন ও রূপক সময়",
        f"- **Chapter count:** {len(chapters)}",
        f"- **Gist:** {gist}",
        "",
        "## মূল ভাবনা",
        "",
        gist,
        "",
        (
            "এই বইয়ের প্রতিটি অধ্যায় মূল বীজের একটি আলাদা দিক অনুসরণ করবে। "
            "বিষয়, মানুষের অভিজ্ঞতা, রূপক এবং খোলা প্রশ্ন একসঙ্গে এগিয়ে যাবে; "
            "অধ্যায়ের সারাংশগুলি পরিকল্পনা, চূড়ান্ত লেখা নয়।"
        ),
        "",
        "## পর্বের বিন্যাস",
        "",
    ]
    for ch in chapters:
        lines += [
            f"### {ch['chapter_index']}. {ch['chapter_title']}",
            "",
            str(ch["chapter_summary"]),
            "",
        ]
    lines += [
        "## ভাষা ও কাব্যিক/আখ্যানিক অভিমুখ",
        "",
        (
            "ভাষা হবে প্রাঞ্জল বাংলা; রচনা তার নির্ধারিত form অনুসরণ করবে। "
            "বিষয়কে ব্যাখ্যা করার বদলে দৃশ্য, অনুভব, সংঘাত ও রূপকের মাধ্যমে প্রকাশ করা হবে।"
        ),
        "",
        "## আবেগের গন্তব্য",
        "",
        (
            "শেষে সব প্রশ্ন বন্ধ হবে না; মূল বীজের প্রতিধ্বনি রেখে "
            "পাঠককে পরবর্তী ভাবনার দিকে এগিয়ে দেওয়া হবে।"
        ),
        "",
    ]
    return "\n".join(lines)


def _epic_header(
    bookname: str,
    form: str,
    gist: str,
    chapters: list[dict[str, object]],
    now: str,
) -> str:
    """Build the deterministic metadata header for an storyline.md file.

    This block carries the fields the pipeline parses (form, chapter count,
    gist, language) and must precede any Ollama-enriched narrative body.
    """
    form_label = "কবিতা" if form == "poetry" else "উপন্যাস"
    return "\n".join([
        f"# {make_title(bookname, form)}",
        "",
        f"- **Book name:** {bookname}",
        f"- **Storyline path:** workspaces/projects/{bookname}/backlog/storyline.md",
        f"- **Created:** {now}",
        f"- **Updated:** {now}",
        "- **Updated by:** book.py",
        f"- **Form:** {form}",
        "- **Language:** বাংলা",
        f"- **Genre:** {form_label}",
        "- **Era:** সমকালীন ও রূপক সময়",
        f"- **Chapter count:** {len(chapters)}",
        f"- **Gist:** {gist}",
        "",
    ])


def build_epic_prompt(
    bookname: str,
    form: str,
    gist: str,
    chapters: list[dict[str, object]],
) -> str:
    """Assemble the Ollama prompt that expands a gist into a rich epic."""
    form_label = "কবিতা" if form == "poetry" else "উপন্যাস"
    chapter_plan = "\n".join(
        f"{ch['chapter_index']}. {ch['chapter_title']} — {ch['chapter_summary']}"
        for ch in chapters
    )
    return render(
        _EPIC_USER_PROMPT,
        bookname=bookname,
        form=form,
        form_label=form_label,
        gist=gist,
        chapter_count=len(chapters),
        chapter_plan=chapter_plan,
    )


def generate_epic(
    bookname: str,
    form: str,
    gist: str,
    chapters: list[dict[str, object]],
    now: str,
    materials: str = "",
) -> str:
    """Enrich the gist into a full storyline.md via Ollama, falling back to the scaffold.

    Calls Ollama with the epic prompt; on success, prepends the deterministic
    metadata header to the model's narrative body.  On any network/parse error
    it degrades gracefully to the deterministic make_epic() scaffold.

    *materials* is optional research-material text read from the book's
    materials/ folder; when non-empty it is appended to the prompt so the
    storyline stays grounded in the user's sources.
    """
    try:
        prompt = build_epic_prompt(bookname, form, gist, chapters)
        if materials:
            prompt += (
                "\n\nRESEARCH MATERIALS (ground the storyline in these; "
                "never contradict them):\n" + materials + "\n"
            )
        body = _generate(prompt, system=EPIC_SYSTEM_PROMPT, bookname=bookname)
        body = body.strip()
        if not body:
            raise ValueError("Ollama returned an empty epic.")
        return _epic_header(bookname, form, gist, chapters, now) + body + "\n"
    except (RuntimeError, ValueError) as exc:
        print(f"  warning: epic enrichment failed ({exc}); using scaffold epic.")
        return make_epic(bookname, form, gist, chapters, now)


# ---------------------------------------------------------------------------
# JSON parsing helpers
# ---------------------------------------------------------------------------

def _first_balanced_block(text: str, open_char: str, close_char: str) -> str:
    """Return the first balanced ``open_char ... close_char`` block in *text*.

    Scans character by character, tracking nesting depth (ignoring brackets
    inside JSON strings), so trailing prose, a second concatenated array, or a
    Markdown fence after the payload do not corrupt the slice. Returns an empty
    string when no balanced block is found.
    """
    start = text.find(open_char)
    if start < 0:
        return ""
    depth = 0
    in_string = False
    escape = False
    for i in range(start, len(text)):
        char = text[i]
        if in_string:
            if escape:
                escape = False
            elif char == "\\":
                escape = True
            elif char == '"':
                in_string = False
            continue
        if char == '"':
            in_string = True
        elif char == open_char:
            depth += 1
        elif char == close_char:
            depth -= 1
            if depth == 0:
                return text[start : i + 1]
    return ""


def extract_json(
    response: str,
    expect_list: bool = False,
) -> list[object] | dict[str, object]:
    """Parse a JSON value from a raw Ollama response string.

    Handles common Ollama output patterns:
    1. A bare JSON object or array.
    2. JSON wrapped in a Markdown code fence (```json ... ```).
    3. JSON followed by trailing prose/commentary, or two concatenated values.

    When *expect_list* is True the result must be a list; a dict with a
    'chapters' key is unwrapped automatically.  Raises ValueError when the
    result type does not match the expectation.
    """
    cleaned = response.strip().lstrip("\ufeff")

    # Strip Markdown fences if present
    if cleaned.startswith("```"):
        lines = cleaned.splitlines()
        # Remove opening fence line (e.g. ```json)
        lines = lines[1:] if lines and lines[0].startswith("```") else lines
        # Remove closing fence line
        if lines and lines[-1].strip() == "```":
            lines = lines[:-1]
        cleaned = "\n".join(lines).strip()

    # Attempt direct parse first
    try:
        data = json.loads(cleaned)
    except json.JSONDecodeError:
        # Fall back: extract the first balanced JSON block (tolerates trailing
        # prose and concatenated values), preferring the expected container.
        open_char, close_char = ("[", "]") if expect_list else ("{", "}")
        candidate = _first_balanced_block(cleaned, open_char, close_char)
        if not candidate:
            # The model may have returned the other container type; try it too.
            alt_open, alt_close = ("{", "}") if expect_list else ("[", "]")
            candidate = _first_balanced_block(cleaned, alt_open, alt_close)
        if not candidate:
            raise ValueError(
                f"Ollama response does not contain a JSON {'array' if expect_list else 'object'}.\n"
                f"Raw response (first 300 chars): {response[:300]}"
            )
        data = json.loads(candidate)

    # Type validation and unwrapping
    if expect_list:
        if isinstance(data, list):
            return data
        if isinstance(data, dict) and "chapters" in data:
            return data["chapters"]  # type: ignore[return-value]
        raise ValueError(
            "Expected a JSON array from Ollama (or a dict with 'chapters'), "
            f"got {type(data).__name__}."
        )

    if not isinstance(data, dict):
        raise ValueError(
            f"Expected a JSON object from Ollama, got {type(data).__name__}."
        )
    return data


def validate_layout(
    data: dict[str, object],
    bookname: str,
    form: str,
) -> dict[str, object]:
    """Validate an Ollama-generated book plan against the minimum runtime contract.

    Checks presence of required top-level fields, correct book_name and form,
    non-empty chapters array, chapter_count consistency, and per-chapter required
    keys.  Raises ValueError with a descriptive message on any violation.
    Returns *data* unchanged on success so callers can chain the call.
    """
    required_top = ("book_name", "book_long_title", "chapter_count", "form", "chapters", "filter_chain")
    missing = [key for key in required_top if key not in data]
    if missing:
        raise ValueError(f"Layout JSON is missing required fields: {', '.join(missing)}")

    if data["book_name"] != bookname:
        raise ValueError(
            f"Layout book_name is {data['book_name']!r} but expected {bookname!r}."
        )
    if data["form"] != form:
        raise ValueError(
            f"Layout form is {data['form']!r} but expected {form!r}."
        )

    chapters = data["chapters"]
    if not isinstance(chapters, list) or not chapters:
        raise ValueError("Layout 'chapters' must be a non-empty array.")
    if data["chapter_count"] != len(chapters):
        raise ValueError(
            f"Layout chapter_count ({data['chapter_count']}) does not match "
            f"chapters array length ({len(chapters)})."
        )

    if not isinstance(data["filter_chain"], list) or not data["filter_chain"]:
        raise ValueError("Layout 'filter_chain' must be a non-empty array.")

    required_chapter = ("chapter_index", "name", "chapter_title", "chapter_summary")
    for i, chapter in enumerate(chapters, 1):
        if not isinstance(chapter, dict):
            raise ValueError(f"Chapter {i} must be a JSON object, got {type(chapter).__name__}.")
        for key in required_chapter:
            if key not in chapter or not str(chapter[key]).strip():
                raise ValueError(f"Chapter {i} is missing or has an empty '{key}' field.")
        summary = str(chapter["chapter_summary"]).strip()
        if _summary_word_target(summary) < SUMMARY_MIN_WORDS:
            raise ValueError(
                f"Chapter {i} has an under-written chapter_summary "
                f"({_summary_word_target(summary)} words; expected 150–200)."
            )
        if form == "poetry" and (
            type(chapter.get("segment_count")) is not int
            or chapter["segment_count"] < 1
        ):
            raise ValueError(f"Poetry chapter {i} needs a positive segment_count.")
        if form == "poetry":
            _validate_chapter_segments(chapter, i)

    return data


def _validate_chapter_segments(chapter: dict[str, object], index: int) -> None:
    """Validate a poetry chapter's inline segment plan (layout-owned)."""
    segments = chapter.get("segments")
    segment_count = chapter.get("segment_count")
    if not segments:
        return
    if not isinstance(segments, list):
        raise ValueError(f"Poetry chapter {index} segments must be an array.")
    if type(segment_count) is not int or segment_count < 1:
        raise ValueError(f"Poetry chapter {index} needs a positive segment_count.")
    if len(segments) != segment_count:
        raise ValueError(
            f"Poetry chapter {index} segments must contain exactly {segment_count} records."
        )
    word_target = chapter.get("word_target")
    required = ("segment_index", "name", "word_target", "segment_title",
                "segment_summary", "further_references")
    for position, segment in enumerate(segments, 1):
        if not isinstance(segment, dict):
            raise ValueError(f"Poetry chapter {index} segments[{position}] must be an object.")
        missing = [key for key in required if key not in segment]
        if missing:
            raise ValueError(
                f"Poetry chapter {index} segments[{position}] missing: {', '.join(missing)}."
            )
        if segment["segment_index"] != position or segment["name"] != str(position):
            raise ValueError(
                f"Poetry chapter {index} segments[{position}] has invalid identity."
            )
        if type(segment["word_target"]) is not int or segment["word_target"] != word_target:
            raise ValueError(
                f"Poetry chapter {index} segments[{position}].word_target must equal "
                f"the chapter word_target ({word_target})."
            )
        for key in ("segment_title", "segment_summary"):
            if not isinstance(segment[key], str) or not segment[key].strip():
                raise ValueError(
                    f"Poetry chapter {index} segments[{position}].{key} must be non-empty."
                )
        if not isinstance(segment["further_references"], list):
            raise ValueError(
                f"Poetry chapter {index} segments[{position}].further_references must be a list."
            )


# ---------------------------------------------------------------------------
# Layout generation
# ---------------------------------------------------------------------------

def _generate(prompt: str, *, system: str = LAYOUT_SYSTEM_PROMPT,
              bookname: str = "") -> str:
    """Send one layout/gist prompt through the command's LLM context.

    Routing and transport live in ``chatmodel.anychat``; this helper only pins
    the layout call's sampling policy, which is cooler and narrower than the
    writer's.
    """
    context = chat_context(bookname) if bookname else _CHAT
    options = anychat.Options(
        model=context.model if context is not None else anychat.resolve_default_model(),
        temperature=OLLAMA_TEMPERATURE,
        top_p=OLLAMA_TOP_P,
        timeout=context.defaults.timeout if context is not None else anychat.resolve_timeout(),
        retries=0,
    )
    if context is not None:
        return context.generate(prompt, system=system, options=options)
    return anychat.generate(prompt, system=system, options=options)


def _summary_word_target(summary: object) -> int:
    """Count whitespace-separated words in a chapter_summary value."""
    return len(str(summary).split())


def _short_summary_indices(
    chapters_by_index: dict[int, dict[str, object]],
    chapter_count: int,
) -> list[int]:
    """Return indices whose chapter_summary is shorter than the richness floor."""
    short = []
    for i in range(1, chapter_count + 1):
        chapter = chapters_by_index.get(i)
        if chapter is not None and _summary_word_target(chapter.get("chapter_summary", "")) < SUMMARY_MIN_WORDS:
            short.append(i)
    return short


def _incomplete_chapters(
    chapters_by_index: dict[int, dict[str, object]],
    chapter_count: int,
) -> list[int]:
    """Return indices that are missing or have an under-written summary."""
    missing = [i for i in range(1, chapter_count + 1) if i not in chapters_by_index]
    short = _short_summary_indices(chapters_by_index, chapter_count)
    return sorted(set(missing) | set(short))


def _generate_chapter_batch(
    epic: str,
    indices: list[int],
    batch_num: int,
    total_batches: int,
) -> list[dict[str, object]]:
    """Generate one batch of chapters, retrying on failure.

    Returns the parsed chapter objects (one per requested index).  Raises
    RuntimeError if every attempt fails.
    """
    indices_str = ", ".join(str(i) for i in indices)
    prompt = render(
        _CHAPTER_BATCH_PROMPT,
        indices=indices_str,
        schema=BATCH_CHAPTER_SCHEMA,
        epic=epic,
    )
    last_error: Exception | None = None
    for attempt in range(1, OLLAMA_MAX_RETRIES + 1):
        try:
            generated = _generate(prompt, bookname=bookname)
            chapters = extract_json(generated, expect_list=True)
            chapters = [
                ch for ch in chapters
                if isinstance(ch, dict) and ch.get("chapter_index") is not None
            ]
            if not chapters:
                raise ValueError("Ollama returned an empty chapter batch.")
            return chapters  # type: ignore[return-value]
        except (RuntimeError, ValueError) as exc:
            last_error = exc
            print(f"  [batch {batch_num}] attempt {attempt}/{OLLAMA_MAX_RETRIES} failed: {exc}")
    raise RuntimeError(
        f"Chapter batch {batch_num} failed after {OLLAMA_MAX_RETRIES} attempts: {last_error}"
    )


def _min_chapter_schema() -> str:
    """Return the minimal single-chapter schema from book.min.json.

    ``.framework/templates/backlog/v1/book.min.json`` carries one truncated chapter
    entry; this is the smallest schema we send so the model stays on a tiny,
    parseable payload. Falls back to the inline ``BATCH_CHAPTER_SCHEMA`` when the
    file is absent or malformed.
    """
    if BOOK_MIN_TEMPLATE.is_file():
        try:
            data = json.loads(BOOK_MIN_TEMPLATE.read_text(encoding="utf-8-sig"))
            chapters = data.get("chapters")
            if isinstance(chapters, list) and chapters and isinstance(chapters[0], dict):
                return json.dumps(chapters[0], ensure_ascii=False, indent=2)
        except (json.JSONDecodeError, OSError):
            pass
    return BATCH_CHAPTER_SCHEMA


def _placeholder_chapter(index: int, form: str) -> dict[str, object]:
    """A deterministic chapter entry used when Ollama fails to produce one."""
    chapter = {
        "chapter_index": index,
        "name": str(index),
        "word_target": 500,
        "chapter_title": f"Chapter {index}",
        "chapter_summary": f"Chapter {index} — to be written from the storyline.",
        "further_references": [],
    }
    if form == "poetry":
        chapter["segment_count"] = 8
    return chapter


def _placeholder_segments(
    chapter: dict[str, object],
    count: int,
    word_target: int,
) -> list[dict[str, object]]:
    """Deterministic fallback segment plan when the model returns none.

    Layout now owns the poetry segment plan, so a chapter whose ``segments``
    are missing or the wrong length still gets a valid, ordered plan instead of
    failing the write.
    """
    title = str(chapter.get("chapter_title") or chapter.get("name") or "Chapter").strip()
    summary = str(chapter.get("chapter_summary") or "").strip()
    segments: list[dict[str, object]] = []
    for index in range(1, count + 1):
        segments.append({
            "segment_index": index,
            "name": str(index),
            "word_target": word_target,
            "segment_title": f"{title} — অংশ {index}",
            "segment_summary": summary or f"{title} এর {index} নম্বর অংশ।",
            "further_references": [],
        })
    return segments


def _normalize_chapter_segments(chapter: dict[str, object], word_target: int) -> None:
    """Ensure a poetry chapter carries a complete, ordered segment plan.

    When the model returns a wrong-length or malformed ``segments`` array,
    replace it with the deterministic placeholder plan so layout always emits
    a valid, complete plan.
    """
    segment_count = chapter.get("segment_count")
    if type(segment_count) is not int or segment_count < 1:
        segment_count = 8
        chapter["segment_count"] = segment_count
    segments = chapter.get("segments")
    if isinstance(segments, list) and len(segments) == segment_count:
        valid = True
        for position, segment in enumerate(segments, 1):
            if not isinstance(segment, dict) or segment.get("segment_index") != position:
                valid = False
                break
        if valid:
            return
    chapter["segments"] = _placeholder_segments(chapter, segment_count, word_target)


def _generate_chapter_one(
    epic: str,
    bookname: str,
    form: str,
    index: int,
    schema: str,
) -> dict[str, object]:
    """Generate exactly one chapter (smallest payload) via Ollama.

    Returns a single chapter dict. Raises RuntimeError if every attempt fails.
    """
    prompt = render(
        _CHAPTER_ONE_PROMPT,
        index=index,
        schema=schema,
        epic=epic,
    )
    last_error: Exception | None = None
    for attempt in range(1, OLLAMA_MAX_RETRIES + 1):
        try:
            generated = _generate(prompt, bookname=bookname)
            data = extract_json(generated)
            if isinstance(data, list):
                data = data[0] if data else {}
            if not isinstance(data, dict):
                raise ValueError("response was not a single chapter object")
            if data.get("chapter_index") is None:
                data["chapter_index"] = index
            return data
        except (RuntimeError, ValueError) as exc:
            last_error = exc
            print(f"  [chapter {index}] attempt {attempt}/{OLLAMA_MAX_RETRIES} failed: {exc}")
    raise RuntimeError(f"Chapter {index} failed after {OLLAMA_MAX_RETRIES} attempts: {last_error}")


def _generate_layout_batched(
    epic: str,
    bookname: str,
    form: str,
    chapter_count: int,
    template: str,
) -> dict[str, object]:
    """Generate a complete book plan by batching chapters and looping to completion.

    Pass 1 requests chapters in contiguous batches of OLLAMA_BATCH_SIZE.  Pass 2
    is a completeness loop that re-requests any missing or under-written chapters
    until every chapter is present with a rich (150–200 word) summary, or the
    retry budget is exhausted.

    Returns the assembled book plan dict (not yet written to disk).
    """
    chapters_by_index: dict[int, dict[str, object]] = {}
    total_batches = (chapter_count + OLLAMA_BATCH_SIZE - 1) // OLLAMA_BATCH_SIZE

    # Pass 1 — contiguous batches of OLLAMA_BATCH_SIZE.
    for batch_num, batch_start in enumerate(range(0, chapter_count, OLLAMA_BATCH_SIZE), 1):
        batch_end = min(batch_start + OLLAMA_BATCH_SIZE, chapter_count)
        indices = list(range(batch_start + 1, batch_end + 1))
        print(f"  [{batch_num}/{total_batches}] Generating chapters {indices[0]}–{indices[-1]}…")
        for chapter in _generate_chapter_batch(epic, indices, batch_num, total_batches):
            chapters_by_index[int(chapter["chapter_index"])] = chapter
        print(f"  → {len(chapters_by_index)}/{chapter_count} chapters collected")

    # Pass 2 — completeness loop: fill missing and under-written chapters.
    # Re-request in chunks of OLLAMA_BATCH_SIZE so a single prompt never asks
    # for more than one batch of chapters (large one-shot requests make the
    # model emit malformed JSON).
    for attempt in range(1, OLLAMA_MAX_RETRIES + 1):
        needed = _incomplete_chapters(chapters_by_index, chapter_count)
        if not needed:
            break
        print(f"  completeness pass {attempt}: re-requesting chapters {needed}")
        for offset in range(0, len(needed), OLLAMA_BATCH_SIZE):
            chunk = needed[offset : offset + OLLAMA_BATCH_SIZE]
            for chapter in _generate_chapter_batch(epic, chunk, 0, 0):
                chapters_by_index[int(chapter["chapter_index"])] = chapter

    # Assemble in index order and normalize required fields.
    word_target = 500 if form == "poetry" else 4500
    chapters: list[dict[str, object]] = []
    for i in range(1, chapter_count + 1):
        chapter = chapters_by_index.get(i)
        if chapter is None:
            continue
        chapter.setdefault("name", str(i))
        chapter.setdefault("word_target", word_target)
        chapter.setdefault("further_references", [])
        if form == "poetry":
            chapter.setdefault("segment_count", 8)
            if type(chapter["segment_count"]) is not int or chapter["segment_count"] < 1:
                raise ValueError(f"Chapter {i} segment_count must be a positive integer.")
            _normalize_chapter_segments(chapter, word_target)
        chapters.append(chapter)

    now = datetime.now(timezone.utc).replace(microsecond=0).isoformat()
    return {
        "book_name": bookname,
        "book_long_title": make_title(bookname, form),
        "generic": "আত্মঅনুসন্ধানী কবিতা" if form == "poetry" else "সাহিত্যিক কাহিনি",
        "era": "সমকালীন ও রূপক সময়",
        "language": "বাংলা",
        "target_audience": "বাংলা সাহিত্য ও মননশীল পাঠের পাঠক",
        "chapter_count": chapter_count,
        "form": form,
        "book_summary": "Generated via batched layout — update from storyline.md",
        "created_at": now,
        "updated_at": now,
        "user_name": "pijush",
        "gist": "Generated via batched layout — update from storyline.md",
        "chapters": chapters,
        "all_characters": [],
        "filter_chain": FILTER_CHAIN_POETRY if form == "poetry" else FILTER_CHAIN_NOVEL,
        "quality_chain": QUALITY_CHAIN_POETRY if form == "poetry" else QUALITY_CHAIN_NOVEL,
        "word_target": word_target,
    }


def _generate_layout_single(
    epic: str,
    bookname: str,
    form: str,
    template: str,
) -> dict[str, object]:
    """Generate a complete book plan in one Ollama call, with retries.

    Suitable for books with up to OLLAMA_BATCH_SIZE chapters.
    Returns the validated book plan dict.
    """
    prompt = render(
        _LAYOUT_SINGLE_PROMPT,
        bookname=json.dumps(bookname, ensure_ascii=False),
        form=json.dumps(form),
        template=template,
        epic=epic,
    )
    last_error: Exception | None = None
    for attempt in range(1, OLLAMA_MAX_RETRIES + 1):
        try:
            generated = _generate(prompt, bookname=bookname)
            layout = extract_json(generated)
            if form == "poetry" and isinstance(layout, dict):
                word_target = layout.get("word_target")
                if type(word_target) is not int or word_target < 1:
                    word_target = 500
                for chapter in layout.get("chapters", []):
                    if isinstance(chapter, dict):
                        chapter.setdefault("segment_count", 8)
                        _normalize_chapter_segments(chapter, word_target)
            validate_layout(layout, bookname, form)  # type: ignore[arg-type]
            return layout  # type: ignore[return-value]
        except (RuntimeError, ValueError) as exc:
            last_error = exc
            print(f"  layout attempt {attempt}/{OLLAMA_MAX_RETRIES} failed: {exc}")
    raise RuntimeError(
        f"Layout generation failed after {OLLAMA_MAX_RETRIES} attempts: {last_error}"
    )


def generate_layout(
    book_dir: Path,
    bookname: str,
    form: str | None = None,
    chapter_count: int | None = None,
    materials: str = "",
    segment_count: int | None = None,
    language: str | None = None,
) -> None:
    """Generate (or regenerate) book.json from storyline.md using the local Ollama model.

    storyline.md is the source of truth: its chapter structure is expanded into the
    complete book.json plan.  When *chapter_count* exceeds OLLAMA_BATCH_SIZE the
    chapters are generated in batches of 10 with a completeness loop so the
    resulting book.json is always complete.  The plan is validated before it
    overwrites book.json, so a failed generation never clobbers an existing plan.

    *materials* is optional research-material text read from the book's
    materials/ folder; when non-empty it is appended to the prompt so the
    layout stays grounded in the user's sources.

    Args:
        book_dir:      Path to the backlog folder for this book.
        bookname:      Validated book name string.
        form:          'novel' or 'poetry'. Inferred from storyline.md if None.
        chapter_count: Target chapter count. If None, read from the existing book.json.
    """
    epic_file = book_dir / "storyline.md"
    legacy_epic_file = book_dir / "epic.md"
    if not epic_file.exists() and legacy_epic_file.exists():
        epic_file = legacy_epic_file
    if not epic_file.exists():
        raise FileNotFoundError(
            f"Epic not found: {epic_file}\n"
            "Create the backlog first with: python writer/tools/book.py init <bookname>"
        )
    if not BOOK_TEMPLATE.exists():
        raise FileNotFoundError(f"Book template not found: {BOOK_TEMPLATE}")

    epic = epic_file.read_text(encoding="utf-8")
    if materials:
        epic = (
            epic
            + "\n\nRESEARCH MATERIALS (ground the layout in these; never contradict them):\n"
            + materials
            + "\n"
        )
    template = BOOK_TEMPLATE.read_text(encoding="utf-8")

    # Infer form from epic content when not supplied explicitly
    if form is None:
        form = "novel" if ("উপন্যাস" in epic or "novel" in epic.lower()) else "poetry"

    # Resolve chapter_count: an explicit argument wins, else the existing plan's
    # declared count, else the documented default of 4 chapters.
    if chapter_count is None:
        plan_file = book_dir / "book.json"
        if plan_file.exists():
            try:
                chapter_count = json.loads(
                    plan_file.read_text(encoding="utf-8")
                ).get("chapter_count")
            except (json.JSONDecodeError, OSError):
                chapter_count = None
    if not isinstance(chapter_count, int) or chapter_count < 1:
        chapter_count = DEFAULT_CHAPTER_COUNT

    print(f"Generating layout via {chat_context(bookname).provider} "
          f"({chat_context(bookname).model}) — form: {form}, {chapter_count} "
          "chapters (one per request)")

    schema = _min_chapter_schema()
    chapters_by_index: dict[int, dict[str, object]] = {}
    for index in range(1, chapter_count + 1):
        try:
            chapter = _generate_chapter_one(epic, bookname, form, index, schema)
        except RuntimeError as exc:
            print(f"  [chapter {index}] generation failed ({exc}); using placeholder")
            chapter = _placeholder_chapter(index, form)
        chapters_by_index[index] = chapter
        title = chapter.get("chapter_title") or f"Chapter {index}"
        print(f"  → chapter {index}/{chapter_count}: {title}")

    word_target = 500 if form == "poetry" else 4500
    # An explicit --segment wins; otherwise keep whatever the plan already declares,
    # else the poetry default of 8.
    default_segments = segment_count if (segment_count and form == "poetry") else None
    chapters: list[dict[str, object]] = []
    for i in range(1, chapter_count + 1):
        chapter = chapters_by_index.get(i) or _placeholder_chapter(i, form)
        chapter.setdefault("name", str(i))
        chapter.setdefault("word_target", word_target)
        chapter.setdefault("further_references", [])
        if form == "poetry":
            if default_segments:
                chapter["segment_count"] = default_segments
                chapter.pop("segments", None)
            chapter.setdefault("segment_count", 8)
            if type(chapter["segment_count"]) is not int or chapter["segment_count"] < 1:
                raise ValueError(f"Chapter {i} segment_count must be a positive integer.")
            _normalize_chapter_segments(chapter, word_target)
        chapters.append(chapter)

    now = datetime.now(timezone.utc).replace(microsecond=0).isoformat()
    layout = {
        "book_name": bookname,
        "book_long_title": make_title(bookname, form),
        "generic": "আত্মঅনুসন্ধানী কবিতা" if form == "poetry" else "সাহিত্যিক কাহিনি",
        "era": "সমকালীন ও রূপক সময়",
        "language": language or "বাংলা",
        "target_audience": "বাংলা সাহিত্য ও মননশীল পাঠের পাঠক",
        "chapter_count": chapter_count,
        "form": form,
        "book_summary": "Generated via per-chapter layout — update from storyline.md",
        "created_at": now,
        "updated_by": "layout",
        "updated_date": now,
        "updated_at": now,
        "user_name": "pijush",
        "gist": "Generated via per-chapter layout — update from storyline.md",
        "chapters": chapters,
        "all_characters": [],
        "filter_chain": FILTER_CHAIN_POETRY if form == "poetry" else FILTER_CHAIN_NOVEL,
        "quality_chain": QUALITY_CHAIN_POETRY if form == "poetry" else QUALITY_CHAIN_NOVEL,
        "word_target": word_target,
        "source_terms": _template_source_terms({"chapters": chapters}),
    }

    # Propagate the LLM model/provider from the backlog template so every plan
    # pins its generation backend.
    model, provider = _template_model_provider()
    layout["model"] = model
    layout["provider"] = provider

    # Canonical filter_chain: poetry uses the poetry chain; novel copies the
    # authoritative template chain (which includes `seeds`).
    if form == "poetry":
        layout["filter_chain"] = FILTER_CHAIN_POETRY
    else:
        chain = _template_filter_chain()
        if chain:
            layout["filter_chain"] = chain

    # Inherit every remaining book-level property the template declares (published
    # identity, style, signature, language, factory …) so the generated plan is
    # schema-identical to the template. Derived values above always win.
    _merge_template_defaults(layout)

    out_file = book_dir / "book.json"
    out_file.write_text(
        json.dumps(layout, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    print(
        f"Layout written → {out_file}\n"
        f"  model: {_CHAT.model if _CHAT else anychat.resolve_default_model()} | "
        f"chapters: {layout['chapter_count']} | form: {layout['form']}"
    )


# ---------------------------------------------------------------------------
# Backlog creation
# ---------------------------------------------------------------------------

IDEA_SYSTEM_PROMPT = BOOK_PROMPTS.text("idea_system_prompt.md")


def rewrite_gist_idea(bookname: str) -> None:
    """Rewrite the book's gist with AI assistance (the `init idea` subcommand).

    Reads the existing gist.md one-liner (or the book name if gist.md is absent),
    asks Ollama for a stronger single-sentence premise plus a rich expansion, and
    writes both back to gist.md (total at least GIST_MIN_WORDS words). It does not
    touch storyline.md or book.json.
    """
    book_dir = appconfig.backlog_dir(validate_bookname(bookname))
    book_dir.mkdir(parents=True, exist_ok=True)
    gist_file = book_dir / "gist.md"

    # Resolve the form (for the title) from the existing book plan, else novel.
    form = "novel"
    plan_file = book_dir / "book.json"
    if plan_file.exists():
        try:
            plan_form = json.loads(plan_file.read_text(encoding="utf-8-sig")).get("form")
            if plan_form in {"novel", "poetry"}:
                form = plan_form
        except (json.JSONDecodeError, OSError):
            pass

    # Preserve any existing `## Author Comment` section before rewriting.
    author_comment = ""
    if gist_file.exists():
        text = gist_file.read_text(encoding="utf-8-sig")
        marker = "## Author Comment"
        idx = text.find(marker)
        if idx != -1:
            author_comment = text[idx:].replace("## Author Comment", "").strip() + "\n"

    # Seed source: existing gist.md one-liner, else the book name.
    if gist_file.exists():
        lines = [
            line.strip()
            for line in gist_file.read_text(encoding="utf-8-sig").splitlines()
            if line.strip() and not line.strip().startswith("##")
        ]
        seed = lines[0] if lines else bookname
    else:
        seed = bookname

    prompt = render(_GIST_IDEA_PROMPT, seed=seed)

    try:
        raw = _generate(prompt, system=IDEA_SYSTEM_PROMPT, bookname=bookname)
        data = extract_json(raw, expect_list=False)
        if not isinstance(data, dict):
            raise ValueError("Idea response must be a JSON object.")
        gist = str(data.get("gist", "")).strip()
        expansion = str(data.get("expansion", "")).strip()
        if not gist:
            raise ValueError("Idea response is missing a non-empty 'gist'.")
        if _gist_word_count(f"{gist} {expansion}") < GIST_MIN_WORDS:
            raise ValueError(
                f"rewritten gist too short "
                f"({_gist_word_count(gist + ' ' + expansion)} words; "
                f"need {GIST_MIN_WORDS})."
            )
    except (RuntimeError, ValueError) as exc:
        print(f"  warning: idea rewrite failed ({exc}); gist unchanged.")
        return

    body = format_gist_md(bookname, form, gist, expansion=expansion,
                          comment=author_comment.strip())
    gist_file.write_text(body, encoding="utf-8")

    print(f"Gist rewritten → {gist_file}")
    print(f"  gist: {gist}")
    print(f"  expansion: {expansion or '(none)'}")
    print("  Note: storyline.md and book.json are unchanged; re-run init to re-derive them.")


def create_gist(bookname: str, gist: str | None, form: str, refresh: bool) -> None:
    """Create or edit only gist.md for a book (the `init` command, no refresh).

    This is the gist-only boundary: it writes gist.md and nothing else. It never
    creates or rewrites storyline.md or book.json — those are produced by the
    `layout` command (or by `init` with the `refresh` flag).

    Args:
        bookname: Validated book name.
        gist:     Optional seed text supplied by the user.
        form:     'novel' or 'poetry' (used only to build a default gist when absent).
        refresh:  When True, overwrites an existing gist.md.
    """
    book_dir = appconfig.backlog_dir(validate_bookname(bookname))
    book_dir.mkdir(parents=True, exist_ok=True)

    gist_file = book_dir / "gist.md"

    # Resolve the gist: user argument → existing gist.md → auto-generated default.
    resolved_gist = gist.strip() if gist and gist.strip() else None
    if resolved_gist is None and gist_file.exists():
        resolved_gist = gist_file.read_text(encoding="utf-8").strip() or None
    resolved_gist = resolved_gist or default_gist(bookname, form)

    # Preserve any existing `## Author Comment` section when overwriting.
    existing_comment = ""
    if gist_file.exists():
        text = gist_file.read_text(encoding="utf-8-sig")
        marker = "## Author Comment"
        idx = text.find(marker)
        if idx != -1:
            existing_comment = text[idx:].rstrip()

    if not gist_file.exists() or refresh:
        comment_body = existing_comment.replace("## Author Comment", "").strip()

        # Grow a short seed into a dense, ≥400-word seed via Ollama (the seed is
        # the actual starting point for every later stage). A gist that already
        # meets the floor is kept verbatim.
        expansion = ""
        if _gist_too_short(resolved_gist):
            grown = _expand_gist_seed(resolved_gist, bookname)
            if grown is not None:
                resolved_gist, expansion, _auto_comment = grown

        body = format_gist_md(bookname, form, resolved_gist,
                              expansion=expansion, comment=comment_body)
        gist_file.write_text(body, encoding="utf-8")

    print(f"Gist written → {gist_file}")
    print(f"  gist: {resolved_gist}")
    print("  Note: storyline.md and book.json are unchanged. "
          "Run `/book layout <bookname>` to derive them, "
          "or `/book init <bookname> ... refresh` to regenerate the full backlog.")


def create_backlog(
    bookname: str,
    gist: str | None,
    form: str,
    refresh: bool,
    chapter_count: int | None = None,
) -> None:
    """Create or refresh the full backlog (gist + storyline + book.json).

    This is the full-bootstrap path used by `init` with `refresh`. It writes:

        gist.md   — one-line seed (only written if missing or *refresh* is True)
        storyline.md   — full narrative foundation (always written)
        book.json — chapter layout plan (always written)
        materials/ — human-authored research materials folder (created empty)

    Args:
        bookname:      Validated book name.
        gist:          Optional seed text supplied by the user.
        form:          'novel' or 'poetry'.
        refresh:       When True, overwrites an existing gist.md.
        chapter_count: Optional explicit chapter count override.
    """
    book_dir = appconfig.backlog_dir(validate_bookname(bookname))
    book_dir.mkdir(parents=True, exist_ok=True)

    # Human-authored research materials folder — created empty, never overwritten.
    materials_dir = book_dir / "materials"
    materials_dir.mkdir(exist_ok=True)

    gist_file = book_dir / "gist.md"
    epic_file = book_dir / "storyline.md"
    legacy_epic_file = book_dir / "epic.md"
    if not epic_file.exists() and legacy_epic_file.exists():
        legacy_epic_file.replace(epic_file)
    book_file = book_dir / "book.json"

    seed = read_seed(book_dir)
    materials = read_materials(book_dir)

    # Resolve the gist: user argument → existing gist.md → auto-generated default
    resolved_gist = (gist.strip() if gist and gist.strip() else None)
    if resolved_gist is None and gist_file.exists():
        resolved_gist = gist_file.read_text(encoding="utf-8").strip() or None
    resolved_gist = resolved_gist or default_gist(bookname, form)

    # Grow a short seed into a dense, ≥400-word seed via Ollama (the seed is the
    # actual starting point for every later stage). A gist that already meets the
    # floor is kept verbatim.
    gist_expansion = ""
    if _gist_too_short(resolved_gist):
        grown = _expand_gist_seed(resolved_gist, bookname)
        if grown is not None:
            resolved_gist, gist_expansion, _auto_comment = grown

    now = datetime.now(timezone.utc).replace(microsecond=0).isoformat()

    # On refresh, preserve the existing plan (chapter count, chapters, and
    # book-level metadata) rather than regenerating placeholders. This matches
    # the documented refresh contract: "refresh preserves the chapter count and
    # the existing chapters array verbatim."
    existing_plan: dict[str, object] | None = None
    if refresh and book_file.exists():
        try:
            existing_plan = json.loads(book_file.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            existing_plan = None

    if existing_plan is not None:
        chapters = existing_plan.get("chapters", [])
        plan = dict(existing_plan)
        # Refresh only the premise-derived fields; keep identity and chapters.
        plan["gist"] = resolved_gist
        plan["book_summary"] = resolved_gist
        plan["updated_at"] = now
        plan["form"] = form
        plan["filter_chain"] = (
            FILTER_CHAIN_POETRY if form == "poetry" else FILTER_CHAIN_NOVEL
        )
        plan["quality_chain"] = (
            QUALITY_CHAIN_POETRY if form == "poetry" else QUALITY_CHAIN_NOVEL
        )
        if chapter_count is not None and chapter_count != len(chapters):
            chapters = make_chapters(bookname, form, seed, chapter_count)
            plan["chapters"] = chapters
            plan["chapter_count"] = len(chapters)
    else:
        chapters = make_chapters(bookname, form, seed, chapter_count)
        plan = make_book_json(bookname, form, resolved_gist, chapters, now)

    epic_text = generate_epic(bookname, form, resolved_gist, chapters, now, materials)

    # Write gist.md only if it doesn't exist or refresh is requested
    if not gist_file.exists() or refresh:
        gist_file.write_text(
            format_gist_md(bookname, form, resolved_gist,
                           expansion=gist_expansion),
            encoding="utf-8",
        )

    epic_file.write_text(epic_text, encoding="utf-8")
    book_file.write_text(
        json.dumps(plan, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    # Backlog progress.json — customized from the template, copied to the
    # pipeline at scaffold time.
    progress_file = write_backlog_progress(book_dir)

    # Book vocabulary seed — staged here so the human can edit it before
    # scaffold copies it into the pipeline.
    bookseed_file = ensure_backlog_bookseed(book_dir)

    print(f"Backlog created → {book_dir}")
    print(f"  gist.md  : {gist_file}")
    print(f"  storyline.md  : {epic_file}")
    print(f"  book.json: {book_file}")
    print(f"  progress.json: {progress_file}")
    print(f"  bookseed.md: {bookseed_file}")
    print(f"  materials/ : {materials_dir}")
    print(f"  form: {form} | chapters: {len(chapters)} | refreshed: {refresh}")


def run_layout(
    book_dir: Path,
    bookname: str,
    form: str,
    chapter_count: int | None,
    gist: str | None,
    segment_count: int | None = None,
    language: str | None = None,
) -> None:
    """Run the `layout` command: rewrite storyline.md from gist.md + materials,
    then derive book.json (the layout).

    This is the layout boundary:

    1. storyline.md is (re)written from the gist in gist.md, grounded in any
       research materials under materials/.
    2. book.json is then derived from that storyline.md; an explicit chapter
       count and form control the resulting plan.

    Args:
        book_dir:      Path to the backlog folder for this book.
        bookname:      Validated book name string.
        form:          'novel' or 'poetry'.
        chapter_count: Optional explicit chapter count; None defers to book.json.
        gist:          Optional seed text supplied by the user.
    """
    gist_file = book_dir / "gist.md"

    # Resolve the gist from gist.md (user-supplied gist overrides it).
    resolved_gist = gist.strip() if gist and gist.strip() else None
    if resolved_gist is None and gist_file.exists():
        resolved_gist = gist_file.read_text(encoding="utf-8").strip() or None
    resolved_gist = resolved_gist or default_gist(bookname, form)

    materials = read_materials(book_dir)

    # 1. Rewrite storyline.md from the gist (+ materials).
    seed = read_seed(book_dir)
    chapters = make_chapters(bookname, form, seed, chapter_count)
    now = datetime.now(timezone.utc).replace(microsecond=0).isoformat()
    epic_text = generate_epic(bookname, form, resolved_gist, chapters, now, materials)
    (book_dir / "storyline.md").write_text(epic_text, encoding="utf-8")

    # 2. Derive book.json (the layout) from the (possibly refreshed) storyline.md.
    generate_layout(book_dir, bookname, form, chapter_count, materials,
                    segment_count=segment_count, language=language)

    # 3. Create the backlog progress.json from the template, customized to the plan.
    progress_file = write_backlog_progress(book_dir)

    # 4. Stage the book's vocabulary seed so the human can edit it before
    # scaffold copies it into the pipeline.
    bookseed_file = ensure_backlog_bookseed(book_dir)

    print(f"Layout complete → {book_dir}")
    print(f"  storyline.md  : {book_dir / 'storyline.md'}")
    print(f"  book.json: {book_dir / 'book.json'}")
    print(f"  progress.json: {progress_file}")
    print(f"  bookseed.md: {bookseed_file}")
    print(f"  form: {form} | chapters: {chapter_count or '(from book.json)'}")


# ---------------------------------------------------------------------------
# Pipeline scaffold
# ---------------------------------------------------------------------------

def scaffold_novel(bookname: str, chapter_count: int, gist: str = "") -> None:
    """Build the workspaces/projects/<bookname>/pipeline/ folder tree for a novel.

    Reads the backlog book.json to get the chapter plan and filter chain,
    then creates all required pipeline folders and placeholder files.

    The pipeline structure created:
        book.json, characters.json, override.md, signature.md (when available),
        bookseed.md (when available)
        filters/filters.json (registry only — no per-filter folders)
        chapters/<name>/{model.json, chapter.md, override.md, history/}
        chapters/<name>/segments/1/{segment.json, writer/, editor/, latest/, translator/, version/}

    Raises FileNotFoundError if the backlog book.json is missing (run init first).
    Raises FileExistsError  if the pipeline already exists (avoid silent re-scaffold).
    Raises ValueError        if the book.json does not match the requested novel form.
    """
    book_dir = appconfig.backlog_dir(bookname)
    plan_file = book_dir / "book.json"
    if not plan_file.exists():
        raise FileNotFoundError(
            f"Backlog book plan not found: {plan_file}\n"
            "Run init first: python writer/tools/book.py init <bookname>"
        )

    plan = json.loads(plan_file.read_text(encoding="utf-8-sig"))
    if plan.get("book_name") != bookname:
        raise ValueError(
            f"book.json book_name is {plan.get('book_name')!r} but expected {bookname!r}."
        )
    if plan.get("form") != "novel":
        raise ValueError(
            "scaffold_novel requires form='novel' in book.json. "
            "For poetry use: python writer/tools/book.py scaffold <bookname> [count] poetry"
        )
    style = plan.get("style") or "dialogue"
    if (
        not isinstance(style, str)
        or not style.strip()
        or style in {".", ".."}
        or any(char in style for char in "/\\")
    ):
        raise ValueError("Book style must be a single style nickname")

    chapters = plan.get("chapters", [])
    # The chapter count is authoritative from book.json; ignore any supplied
    # count and scaffold exactly the chapters declared in the plan.
    chapter_count = len(chapters)

    pipeline = appconfig.pipeline_dir(bookname)
    if pipeline.exists():
        raise FileExistsError(
            f"Pipeline already exists: {pipeline}\n"
            "Delete it manually if you want to re-scaffold."
        )
    pipeline.mkdir(parents=True)
    stamp = audit_timestamp()

    # --- Clone the complete v1 template tree into the pipeline root. ---
    # The pipeline starts as a verbatim copy of the backlog v1 template
    # (book.json, book.min.json, gist.md, gist copy.md,
    # override.md, progress.json, storyline.md, and the layout/ form-tool
    # templates), then scaffold customizes it below. The layout/ folder it
    # clones holds the form tool templates (write-novel, write-poetry,
    # enrich-novel, enrich-poetry); the book's own chapter folders are created
    # afterwards in chapters/ alongside it.
    if BACKLOG_V1_TEMPLATE.is_dir():
        for child in BACKLOG_V1_TEMPLATE.iterdir():
            dest = pipeline / child.name
            if child.is_dir():
                shutil.copytree(child, dest)
            else:
                shutil.copy2(child, dest)

    # --- Copy the backlog source files (gist.md, storyline.md, progress.json, override.md) ---
    # The pipeline is a self-contained snapshot of the backlog at scaffold time.
    # Once the pipeline exists the backlog is never read again, so every source
    # file the downstream stages need must be copied here — including the
    # author's override.md which carries the mandated voice, craft rules and
    # sample poems. Writing a stub instead silently discards all of it.
    for src_name in ("gist.md", "storyline.md", "progress.json", "override.md"):
        src = book_dir / src_name
        if src.is_file():
            shutil.copy2(src, pipeline / src_name)

    # Scaffold never writes to the backlog. The selected style's signature and
    # the book's vocabulary seed are resolved from their framework sources and
    # copied straight into the pipeline snapshot.
    signature_source = REPO_ROOT / ".framework" / "editor" / "novel" / "styles" / style / "signature.md"
    signature_dest = pipeline / "signature.md"
    if signature_source.is_file():
        shutil.copy2(signature_source, signature_dest)
        stamp_markdown_file(signature_dest, "scaffold", stamp)
        print("Copied style signature into the pipeline")
    else:
        print(f"No style signature found for novel style '{style}'; continuing without one")

    bookseed_source = REPO_ROOT / ".framework" / "templates" / "backlog" / "v1" / "bookseed.md"
    bookseed_backlog = book_dir / "bookseed.md"
    bookseed_dest = pipeline / "bookseed.md"
    if bookseed_backlog.is_file():
        # Prefer the backlog copy: the human may have filled it with this book's words.
        shutil.copy2(bookseed_backlog, bookseed_dest)
        print("Copied bookseed.md into the pipeline")
    elif bookseed_source.is_file():
        shutil.copy2(bookseed_source, bookseed_dest)
        print("Copied template bookseed.md into the pipeline")

    # --- Root pipeline files ---
    (pipeline / "book.json").write_text(
        json.dumps(plan, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    (pipeline / "characters.json").write_text(
        json.dumps(
            {"book_name": bookname, "characters": [], "character_groups": []},
            indent=2,
            ensure_ascii=False,
        ) + "\n",
        encoding="utf-8",
    )
    # override.md was copied from the backlog above. Only fall back to the
    # neutral stub when the backlog supplied none — never overwrite a real one.
    prompt_file = pipeline / "override.md"
    if not prompt_file.exists():
        prompt_file.write_text("No transform required.\n", encoding="utf-8")

    # --- Filter registry (filters.json only; no per-filter folders) ---
    filter_chain = plan.get("filter_chain", FILTER_CHAIN_NOVEL)
    filters_dir = pipeline / "filters"
    filters_dir.mkdir()

    registry = {
        "filters": [
            {
                "order": order,
                "name": name,
                "agent": f".framework/editor/novel/filters/{name}/SKILL.md",
                "autorun": name not in {"workshop", "override"},  # batch-disabled by default
            }
            for order, name in enumerate(filter_chain, 1)
        ]
    }
    (filters_dir / "filters.json").write_text(
        json.dumps(registry, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    # Filter folders are created lazily on first run, not at scaffold.

    # --- Chapter folders ---
    chapters_dir = pipeline / "chapters"
    for ch in chapters:
        ch_name = str(ch["name"])
        chapter_dir = chapters_dir / ch_name
        segment_dir = chapter_dir / "segments" / "1"

        # Create all required sub-folders
        for sub in (
            chapter_dir / "history",
            segment_dir / "writer",
            segment_dir / "editor",
            segment_dir / "translator",
            segment_dir / "latest",
            segment_dir / "version",
        ):
            sub.mkdir(parents=True, exist_ok=True)

        chapter_override = chapter_dir / "override.md"
        if not chapter_override.exists():
            chapter_override.write_text("", encoding="utf-8")

        # Seed the optional chapter-specific override as a blank file.
        # Chapter-level chapter.json (runtime metadata)
        chapter_model = {
            **ch,
            "level": "chapter",
            "state": "scaffolded",
            "segments": [1],
        }
        (chapter_dir / "chapter.json").write_text(
            json.dumps(chapter_model, indent=2, ensure_ascii=False) + "\n",
            encoding="utf-8",
        )

        # Bare chapter.md placeholder — layout agent (Phase 2) will seed content
        chapter_title = ch.get("chapter_title", ch_name)
        chapter_summary = ch.get("chapter_summary", "")
        (chapter_dir / "chapter.md").write_text(
            f"# {chapter_title}\n\n## Workshop\n\n{chapter_summary}\n\n"
            "## Story\n\n## Discussion\n",
            encoding="utf-8",
        )

        # Segment-level segment.json
        (segment_dir / "segment.json").write_text(
            json.dumps(
                {
                    "level": "segment",
                    "state": "returning",
                    "chapter_index": ch.get("chapter_index"),
                    "segment_index": 1,
                },
                indent=2,
                ensure_ascii=False,
            ) + "\n",
            encoding="utf-8",
        )

    print(f"Scaffolded novel pipeline → {pipeline} ({chapter_count} chapters)")
    # The pipeline map is scaffold output, kept beside the plan it describes.
    write_for_pipeline(
        pipeline,
        bookname,
        plan,
        filter_chain=filter_chain,
        quality_chain=plan.get("quality_chain") or QUALITY_CHAIN_NOVEL,
        stamp=stamp,
    )


# ---------------------------------------------------------------------------
# Sub-module loaders
# ---------------------------------------------------------------------------

# Dynamically loaded engines, keyed by (module name, script). Reusing the loaded
# module keeps in-process dispatch on the same module state the command-start
# reset clears; without the cache each call would exec a fresh copy and the
# reset would have nothing to act on.
_MODULE_CACHE: dict[tuple[str, str], object] = {}


def _load_module(name: str, script: str):
    """Dynamically load a writer/tools/ Python module by file path.

    This avoids adding writer/tools/ to sys.path while still allowing book.py to
    dispatch to enrich.py, write.py, and publish.py without subprocess overhead.
    Loaded modules are cached for the life of the process so repeated commands
    share one module state (which ``reset_writer_session`` clears per command).

    Args:
        name:   Internal module identifier (used as the module's __name__).
        script: Filename relative to BASE_DIR (e.g. 'enrich.py').

    Raises RuntimeError if the module file is not found or cannot be loaded.
    """
    key = (name, script)
    cached = _MODULE_CACHE.get(key)
    if cached is not None:
        return cached
    module_path = BASE_DIR / script
    if not module_path.exists():
        raise RuntimeError(
            f"Required tool not found: {module_path}\n"
            f"Ensure {script} is present in writer/tools/."
        )
    spec = importlib.util.spec_from_file_location(name, module_path)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Unable to create module spec for {module_path}.")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)  # type: ignore[union-attr]
    _MODULE_CACHE[key] = module
    return module


def reset_writer_session() -> None:
    """Begin a new session for this command: clear writer history and prompts.

    Every ``book.py`` invocation is a new session. When the writer engine has
    already been loaded in this process, its cached conversation history and
    system prompt are dropped so the command rebuilds both from the current
    book files. A cold process has nothing to clear and is left untouched.
    """
    writer = _MODULE_CACHE.get(("writer_write_engine", "write.py"))
    if writer is not None:
        writer.reset_writer_state()


def _chapter_model_file(chapter_dir: Path) -> Path:
    """Resolve a chapter's metadata file, preferring `chapter.json` over `model.json`."""
    for name in ("chapter.json", "model.json"):
        candidate = chapter_dir / name
        if candidate.exists():
            return candidate
    return chapter_dir / "chapter.json"


def run_tool(script: str, arguments: list[str]) -> None:
    """Invoke a writer/tools/ script as a subprocess with the current interpreter.

    Use this for tools that cannot be loaded as modules (e.g. they use
    if __name__ == '__main__' guards with side effects at import time).
    """
    command = [sys.executable, str(BASE_DIR / script), *arguments]
    subprocess.run(command, check=True)


# ---------------------------------------------------------------------------
# Workflow helpers
# ---------------------------------------------------------------------------

def positional_target(args: argparse.Namespace, default: str = "all") -> str:
    """Extract a chapter/filter range from the uniform positional argument slots.

    Skips known keyword values (form names, structural keywords, and the
    `offline`/`online` execution-mode tokens) so that
    'python book.py write mybook all novel' correctly resolves target='all',
    and 'python book.py enrich mybook * offline' resolves target='*'.
    """
    reserved = {"gist", "epic", "count", "chapter-count", "poetry", "novel",
                "offline", "online", "enrich"}
    for value in (args.range, args.option, args.objective):
        if value and value not in reserved:
            return value
    return default


def enrich_workflow(bookname: str, target: str) -> None:
    """Run the enrich engine (enrich.py) in-process for the given chapter range.

    Loads enrich.py as a module, resolves the chapter list, loads all chapter
    models for cross-chapter context, then enriches each requested chapter.
    Prints a summary of successes and failures.
    """
    enrich = _load_module("writer_enrich_engine", "enrich.py")
    chapters_root = enrich.resolve_chapters_root(bookname)
    specs = enrich.parse_targets(target, chapters_root)
    numbers = enrich.chapter_numbers(specs)
    segment_map = enrich.group_by_chapter(specs)
    book = enrich.load_book_model(bookname)
    gist, storyline, override = enrich.load_book_sources(bookname)
    sources = "\n\n".join(part for part in (gist, storyline) if part)

    # Load the form-specific templates (lenses, twists, prompts) before enriching,
    # so the engine never runs with an empty lens/twist set. Prefer the book's own
    # pipeline layout/ folder; fall back to the shared framework template.
    enrich.load_templates(enrich.resolve_book_form(bookname), enrich.resolve_layout_dir(bookname))

    # Resolve the model BEFORE any Ollama call (style regeneration included). If
    # the pipeline book.json declares no model, resolve_model raises and the agent
    # stops without assuming a default.
    model_name = enrich.resolve_model(bookname)

    # Plan of works first: style.md regeneration is itself an Ollama call, so the
    # operator must see the plan before any model work begins.
    from workplan import print_plan
    print_plan(
        "enrich", bookname, numbers, form=book.get("form"),
        notes=[f"targets: {', '.join(str(s) for s in specs)}"],
    )

    # Ensure the pipeline style.md exists and is grounded in the current book.
    enrich.regenerate_style_md(bookname, book, model_name=model_name,
                               chat_context=chat_context(bookname))

    # Pre-load all chapter models to give the enrich engine cross-chapter context
    all_models: dict[int, object] = {}
    for num in enrich.parse_chapter_input("all", chapters_root):
        try:
            all_models[num] = enrich.read_model(_chapter_model_file(chapters_root / str(num)))
        except (OSError, ValueError) as exc:
            if getattr(enrich, "VERBOSE", False):
                print(f"[v] [{num}] model unreadable (skipped as context): {exc}")

    failures = 0
    for num in numbers:
        try:
            enrich.enrich_chapter(_chapter_model_file(chapters_root / str(num)), book, all_models,
                                  model_name=model_name, sources=sources, voice=override,
                                  selected_segments=segment_map.get(num),
                                  chat_context=chat_context(bookname))
        except Exception as exc:  # noqa: BLE001
            print(f"  [{num}] FAILED: {exc}", file=sys.stderr)
            failures += 1

    successes = len(numbers) - failures
    print(f"Enrich complete. {successes} succeeded, {failures} failed.")
    # Reconcile progress.json from book.json after the run.
    from workplan import sync_progress
    print(f"progress.json {'updated' if sync_progress(bookname) else 'already current'}")
    if failures:
        raise RuntimeError(f"{failures} chapter(s) failed enrichment.")


def write_workflow(bookname: str, target: str, style: str | None = None) -> None:
    """Run the chapter writer (write.py) in-process for the given chapter range.

    Loads write.py as a module, resolves the chapter list, and writes each
    requested chapter.  An optional *style* nickname selects the transformer
    style; when omitted, the book's own style.md (or the form-bound default —
    `pijush` for poetry, `dialogue` for novel) is used.
    """
    writer = _load_module("writer_write_engine", "write.py")
    chapters_root = writer.resolve_chapters_root(bookname)
    specs = writer.parse_targets(target, chapters_root)
    numbers = writer.chapter_numbers(specs)
    segment_map = writer.group_by_chapter(specs)

    if style:
        # Validate the nickname early so an unknown style fails fast. The check
        # is form-aware: poetry resolves presets, novels resolve novel styles.
        form = writer.resolve_book_form(chapters_root / str(numbers[0])) if numbers else "poetry"
        if form == "poetry":
            writer.resolve_preset(style)
        else:
            writer.resolve_novel_style(style)

    failures = 0
    total = len(numbers)
    # Each write workflow invocation is its own session: no prior history and no
    # prompt cached by an earlier command (also announces the style once).
    writer.reset_writer_state()
    # Plan of works before the first per-chapter Ollama call.
    from workplan import print_plan
    print_plan(
        "write", bookname, numbers, style=style or writer.DEFAULT_STYLE,
        notes=[f"targets: {', '.join(str(s) for s in specs)}"],
    )
    for position, num in enumerate(numbers, 1):
        print(f"[{position}/{total}] Writing chapter {num} ...", flush=True)
        try:
            # Pass style=None when omitted so the writer falls back to the
            # book's style.md / form-bound default instead of a hardcoded preset.
            writer.write_chapter(
                _chapter_model_file(chapters_root / str(num)),
                style=style,
                segments=segment_map.get(num),
                chat_context=chat_context(bookname),
            )
            print(f"[{position}/{total}] Chapter {num} done.", flush=True)
        except Exception as exc:  # noqa: BLE001
            print(f"  [{num}] FAILED: {exc}", file=sys.stderr)
            failures += 1

    successes = len(numbers) - failures
    print(f"Write complete. {successes} succeeded, {failures} failed.")
    # Reconcile progress.json from book.json after the run.
    from workplan import sync_progress
    print(f"progress.json {'updated' if sync_progress(bookname) else 'already current'}")
    if failures:
        raise RuntimeError(f"{failures} chapter(s) failed writing.")


def _reset_cleaned_progress(pipeline, book, cleared_numbers) -> None:
    """Reset progress.json rows for cleaned chapters to a clean, unpublished state.

    Cleared chapters are recorded with ``status: "new"`` and
    ``written``/``validated``/``published`` reset to ``False``, their
    ``published_sha256`` cleared, and ``published_version`` set to ``0``.
    Chapters outside the cleanup scope are left untouched. The book-level
    ``published_version`` is reset to ``0`` whenever any chapter is cleaned
    (a cleanup invalidates the prior publication marker).
    """
    path = pipeline / "progress.json"
    progress = read_json(path) if path.exists() else {}
    cleared = {str(n) for n in cleared_numbers}
    rows = []
    for row in progress.get("chapters", []):
        chapter_number = row.get("chapter_number")
        key = str(chapter_number) if chapter_number is not None else None
        if key in cleared:
            row = dict(row)
            row.update(
                status="new",
                written=False,
                validated=False,
                published=False,
                completed_date=None,
                published_sha256=None,
                published_version=0,
            )
        rows.append(row)
    progress["chapters"] = rows
    progress["written_chapters"] = sum(1 for r in rows if r.get("written"))
    progress["completed_chapters"] = sum(1 for r in rows if r.get("validated"))
    progress["published"] = bool(rows) and all(r.get("published") for r in rows)
    progress["current_chapter"] = next(
        (r.get("chapter_number") for r in rows if not r.get("written")), None
    )
    if cleared:
        progress["published_version"] = 0
        progress.pop("published_at", None)
    stamp_json(progress, "cleanup")
    write_json(path, progress)


def cleanup_workflow(bookname: str, target: str, cleanup_enrich: bool = False) -> None:
    """Reset the selected pipeline chapters back to their scaffolded baseline.

    For each chapter in ``target`` (a number/range/list/'all'/'*'):

    - Delete ``chapter.md`` and ``context.md``.
    - Clear ``history/`` and the per-segment ``writer/``, ``editor/``,
      ``translator/``, ``latest/``, and ``version/`` folders.
    - By default, preserve enrichment state and segment creative profiles,
      while removing write/review state and review history.
    - With ``cleanup_enrich=True``, remove enrichment state as well and return
      the chapter and segments to the fully scaffolded baseline.

    The root ``book.json`` is never touched. Prior content is removed
    permanently; this is a destructive reset.
    """
    writer = _load_module("writer_write_engine", "write.py")
    chapters_root = writer.resolve_chapters_root(bookname)
    numbers = writer.parse_chapter_input(target, chapters_root)

    pipeline = chapters_root.parent
    book_file = pipeline / "book.json"
    if not book_file.exists():
        book_file = pipeline / "model.json"
    book = read_json(book_file)
    plan_by_name = {str(entry.get("name")): entry for entry in book.get("chapters", [])}

    cleared = 0
    cleared_numbers: list = []
    for num in numbers:
        chapter_dir = chapters_root / str(num)
        if not chapter_dir.is_dir():
            print(f"  [{num}] SKIP: chapter folder not found", file=sys.stderr)
            continue

        name = str(num)
        baseline = plan_by_name.get(name)
        if baseline is None:
            print(f"  [{num}] SKIP: no baseline entry in book.json", file=sys.stderr)
            continue

        chapter_json = chapter_dir / "chapter.json"
        existing_chapter = read_json(chapter_json) if chapter_json.exists() else {}

        # 1. Delete the live draft and flattened context.
        for fname in ("chapter.md", "context.md"):
            f = chapter_dir / fname
            if f.exists():
                f.unlink()

        # 2. Clear history/ and every segment's output folders.
        for folder in ("history",):
            path = chapter_dir / folder
            if path.is_dir():
                for child in path.iterdir():
                    if child.is_dir():
                        shutil.rmtree(child)
                    else:
                        child.unlink()
        segments_root = chapter_dir / "segments"
        segment_count = baseline.get("segment_count", 1)
        if type(segment_count) is not int or segment_count < 1:
            raise ValueError(f"Chapter {name} has an invalid segment_count.")
        for segment_dir in segments_root.iterdir() if segments_root.is_dir() else ():
            if not segment_dir.is_dir() or not segment_dir.name.isdecimal():
                continue
            for subfolder in ("writer", "editor", "translator", "latest", "version"):
                path = segment_dir / subfolder
                if path.is_dir():
                    for child in path.iterdir():
                        if child.is_dir():
                            shutil.rmtree(child)
                        else:
                            child.unlink()

        # 3. Reinitialize chapter.json from the baseline plan entry, preserving
        # the layout-authored inline segments[] plan (layout owns the plan;
        # cleanup must not drop it).
        plan_segments = baseline.get("segments")
        if not isinstance(plan_segments, list):
            plan_segments = []
        plan_segments = [s for s in plan_segments if isinstance(s, dict)]
        chapter_reset = copy.deepcopy(baseline)
        chapter_reset["level"] = "chapter"
        if not cleanup_enrich:
            write_review_keys = {
                "draft", "quality_review", "humanized", "humanized_at",
                "completed_date", "written_at", "reviewed_at", "reviewer",
                "published", "published_sha256", "published_version",
            }
            for key, value in existing_chapter.items():
                if key not in baseline and key not in write_review_keys and key not in {
                    "level", "state", "chapter_index", "name", "chapter_title",
                    "chapter_summary", "segments",
                }:
                    chapter_reset[key] = copy.deepcopy(value)
            has_enrichment = bool(
                existing_chapter.get("creative_enrichment")
                or existing_chapter.get("enrich")
                or existing_chapter.get("segment_enrichment")
                or any(
                    isinstance(existing_chapter.get(key), (dict, list))
                    for key in (
                        "mastery_level", "content_shape", "sources",
                        "grounding_notes", "genre", "genre_rationale",
                        "spatality", "movement", "correctness",
                    )
                )
            )
            chapter_reset["state"] = "enriched" if has_enrichment else "scaffolded"
        else:
            chapter_reset["state"] = "scaffolded"
        chapter_reset["segments"] = copy.deepcopy(plan_segments)
        write_json(chapter_json, chapter_reset)
        # Drop a legacy model.json if present, to avoid dual sources of truth.
        legacy_model = chapter_dir / "model.json"
        if legacy_model.exists():
            legacy_model.unlink()

        # 4. Reinitialize each configured segment.json to the pending baseline,
        # seeding the matching plan record's title/summary (mirrors scaffold).
        for segment_index in range(1, segment_count + 1):
            segment_dir = segments_root / str(segment_index)
            for subfolder in ("writer", "editor", "translator", "latest", "version"):
                (segment_dir / subfolder).mkdir(parents=True, exist_ok=True)
            segment_json = segment_dir / "segment.json"
            existing_segment = read_json(segment_json) if segment_json.exists() else {}
            segment_model = {
                "level": "segment",
                "state": "pending",
                "chapter_index": baseline.get("chapter_index", num),
                "segment_index": segment_index,
                "total_segments": segment_count,
            }
            if segment_index <= len(plan_segments):
                plan = plan_segments[segment_index - 1]
                for key in ("segment_title", "segment_summary", "name", "word_target"):
                    if key in plan:
                        segment_model[key] = plan[key]
            if not cleanup_enrich:
                segment_enrichment = existing_segment.get("segment_enrichment")
                if isinstance(segment_enrichment, dict) and segment_enrichment:
                    segment_model["segment_enrichment"] = copy.deepcopy(segment_enrichment)
                    segment_model["state"] = "enriched"
            write_json(segment_json, segment_model)

        print(f"  [{num}] Cleaned and reinitialized.")
        cleared += 1
        cleared_numbers.append(num)

    workplan = _load_module("writer_cleanup_workplan", "workplan.py")
    workplan.sync_outputs(bookname, "cleanup")
    _reset_cleaned_progress(pipeline, book, cleared_numbers)
    print(f"Cleanup complete. {cleared} chapter(s) reset, "
          f"{len(numbers) - cleared} skipped.")


def _review_target_and_language(args: argparse.Namespace) -> tuple[str, str | None]:
    """Split the review command into a chapter scope and an optional language.

    ``/book <book> review all bengali`` → ``("all", "bengali")``. The chapter
    scope is the first slot that looks like a target (``all``, ``*``, a number,
    or a range ``N-M``); any other non-reserved token is the language. Defaults
    to ``("all", None)`` — the engine then defaults the language to Bengali.
    """
    slots = [args.objective, args.option, args.range, *args.extra]
    reserved = {"gist", "epic", "count", "chapter-count", "poetry", "novel",
                "offline", "online"}

    def _is_target(value: str) -> bool:
        v = value.strip()
        if v in {"all", "*", "continue"}:
            return True
        if v.isdigit():
            return True
        if re.fullmatch(r"[0-9]+(?:-[0-9]+)?", v):
            return True
        # Float-segment forms: 3.2, 3.2-3.5, 3.2,4.1
        if re.fullmatch(r"[0-9]+\.[0-9]+(?:-[0-9]+\.[0-9]+)?", v):
            return True
        if re.fullmatch(r"(?:[0-9]+(?:\.[0-9]+)?)(?:,(?:[0-9]+(?:\.[0-9]+)?))+", v):
            return True
        return False

    target = "all"
    language = None
    for value in slots:
        if not value:
            continue
        if _is_target(value):
            if target == "all":
                target = value
            continue
        if value not in reserved:
            language = value
            break
    return target, language


_CHAPTER_TOKEN_RE = re.compile(r"[0-9]+")
_SEGMENT_RANGE_RE = re.compile(r"([0-9]+)(?:-([0-9]+))?")


def _write_segment_target(
    slots: list[str], lowered: list[str]
) -> tuple[str, str | None] | None:
    """Resolve the spelled-out segment form of the write command.

    `write <book> chapter <n> segment <m>[-<k>]` is translated to the dotted
    spec the write engine already understands (`<n>.<m>` / `<n>.<m>-<n>.<k>`).
    Without this, `segment` was misread as a style nickname and the trailing
    range was dropped, so the whole chapter was written instead of the range.

    Returns ``None`` when the form is not used.
    """
    if "segment" not in lowered:
        return None

    seg_index = lowered.index("segment")
    if seg_index + 1 >= len(slots) or not slots[seg_index + 1]:
        raise ValueError(
            "The 'segment' keyword needs a segment range: "
            "write <book> chapter <n> segment <m>|<m>-<k>"
        )
    segment_spec = slots[seg_index + 1].strip()
    match = _SEGMENT_RANGE_RE.fullmatch(segment_spec)
    if match is None:
        raise ValueError(
            f"Invalid segment range {segment_spec!r}: expected <m> or <m>-<k>"
        )
    first = int(match.group(1))
    last = int(match.group(2) or match.group(1))
    if first < 1 or last < first:
        raise ValueError("Segment numbers must be positive and ascending")

    chapter: str | None = None
    if "chapter" in lowered:
        chapter_index = lowered.index("chapter")
        if chapter_index + 1 < len(slots) and slots[chapter_index + 1]:
            candidate = slots[chapter_index + 1].strip()
            if _CHAPTER_TOKEN_RE.fullmatch(candidate):
                chapter = candidate
    if chapter is None and seg_index >= 1 and slots[seg_index - 1]:
        candidate = slots[seg_index - 1].strip()
        if _CHAPTER_TOKEN_RE.fullmatch(candidate):
            chapter = candidate
    if chapter is None:
        raise ValueError(
            "A chapter is required with 'segment': "
            "write <book> chapter <n> segment <m>|<m>-<k>"
        )
    if int(chapter) < 1:
        raise ValueError("Chapter numbers must be positive")

    target = (
        f"{chapter}.{first}-{chapter}.{last}" if last != first else f"{chapter}.{first}"
    )

    style = None
    if "style" in lowered:
        style_index = lowered.index("style")
        if style_index + 1 < len(slots) and slots[style_index + 1]:
            style = slots[style_index + 1]
    else:
        reserved = {"chapter", "segment", "offline", "online", "refresh",
                    "novel", "poetry", chapter, segment_spec}
        for value in slots:
            if not value or value in reserved:
                continue
            if _CHAPTER_TOKEN_RE.fullmatch(value) or _SEGMENT_RANGE_RE.fullmatch(value):
                continue
            style = value
            break
    return target, style


def _write_style(args: argparse.Namespace) -> tuple[str, str | None]:
    """Split the write target from an optional trailing style nickname.

    Both documented shapes are accepted:

    - `/book write <book> <n>|all|continue [<style>]` — a trailing token that is
      not a chapter scope is the style nickname.
    - `/book write <book> <n> style <nickname>` — the literal `style` keyword.
    - `/book write <book> chapter <n> segment <m>|<m>-<k> [style <nickname>]` —
      the spelled-out segment form, resolved to `<n>.<m>` / `<n>.<m>-<n>.<k>`.

    Returns the effective chapter target plus the style nickname when present.
    """
    style = None
    target = positional_target(args)
    slots = [args.objective, args.option, args.range, *args.extra]
    lowered = [s.lower() if s else s for s in slots]

    segment_target = _write_segment_target(slots, lowered)
    if segment_target is not None:
        return segment_target

    if "style" in lowered:
        idx = lowered.index("style")
        if idx + 1 < len(slots) and slots[idx + 1]:
            style = slots[idx + 1]
        # The chapter target is the first slot that is neither 'style' nor its value.
        reserved = {"style", style.lower() if style else None, "gist", "epic", "count", "chapter-count", "poetry", "novel"}
        for value in slots:
            if value and value not in reserved and value not in {"all", "*", ""}:
                target = value
                break
            if value in {"all", "*"}:
                target = value
                break
        return target, style

    # Bare `[<style>]` form: the chapter scope resolves first, then whatever
    # follows it is the style nickname.
    scopes = {"all", "*", "continue"}
    scope_index = next(
        (i for i, value in enumerate(slots)
         if value and (value in scopes or re.fullmatch(r"[\d.,-]+", value))),
        None,
    )
    if scope_index is not None:
        for value in slots[scope_index + 1:]:
            if not value or value in {"offline", "online", "refresh"}:
                continue
            if value.lower() in {"novel", "poetry"}:
                continue
            style = value
            break
        target = slots[scope_index]
    return target, style


def publish_workflow(bookname: str, draft: bool = False, stage: str = "latest") -> None:
    """Promote reviewed editor-stage segments to workspaces/projects/<bookname>/published/.

    Legacy chapters without a segment plan publish their chapter-root draft.
    Each published editor poem is mirrored into the pipeline segment ``latest/``
    folder as well. Publish always promotes the standard stages; the former
    language-specific (translator-stage) publish is disabled. When *draft* is
    True, publication bypasses the quality-pass validation and promotes the
    available editor-stage or legacy chapter drafts. The *stage* selects the
    pipeline stage to publish from (``writer``, ``editor`` or ``latest``).
    """
    publisher = _load_module("writer_publish_engine", "publish.py")
    publisher.publish(bookname, draft=draft, stage=stage)


def review_workflow(bookname: str, target: str, language: str | None = None) -> None:
    """Run the quality review engine (review.py) on selected chapters.

    The target language resolves from ``book.json`` → ``language`` (an explicit
    *language* narrows this run only). Before the audit, each segment poem is
    cleaned: its ``## সারাংশ`` summary section and segment title heading are
    removed and content in a script other than the target language's is stripped.
    """
    review = _load_module("writer_review_engine", "review.py")
    chapters_root = review.resolve_chapters_root(bookname)
    numbers = review.parse_chapter_input(target, chapters_root)
    if not numbers:
        print("No chapters to review.")
        return
    book = review.load_book_model(bookname)
    review.regenerate_style_md(bookname, book)
    review.run_review(bookname, target, language=language,
                      chat_context=chat_context(bookname))


def humanize_workflow(bookname: str, target: str) -> None:
    """Run the humanize engine (humanize.py) on selected chapters."""
    humanize = _load_module("writer_humanize_engine", "humanize.py")
    chapters_root = humanize.resolve_chapters_root(bookname)
    numbers = humanize.parse_chapter_input(target, chapters_root)
    if not numbers:
        print("No chapters to humanize. Write chapters first.")
        return
    humanize.run_humanize(bookname, target)


# ---------------------------------------------------------------------------
# Argument parser
# ---------------------------------------------------------------------------

# Every verb the unified engine routes. Kept in one place so the parser choices
# and the legacy-order rewrite can never drift apart.
VERBS = (
    "build", "layout", "backlog", "init", "scaffold", "filter", "enrich",
    "review", "humanize", "eval", "write", "chapter", "story", "publish",
    "preview", "print", "cleanup", "style", "translate", "form", "config", "add",
    "status", "poet", "poetry", "poem", "poyar", "payar", "amitra", "line",
    "rhyme", "lyrics", "limerick", "limeric", "haiku",
)

def build_parser() -> argparse.ArgumentParser:
    """Build and return the CLI argument parser.

    The parser uses a uniform positional command shape with the verb first:
        book.py <verb> <bookname> <objective> <option> <range> [extra...]

    Named flags (--gist, --type, --refresh, --layout) are available for
    cases where positional disambiguation is ambiguous.
    """
    parser = argparse.ArgumentParser(
        prog="book.py",
        description="Unified book workflow CLI for the writer agentic framework.",
        epilog=(
            "Uniform command shape:\n"
            "  book.py <verb> <bookname> <objective> <option> <range>\n\n"
            "Quick examples:\n"
            "  python writer/tools/book.py init cosmos \"মহাবিশ্বের রহস্য\" poetry\n"
            "  python writer/tools/book.py layout cosmos 30 poetry\n"
            "  python writer/tools/book.py scaffold mynovel 15 novel\n"
            "  python writer/tools/book.py enrich mynovel all\n"
            "  python writer/tools/book.py write mynovel 1-5\n"
            "  python writer/tools/book.py publish mynovel\n\n"
            "Run 'python writer/tools/book.py help' to show full usage."
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    parser.add_argument(
        "verb",
        nargs="?",
        choices=VERBS,
        help="Workflow action to perform (the first positional argument).",
    )
    parser.add_argument(
        "bookname",
        nargs="?",
        help="Book folder name under workspaces/projects/<bookname>/backlog/ (no path separators).",
    )
    parser.add_argument(
        "objective",
        nargs="?",
        help="Primary target — e.g. 'gist', 'epic', or a chapter number.",
    )
    parser.add_argument(
        "option",
        nargs="?",
        help="Secondary option — e.g. seed text, form ('novel'/'poetry'), or count.",
    )
    parser.add_argument(
        "range",
        nargs="?",
        help="Range or modifier — e.g. 'all', '1-5', 'continue', 'novel', 'poetry'.",
    )
    parser.add_argument(
        "extra",
        nargs="*",
        help="Optional trailing modifiers such as 'refresh'.",
    )
    parser.add_argument(
        "--gist",
        metavar="TEXT",
        help="Explicit seed text for gist.md and storyline.md (alternative to positional argument).",
    )
    parser.add_argument(
        "-t", "--type", "--form",
        dest="book_type",
        choices=("poetry", "novel"),
        default=None,
        help="Book form override (defaults to the book plan's form, else poetry).",
    )
    parser.add_argument(
        "-r", "--refresh",
        action="store_true",
        help="Overwrite existing gist.md when running init or build.",
    )
    parser.add_argument(
        "--layout",
        action="store_true",
        help="Regenerate book.json from storyline.md via Ollama after backlog creation.",
    )
    parser.add_argument(
        "--draft",
        action="store_true",
        help="Publish from current chapter-root drafts, bypassing quality-pass validation.",
    )
    parser.add_argument(
        "--stage",
        choices=("writer", "editor", "latest"),
        default="latest",
        help="Pipeline stage to publish from: writer, editor, or latest.",
    )
    parser.add_argument(
        "--enrich",
        action="store_true",
        help="For cleanup, also remove enrichment state and segment creative profiles.",
    )
    parser.add_argument(
        "--version",
        metavar="N",
        help="Published version to print, such as 8 or version8.",
    )
    parser.add_argument(
        "--segment",
        type=int,
        default=None,
        metavar="N",
        help="Poetry only: segments per chapter for layout (default 8).",
    )
    parser.add_argument(
        "--language",
        default=None,
        metavar="LANG",
        help="Output language recorded in book.json (for example bengali).",
    )
    return parser


# ---------------------------------------------------------------------------
# Workflow dispatcher
# ---------------------------------------------------------------------------

def dispatch_workflow(args: argparse.Namespace, bookname: str, book_dir: Path) -> None:
    """Route a parsed verb to the appropriate workflow function.

    This is the central dispatch table for all pipeline-stage verbs.  Each
    branch reads the relevant positional slots, resolves ambiguous values, and
    calls the matching workflow function.
    """
    verb = args.verb

    if verb == "scaffold":
        # A form is only explicit when the user passed `novel` or `poetry` in a
        # positional slot; resolve_form's default must not mask the book plan.
        form_explicit = any(
            value in {"novel", "poetry"} for value in (args.range, args.option, args.book_type)
        )
        form = resolve_form([args.range, args.option, args.book_type])
        count = resolve_count([args.option, args.range, args.objective])
        # Fall back to the backlog book plan for form and count when not supplied
        # positionally, so `scaffold` honors the book's declared form.
        plan_file = book_dir / "book.json"
        plan: dict[str, object] = {}
        if plan_file.exists():
            try:
                plan = json.loads(plan_file.read_text(encoding="utf-8"))
            except (json.JSONDecodeError, OSError):
                plan = {}
        if count is None:
            count = plan.get("chapter_count") if isinstance(plan.get("chapter_count"), int) else None
        if not form_explicit:
            plan_form = plan.get("form")
            if plan_form in {"novel", "poetry"}:
                form = plan_form
        if count is None:
            raise ValueError(
                "scaffold requires a chapter count.\n"
                "Supply it as a positional argument or ensure book.json has 'chapter_count'."
            )
        if form == "poetry":
            tool_args = ["scaffold", bookname, "--count", str(count), "--form", form]
            if args.gist:
                tool_args += ["--gist", args.gist]
            run_tool("scaffold.py", tool_args)
        else:
            scaffold_novel(bookname, count, args.gist or "")
        return

    if verb == "write":
        target, style = _write_style(args)
        write_workflow(bookname, target, style)
        return

    if verb == "cleanup":
        cleanup_enrich = bool(
            args.enrich
            or "enrich" in {
                str(value).strip().lower()
                for value in (args.objective, args.option, args.range, *args.extra)
                if value is not None
            }
        )
        cleanup_workflow(bookname, positional_target(args), cleanup_enrich=cleanup_enrich)
        return

    if verb == "enrich":
        enrich_workflow(bookname, positional_target(args))
        return

    if verb == "publish":
        # Language-specific publish was removed: publish always promotes the
        # standard stages, so any extra positional token is ignored.
        publish_workflow(bookname, draft=args.draft, stage=args.stage)
        return

    if verb == "preview":
        # Assemble the same output as publish but skip the quality gate/review.
        publish_workflow(bookname, draft=True)
        return

    if verb == "print":
        # Build the print profile of a named published version or the latest.
        profile = _load_module("writer_print_profile", "print_profile.py")
        selected = args.version or args.objective
        version, written = profile.build(bookname, selected)
        print(f"Print profile for {bookname} ({version.name}):")
        for path in written:
            print(f"  - {path.relative_to(profile.PUBLISHED_ROOT).as_posix()}")
        return

    if verb == "filter":
        raise ValueError(
            "'filter' has no standalone runner in writer/tools/.\n"
            "Invoke the registered filter agent through /book or run the filter agent directly."
        )

    if verb == "add":
        # `add <bookname> <count> filter <filter>`: append chapters from the tool's
        # NEW_CHAPTERS list, then hand the filter name to the caller, which runs it
        # through the filter agent. The count is reported, not silently discarded.
        slots = [args.objective, args.option, args.range, *args.extra]
        filter_index = next((i for i, value in enumerate(slots) if value == "filter"), None)
        filter_name = None
        count = None
        if filter_index is not None:
            if filter_index + 1 < len(slots):
                filter_name = slots[filter_index + 1]
            count = next((v for v in slots[:filter_index] if v), None)
        print("Appending chapters via writer/tools/add_chapters.py (the NEW_CHAPTERS list)")
        if count:
            print(f"  requested chapter count: {count}")
        run_tool("add_chapters.py", ["add", bookname])
        if filter_name:
            print(
                f"Filter '{filter_name}' runs through the filter agent "
                "(.framework/agents/filter/agent.md) - no standalone CLI."
            )
        return

    if verb == "eval":
        run_tool("verify_pipeline.py", ["eval", bookname])
        return

    if verb == "status":
        run_tool("status.py", ["status", bookname])
        return

    if verb in {"form", "config"}:
        if verb == "form":
            form_value = next(
                (value for value in (args.objective, args.option, args.range)
                 if value in {"novel", "poetry"}),
                None,
            )
            if not form_value:
                raise ValueError("form requires a value: novel or poetry")
            run_tool("config.py", ["book", bookname, f"form={form_value}"])
            return
        clause = next(
            (value for value in (args.objective, args.option, args.range)
             if value in {"book", "chapter"}),
            None,
        )
        if clause:
            slots = [args.objective, args.option, args.range, *args.extra]
            start = slots.index(clause)
            run_tool("config.py", [clause, bookname, *[v for v in slots[start + 1:] if v]])
            return
        raise ValueError(
            "config expects a clause: config <bookname> book <attr>=<value> ... | "
            "config <bookname> chapter <range> <attr>=<value> ..."
        )

    if verb == "translate":
        raise ValueError(
            "'translate' has no standalone runner in writer/tools/.\n"
            "Invoke it through /book (or .framework/workflows/book.md) so the "
            "translate agent handles the work directly."
        )

    # Agentic-only verbs — no standalone Python runner. Route through their agent.
    if verb in {"style", "poet", "poetry", "poem", "poyar", "payar", "amitra", "line", "rhyme",
                "lyrics", "limerick", "limeric", "haiku"}:
        raise ValueError(
            f"'{verb}' has no standalone runner in writer/tools/.\n"
            "Invoke it through /book (or .framework/workflows/book.md) so the "
            "corresponding agent (and its skill) handles the work directly."
        )

    if verb == "review":
        target, language = _review_target_and_language(args)
        review_workflow(bookname, target, language)
        return

    if verb == "humanize":
        humanize_workflow(bookname, positional_target(args))
        return

    raise ValueError(f"Unsupported workflow verb: {verb!r}")


# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------

def normalize_legacy_order(argv: list[str]) -> list[str]:
    """Rewrite the retired ``<bookname> <verb>`` order to ``<verb> <bookname>``.

    A leading verb is canonical and returned unchanged. When the first token is
    not a verb but the second is, the two are swapped and a deprecation warning
    is printed on stderr. A bare ``help`` becomes ``--help``.
    """
    if argv and argv[0] in {"help", "h"}:
        return ["--help", *argv[1:]]
    if argv and argv[0] in VERBS:
        return argv
    if len(argv) > 1 and argv[1] in VERBS:
        print(
            f"DEPRECATED: 'book.py <bookname> <verb>' was replaced by "
            f"'book.py <verb> <bookname>'. Running '{argv[1]} {argv[0]} ...' instead.",
            file=sys.stderr,
        )
        return [argv[1], argv[0], *argv[2:]]
    return argv


def main() -> int:
    """Parse arguments, resolve the workflow, and dispatch.

    Returns 0 on success, 1 on any handled error.
    """
    # book.py is the only entry point that reads writer/config.json. Resolve the
    # roots once and export them, so every engine module loaded in-process and
    # every tool spawned as a subprocess resolves the same workspace.
    appconfig.export_environment()

    parser = build_parser()
    args = parser.parse_args(normalize_legacy_order(sys.argv[1:]))

    # Every command is a new session: discard any writer conversation history and
    # cached prompts left behind by an earlier command in this process, and drop
    # the LLM context so provider/model resolve afresh from book.json + .env.
    reset_writer_session()
    reset_chat_context()

    if not args.verb:
        parser.error(
            "a verb is required: python writer/tools/book.py <verb> <bookname> [args...]"
        )
    if not args.bookname:
        parser.error(
            f"'{args.verb}' requires a book name: "
            f"python writer/tools/book.py {args.verb} <bookname> [args...]"
        )

    try:
        bookname = validate_bookname(args.bookname)
        # A verb that creates a book also creates the workspace tree on a fresh
        # machine (workspaceStartPath may point at an empty folder).
        if args.verb in appconfig.CREATING_VERBS:
            appconfig.ensure_workspace()
        book_dir = appconfig.backlog_dir(bookname)

        # Treat 'refresh' as a modifier flag regardless of which positional
        # slot it lands in (objective, option, range, or extra).
        all_positional = [args.objective, args.option, args.range, *args.extra]
        if any(item and item.lower() == "refresh" for item in all_positional):
            args.refresh = True

        # Resolve form: positional slots take priority over the --type flag
        form = resolve_form([args.option, args.range], fallback=args.book_type)

        # Resolve gist: positional objective (when objective == 'gist' → use option),
        # else option itself if it's not a keyword, else --gist flag.
        gist: str | None = None
        if args.objective == "gist" and args.option:
            gist = args.option
        elif args.objective and args.objective not in {"gist", "build", "epic", "novel", "poetry", "refresh"} \
                and not (args.objective.isdecimal()):
            gist = args.objective
        gist = gist or args.gist

        # --- init (and alias backlog) ---
        if args.verb in {"init", "backlog"}:
            # Subcommand: 'idea' rewrites the gist with AI and stops.
            if args.objective == "idea":
                rewrite_gist_idea(bookname)
                return 0
            resolved_form = resolve_form([args.option, args.range], fallback=form)
            # Gist: first non-keyword positional argument wins
            resolved_gist = next(
                (v for v in (args.objective, args.option)
                 if v and v not in {"gist", "build", "epic", "novel", "poetry", "refresh"}),
                args.gist,
            )
            if args.refresh:
                # refresh → full bootstrap: gist.md + storyline.md + book.json
                create_backlog(bookname, resolved_gist, resolved_form, refresh=True)
            else:
                # no refresh → gist.md only
                create_gist(bookname, resolved_gist, resolved_form, refresh=False)
            return 0

        # --- layout / build ---
        if args.verb in {"build", "layout"}:
            count = resolve_count([args.objective, args.option, args.range])
            layout_form = resolve_form([args.range, args.option], fallback=form)
            if args.segment is not None and args.segment < 1:
                raise ValueError("--segment must be a positive integer")
            run_layout(book_dir, bookname, layout_form, count, gist,
                       segment_count=args.segment, language=args.language)
            return 0

        # --- all other pipeline verbs ---
        dispatch_workflow(args, bookname, book_dir)
        return 0

    except (FileExistsError, FileNotFoundError, RuntimeError, ValueError) as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
