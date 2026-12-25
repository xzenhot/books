#!/usr/bin/env python3
"""Enrich chapter model.json files with book-aware, variety-driven planning tags.

Usage:
    python writer/tools/enrich.py <bookname> <number|range|list|all|*>
    python writer/tools/enrich.py <bookname> --list-lenses

Two models are read for every enriched chapter:

1. the pipeline book model  workspaces/projects/<bookname>/pipeline/model.json      (context)
2. the chapter model        workspaces/projects/<bookname>/pipeline/chapters/<n>/model.json

The tool asks a local Ollama model for one additive patch that (a) fills empty
planning tags whose meaning is clear and (b) adds fresh angles, subject rotations,
story seeds, and sensory detail so neighbouring chapters stop repeating each other.
A per-chapter variation lens and a secondary twist are derived from the run seed, so
the same seed reproduces the same briefs, and every new suggestion is checked for
near-duplication against the material neighbouring chapters already hold.

Existing values are preserved; only validated additions are merged into model.json.
Original bytes are backed up to the chapter history directory before replacement.
chapter.md is never read or written.
"""

# Load the workspace .env and force UTF-8 output (see writer/tools/env.py).
import os as _os, sys as _sys
_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from env import bootstrap as _env_bootstrap  # noqa: E402
_env_bootstrap()
from argorder import normalize as _normalize_arg_order  # noqa: E402
import argparse
import copy
import json
import os
import re
import secrets
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

import notify
from segment_target import SegmentTarget, chapter_numbers, group_by_chapter, parse_target_spec
from chatmodel import anychat

REPO_ROOT = Path(__file__).resolve().parent.parent
BOOKS_ROOT = REPO_ROOT.parent
# The active form's template folder, resolved per book from the pipeline's own
# layout/ folder. The shared .framework/templates/backlog tree is no longer used.
_ACTIVE_DIR: Path | None = None
STYLE_BASE = REPO_ROOT / ".framework" / "editor" / "poetry" / "styles" / "pijush" / "style.md"

MODEL = "gemma4:latest"
TIMEOUT = 900
CONTEXT_WINDOW = 64000
DEFAULT_TEMPERATURE = 0.95
MAX_RETRIES = 3
MAX_REPAIRS = 2
DUPLICATE_THRESHOLD = 0.72
# Pipeline scaffolding writes models with platform newlines; match that convention.
NEWLINE = os.linesep
SIBLING_WINDOW = 3
POOL_LIMIT = 40
VERBOSE = False
DRY_RUN = False

# Variation lenses: every chapter is briefed with one primary direction plus one twist
# so a long book stops giving adjacent subjects the same treatment.
# Loaded per form from workspaces/projects/<bookname>/pipeline/layout/enrich-{novel|poetry}/.
LENSES: tuple = ()
TWISTS: tuple = ()
CREATIVE_REQUIRED: dict = {}
CREATIVE_OPTIONAL: dict = {}
CREATIVE_FIELDS: tuple = ()
ENRICH_SYSTEM_PROMPT: str = ""
ENRICH_USER_PROMPT_TEMPLATE: str = ""
REPAIR_PROMPT_TEMPLATE: str = ""
STYLE_REGENERATE_SYSTEM_PROMPT: str = ""


RUNTIME_KEYS = {"state", "status", "filter_history", "completed_date", "word_target", "enrich", "override"}
IDENTITY_KEYS = {"chapter_index", "name", "word_target", "level", "segment_count"}
PROTECTED_KEYS = RUNTIME_KEYS | IDENTITY_KEYS
URL_RE = re.compile(r"(?:https?://|www\.)\S+", re.IGNORECASE)
# Punctuation stripped from token edges. Letters are never used as separators, so Indic
# scripts (Bengali, Devanagari) tokenise on word boundaries instead of vowel signs.
PUNCTUATION = "!\"#$%&'()*+,-./:;<=>?@[]^_`{|}~।॥—“”‘’…"


def resolve_template_dir(form: str, layout_dir: Path) -> Path:
    """Resolve the template folder for a book form (novel or poetry).

    *layout_dir* is the book's own pipeline `layout/` folder — the sole source
    of enrich templates.
    """
    form = (form or "novel").strip().casefold()
    if form not in {"novel", "poetry"}:
        raise ValueError(f"Unsupported enrich form: {form!r}")
    return layout_dir / f"enrich-{form}"


def _load_text(filename: str) -> str:
    """Read a template text file, tolerating a UTF-8 BOM."""
    if _ACTIVE_DIR is None:
        raise FileNotFoundError("No layout directory resolved; load_templates() must run first.")
    path = _ACTIVE_DIR / filename
    if not path.is_file():
        raise FileNotFoundError(f"Missing enrich template: {path}")
    return path.read_text(encoding="utf-8-sig")


def _load_json(filename: str):
    """Read a template JSON file (tolerating a UTF-8 BOM)."""
    return json.loads(_load_text(filename))


def _render(template: str, **values) -> str:
    """Substitute `{name}` placeholders with values (safe for values containing braces)."""
    result = template
    for key, value in values.items():
        result = result.replace("{" + key + "}", str(value))
    return result


def load_templates(form: str, layout_dir: Path) -> None:
    """(Re)load every form-specific template into the module globals.

    Call once the book's form is known. Templates are read from the book's own
    pipeline `layout/` folder (passed as *layout_dir*), the sole source.
    """
    global _ACTIVE_DIR, LENSES, TWISTS
    global CREATIVE_REQUIRED, CREATIVE_OPTIONAL, CREATIVE_FIELDS
    global ENRICH_SYSTEM_PROMPT, ENRICH_USER_PROMPT_TEMPLATE
    global REPAIR_PROMPT_TEMPLATE, STYLE_REGENERATE_SYSTEM_PROMPT

    _ACTIVE_DIR = resolve_template_dir(form, layout_dir)
    print(f"Loading enrich templates for form '{form}' from {_ACTIVE_DIR} ...", flush=True)
    LENSES = tuple((name, guidance) for name, guidance in _load_json("lenses.json"))
    TWISTS = tuple(_load_json("twists.json"))
    _schema = _load_json("schema.json")
    CREATIVE_REQUIRED = _schema["creative_required"]
    CREATIVE_OPTIONAL = _schema["creative_optional"]
    CREATIVE_FIELDS = tuple(_schema["creative_fields"])
    ENRICH_SYSTEM_PROMPT = _load_text("enrich_system_prompt.md")
    ENRICH_USER_PROMPT_TEMPLATE = _load_text("enrich_user_prompt_template.md")
    REPAIR_PROMPT_TEMPLATE = _load_text("repair_prompt_template.md")
    STYLE_REGENERATE_SYSTEM_PROMPT = _load_text("style_regenerate_system_prompt.md")
    print(
        f"Loaded {len(LENSES)} lenses and {len(TWISTS)} twists "
        f"({len(CREATIVE_FIELDS)} creative fields).",
        flush=True,
    )


def vlog(*args):
    if VERBOSE:
        print("[v]", *args)


def reject_constant(value):
    raise ValueError(f"Nonstandard JSON value: {value}")


def read_model(path):
    """Read one chapter metadata file (tolerating a UTF-8 BOM) as a JSON object."""
    return json.loads(Path(path).read_text(encoding="utf-8-sig"), parse_constant=reject_constant)


def _chapter_file(chapter_dir):
    """Resolve a chapter's metadata file, preferring `chapter.json` over `model.json`."""
    chapter_dir = Path(chapter_dir)
    for name in ("chapter.json", "model.json"):
        candidate = chapter_dir / name
        if candidate.exists():
            return candidate
    return chapter_dir / "chapter.json"


def check_bookname(bookname):
    if not bookname.strip() or bookname in {".", ".."} or any(
        char in bookname for char in '/\\:<>"|?*'
    ):
        raise ValueError("Bookname must be a single pipeline folder name")
    return bookname


def resolve_chapters_root(bookname):
    """Resolve a book folder relative to this script's repository root."""
    chapters_root = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline" / "chapters"
    if not chapters_root.is_dir():
        raise ValueError(f"Chapters directory not found: {chapters_root}")
    return chapters_root


def resolve_layout_dir(bookname):
    """Resolve the book's own pipeline `layout/` template folder (mandatory).

    Returns the Path to `workspaces/projects/<bookname>/pipeline/layout/`. Raises
    ValueError when it is missing, since enrich templates are no longer read
    from the shared framework tree.
    """
    layout = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline" / "layout"
    if not layout.is_dir():
        raise ValueError(
            f"Pipeline layout folder not found: {layout}\n"
            "Run `/book {bookname} scaffold` to clone the layout templates first."
        )
    return layout


def load_book_model(bookname):
    """Read the pipeline book plan (book.json, falling back to model.json) that gives every chapter its context."""
    pipeline = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline"
    for name in ("book.json", "model.json"):
        book_file = pipeline / name
        if book_file.is_file():
            break
    else:
        raise ValueError(
            f"Book plan not found in {pipeline}. Run `/book {bookname} scaffold` first."
        )
    book = read_model(book_file)
    if not isinstance(book, dict) or not book:
        raise ValueError(f"Book model must be a nonempty JSON object: {book_file}")
    return book


def load_book_sources(bookname):
    """Read the author's declared world from the PIPELINE only.

    Returns ``(gist, storyline, override)``. These three files are the
    authoritative source of truth: `gist.md` + `storyline.md` supply WHAT the
    book is about, and `override.md` supplies HOW it is written (register,
    diction mix, craft rules, sample poems).

    The pipeline is a self-contained snapshot: `scaffold` copies all three from
    the backlog. Once the pipeline exists there is no going back — the backlog is
    never read here, not even as a fallback. A missing pipeline file means the
    scaffold did not copy it, and that is reported rather than silently patched
    from the backlog, because a stale backlog must never override live pipeline
    state.
    """
    pipeline = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline"
    resolved = {"gist.md": "", "storyline.md": "", "override.md": ""}
    missing = []
    for name in resolved:
        src = pipeline / name
        if not src.is_file():
            missing.append(name)
            continue
        text = src.read_text(encoding="utf-8-sig").strip()
        # A scaffold stub carries no author instruction; treat it as absent so the
        # caller can fall back to the storyline's register explicitly.
        if name == "override.md" and text.lower().startswith("no transform required"):
            continue
        resolved[name] = text

    if missing:
        vlog(f"[sources] pipeline is missing {', '.join(missing)} — "
             "re-run `/book scaffold <bookname>` to snapshot them from the backlog")
    return resolved["gist.md"], resolved["storyline.md"], resolved["override.md"]


def resolve_book_form(bookname):
    """Read the book's form from workspaces/projects/<bookname>/pipeline/book.json.

    Falls back to the legacy `model.json` only when `book.json` is absent, so the
    form is always taken from the canonical book plan.
    """
    book = load_book_model(bookname)
    form = book.get("form")
    if not form:
        form = "novel"
    return str(form)


# --- Form-aware segmentation -----------------------------------------------
# Poetry segment counts come from each chapter's explicit plan. A novel chapter
# targets a large word count, so it is split into several continuous segments,
# each carrying its own segment.json and per-segment creative angle.
WORDS_PER_SEGMENT = 1000   # rough words each novel segment is expected to carry
MIN_SEGMENTS = 5
MAX_SEGMENTS = 10


def segment_count_for(chapter):
    """Resolve the segment count for this chapter.

    Poetry uses the explicit per-chapter `segment_count`, defaulting to one for
    legacy plans. Novel segmentation remains based on the chapter's target size.
    """
    if chapter.get("form") == "poetry":
        count = chapter.get("segment_count", 1)
        if type(count) is not int or count < 1:
            raise ValueError("Poetry segment_count must be a positive integer")
        return count
    word_target = chapter.get("word_target")
    if isinstance(word_target, (int, float)) and word_target > 0:
        raw = int(word_target) / WORDS_PER_SEGMENT
    else:
        summary = str(chapter.get("chapter_summary", ""))
        raw = max(1, len(summary.split()) / 40)
    count = int(round(raw))
    return max(MIN_SEGMENTS, min(MAX_SEGMENTS, count))


def build_segment_model(chapter, segment_index, total):
    """One segment.json dict: chapter details + summary + per-segment word target."""
    word_target = chapter.get("word_target")
    if isinstance(word_target, (int, float)) and word_target > 0:
        per_segment = max(1, -(-int(word_target) // total))
    else:
        per_segment = WORDS_PER_SEGMENT
    return {
        "level": "segment",
        "segment_index": segment_index,
        "total_segments": total,
        "chapter_index": chapter.get("chapter_index"),
        "name": chapter.get("name"),
        "chapter_title": chapter.get("chapter_title"),
        "chapter_summary": chapter.get("chapter_summary", ""),
        "word_target": per_segment,
        "state": "enriched",
    }


def build_poetry_segment_model(chapter, segment, segment_index, total):
    """Build a segment.json from a validated poetry segment plan."""
    return {
        **copy.deepcopy(segment),
        "level": "segment",
        "state": "enriched",
        "chapter_index": chapter.get("chapter_index"),
        "segment_index": segment_index,
        "total_segments": total,
    }


def _segment_enrichment(creative, index, total=None):
    """Build a per-segment enrichment profile from the chapter's creative block.

    Each segment gets one entry cycled from **every** creative field (not just a
    single angle), plus the chapter's shared ``variety_note``, so every segment
    carries a complete fused creative direction of its own.

    Cycling is only meaningful when the pool can distinguish the segments. When
    ``total`` is given and a field holds fewer entries than there are segments,
    that field is **omitted** rather than repeated: a 2-item pool over 8 segments
    would otherwise instruct four segments to open identically. The author's
    override (segment rotation) governs shape in that case.

    *index* is 1-based. ``creative`` may be None or a non-dict; missing fields are
    skipped, and a field with no usable entries is omitted.
    """
    creative = creative if isinstance(creative, dict) else {}
    enrichment: dict[str, object] = {"status": "enriched"}
    for field, key in (
        ("angles", "angle"),
        ("story_options", "story_option"),
        ("subject_rotations", "subject_rotation"),
        ("sensory_details", "sensory_detail"),
        ("research_questions", "research_question"),
        ("structural_variants", "structural_variant"),
    ):
        values = [v for v in creative.get(field, []) if isinstance(v, str) and v.strip()]
        if not values:
            continue
        if total is not None and len(values) < total:
            # Too few distinct entries to differentiate every segment; repeating
            # one would make the segments converge instead of vary.
            continue
        enrichment[key] = values[(index - 1) % len(values)]
    variety_note = flatten_entry(creative.get("variety_note"))
    if variety_note:
        enrichment["variety_note"] = variety_note
    return enrichment


def _atomic_write_json(path, data):
    """Write a JSON file atomically (temp file + rename)."""
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False)
    encoded = (text.replace("\n", NEWLINE) + NEWLINE).encode("utf-8")
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".seg-", suffix=".tmp", delete=False) as stream:
            temporary = Path(stream.name)
            stream.write(encoded)
        os.replace(temporary, path)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()


def ensure_segments(chapter_dir, chapter, form, selected_segments=None):
    """Split a chapter into its form's segments and write/enrich each segment.json.

    - **Poetry** — materialize the explicit segment plan in `chapter.json`; each
      `segments/<n>/segment.json` is enriched with a per-segment creative profile
      (one entry cycled from every `creative_enrichment` field, plus the chapter's
      `variety_note`) so each segment carries the full fused direction.
    - **Novel** — 5–10 continuous segments derived from the chapter's word target
      (falling back to its summary). Each segment is written to
      `segments/<n>/segment.json` carrying the chapter's details, summary, and its
      own `word_target`, then enriched with a per-segment creative angle cycled
      from the chapter's `creative_enrichment.angles`.

    ``selected_segments`` (optional) limits enrichment to a subset of 1-based
    segment indices — the float-target case (``3.2``). When ``None``, every
    segment is enriched.

    Returns the list of segment models written.
    """
    chapter_dir = Path(chapter_dir)
    if form == "poetry":
        segment_plans = chapter.get("segments")
        total = segment_count_for({**chapter, "form": form})
        if not isinstance(segment_plans, list) or len(segment_plans) != total:
            raise ValueError(
                f"Poetry chapter {chapter.get('chapter_index')} needs exactly "
                f"{total} enriched segment records"
            )
        creative = chapter.get("creative_enrichment")
        creative = creative if isinstance(creative, dict) else {}
        indices = list(range(1, total + 1)) if selected_segments is None \
            else sorted(i for i in selected_segments if 1 <= i <= total)
        if not indices:
            raise ValueError(f"No valid segments selected for poetry chapter {chapter.get('chapter_index')}")
        records = []
        for i in indices:
            segment_plan = segment_plans[i - 1]
            if not isinstance(segment_plan, dict):
                raise ValueError(f"Poetry segment {i} must be a JSON object")
            segment_dir = chapter_dir / "segments" / str(i)
            segment_dir.mkdir(parents=True, exist_ok=True)
            segment_model_path = segment_dir / "segment.json"
            generated = build_poetry_segment_model(chapter, segment_plan, i, total)
            segment_enrichment = _segment_enrichment(creative, i, total)
            if segment_enrichment:
                generated["segment_enrichment"] = segment_enrichment
            if segment_model_path.exists():
                existing = _read_segment_json(segment_model_path)
                existing.update(generated)
                generated = existing
            _atomic_write_json(segment_model_path, generated)
            records.append(generated)
        return records
    if form != "novel":
        raise ValueError(f"Unsupported enrichment form: {form!r}")

    total = segment_count_for(chapter)
    creative = chapter.get("creative_enrichment")
    creative = creative if isinstance(creative, dict) else {}
    angles = [a for a in creative.get("angles", []) if isinstance(a, str) and a.strip()]
    indices = list(range(1, total + 1)) if selected_segments is None \
        else sorted(i for i in selected_segments if 1 <= i <= total)
    if not indices:
        raise ValueError(f"No valid segments selected for novel chapter {chapter.get('chapter_index')}")
    records = []
    for i in indices:
        seg_dir = chapter_dir / "segments" / str(i)
        seg_model = build_segment_model(chapter, i, total)
        if angles:
            seg_model["segment_enrichment"] = {
                "angle": angles[(i - 1) % len(angles)],
                "status": "enriched",
            }
        _atomic_write_json(seg_dir / "segment.json", seg_model)
        records.append(seg_model)
    return records


def _read_segment_json(path):
    """Read an existing segment model while rejecting invalid JSON values."""
    return json.loads(Path(path).read_text(encoding="utf-8-sig"), parse_constant=reject_constant)


def resolve_model(bookname):
    """Resolve the Ollama model name from the pipeline book plan.

    `book.json` is authoritative — it is the plan every agent reads. A stale
    `progress.json` cached by an earlier run must never override the plan, so it
    is not consulted. If no model is declared, raises ValueError — the engine
    never assumes a model. A `--model` CLI override is resolved by the caller
    before this function.
    """
    pipeline = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline"
    f = pipeline / "book.json"
    if f.is_file():
        try:
            data = json.loads(f.read_text(encoding="utf-8-sig"))
        except (json.JSONDecodeError, OSError):
            data = {}
        model = data.get("model")
        if isinstance(model, str) and model.strip():
            return model.strip()
    raise ValueError(
        f"No model declared for '{bookname}'. Set 'model' in "
        f"{pipeline / 'book.json'} (or pass --model) before enriching."
    )


def regenerate_style_md(bookname, book, model_name=None, chat_context=None):
    """Ensure the pipeline style.md exists and regenerate it from the current book.

    Mirrors the quality/enrich agents' style-reference step. The rewrite is driven
    by an Ollama call, not deterministic string replacement: the model re-grounds
    the style document's subject matter to this book's summary and topics, removing
    any prior/foreign narrative (e.g. a Behula template) and re-rooting the persona,
    examples, and topic list in the current book. On any model failure the existing
    (or freshly seeded) style.md is left intact.

    ``model_name`` is the resolved generation model; when absent it is resolved via
    ``resolve_model`` (which raises if no model is declared, so the agent stops
    before making any Ollama call).
    """
    pipeline = BOOKS_ROOT / "workspaces" / "projects" / check_bookname(bookname) / "pipeline"
    style_file = pipeline / "style.md"

    # Ensure the base exists (copy the template if missing).
    if not style_file.exists():
        if not STYLE_BASE.is_file():
            return None
        style_file.write_text(STYLE_BASE.read_text(encoding="utf-8"), encoding="utf-8")
        vlog(f"style.md seeded from template -> {style_file}")

    current = style_file.read_text(encoding="utf-8")
    title = book.get("book_long_title") or book.get("book_name") or bookname
    summary = book.get("book_summary", "")
    chapters = book.get("chapters") or []
    topics = [
        f"{ch.get('chapter_index')}. {ch.get('chapter_title') or ch.get('name')}"
        for ch in chapters
        if isinstance(ch, dict) and (ch.get("chapter_title") or ch.get("name"))
    ]

    prompt = (
        "Regenerate the style document below so its subject matter is grounded in "
        "THIS book, removing any prior or foreign narrative (e.g. Behula, Lakhindar, "
        "a bamboo raft, a wedding chamber) and re-rooting the persona, examples, and "
        "topic list in the current book.\n\n"
        f"BOOK TITLE: {title}\n\n"
        f"BOOK SUMMARY:\n{clip(summary, 2000)}\n\n"
        f"BOOK TOPICS:\n" + "\n".join(topics) + "\n\n"
        "CURRENT STYLE DOCUMENT:\n" + current + "\n\n"
        "Return the full rewritten style document as Markdown only."
    )

    if model_name is None:
        model_name = resolve_model(bookname)

    for attempt in range(1, MAX_RETRIES + 1):
        try:
            raw = run_ollama(
                prompt,
                secrets.randbelow(2**31) + attempt,
                0.5,
                model_name,
                system=STYLE_REGENERATE_SYSTEM_PROMPT,
                format_json=False,
                chat_context=chat_context,
            )
            regenerated = (raw or "").strip()
            if regenerated and len(regenerated) > 200:
                style_file.write_text(regenerated + "\n", encoding="utf-8")
                vlog(f"style.md regenerated via Ollama -> {style_file}")
                return style_file
            raise ValueError("Ollama returned an empty or too-short style document")
        except (RuntimeError, ValueError) as exc:
            vlog(f"style regeneration attempt {attempt}/{MAX_RETRIES} failed: {exc}")

    # Fall back: keep the existing (or seeded) style.md unchanged.
    vlog("style regeneration failed; keeping existing style.md")
    return style_file


def parse_targets(value, chapters_root=None):
    """Parse a chapter/segment target spec into an ordered ``SegmentTarget`` list.

    Accepts ``all``/``*``, chapter numbers (``3``), float-segment forms
    (``3.2`` = chapter 3 segment 2), ranges (``3-5``, ``3.2-3.5``), and lists
    (``3.2,4.1``).
    """
    return parse_target_spec(value, chapters_root)


def parse_chapter_input(value, chapters_root=None):
    """Backward-compatible chapter-only resolver (flattens segment targets)."""
    return chapter_numbers(parse_targets(value, chapters_root))


def empty(value):
    return value is None or (isinstance(value, str) and not value.strip()) or value == [] or value == {}


def clip(value, limit):
    text = " ".join(str(value).split())
    return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"


def book_digest(book):
    """Prompt-sized view of the book model (never the whole 60-chapter plan)."""
    digest = {}
    for key in ("book_name", "book_long_title", "form", "language", "register", "generic",
                "era", "target_audience", "gist", "book_summary", "chapter_count", "word_target"):
        value = book.get(key)
        if not empty(value):
            digest[key] = clip(value, 1400)
    for key in ("themes", "quality", "reference", "index"):
        value = book.get(key)
        if not empty(value):
            digest[key] = Path(str(value)).name
    vocabulary = book.get("sacred_vocabulary")
    if isinstance(vocabulary, dict) and vocabulary:
        digest["sacred_vocabulary"] = vocabulary
    guide = book.get("translation_guide")
    if isinstance(guide, dict) and guide:
        digest["translation_guide_sample"] = dict(list(guide.items())[:8])
    return digest


def creative_strings(model):
    """Every creative suggestion a chapter model already holds."""
    creative = model.get("creative_enrichment") if isinstance(model, dict) else None
    if not isinstance(creative, dict):
        return []
    found = []
    for field in CREATIVE_FIELDS:
        values = creative.get(field)
        if isinstance(values, list):
            found.extend(value for value in values if isinstance(value, str) and value.strip())
    return found


def chapter_arc(book):
    chapters = book.get("chapters")
    if not isinstance(chapters, list):
        return []
    return [
        {"chapter_index": entry.get("chapter_index"), "chapter_title": entry.get("chapter_title", "")}
        for entry in chapters
        if isinstance(entry, dict)
    ]


def neighbour_context(book, models, index):
    """What nearby chapters cover, plus every suggestion the book has already spent."""
    neighbours = []
    pool = []
    for entry in chapter_arc(book):
        number = entry.get("chapter_index")
        if not isinstance(number, int) or number == index or abs(number - index) > SIBLING_WINDOW:
            continue
        used = [clip(value, 160) for value in creative_strings(models.get(number, {}))]
        summarised = models.get(number, {}).get("chapter_summary") or entry.get("chapter_summary") or ""
        neighbours.append({
            "chapter_index": number,
            "chapter_title": entry.get("chapter_title", ""),
            "chapter_summary": clip(summarised, 200),
            "suggestions_already_used": used[:6],
        })
        pool.extend(used)
    return neighbours, pool


def _stream(seed, salt, size):
    """Deterministic splitmix64 index so one run seed reproduces the same briefs."""
    mixed = (seed + salt * 0x9E3779B97F4A7C15) & 0xFFFFFFFFFFFFFFFF
    mixed = ((mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9) & 0xFFFFFFFFFFFFFFFF
    mixed = ((mixed ^ (mixed >> 27)) * 0x94D049BB133111EB) & 0xFFFFFFFFFFFFFFFF
    mixed ^= mixed >> 31
    return mixed % size


def forced_lens(name):
    """Resolve a lens by name (case-insensitive) for --lens."""
    wanted = name.strip().casefold()
    for lens in LENSES:
        if lens[0] == wanted:
            return lens
    raise ValueError(f"Unknown lens '{name}'. Use --list-lenses to see the options.")


def lens_order(run_seed):
    """Seeded permutation of every lens index (Fisher-Yates over a splitmix64 stream)."""
    order = list(range(len(LENSES)))
    state = run_seed & 0xFFFFFFFFFFFFFFFF
    for position in range(len(order) - 1, 0, -1):
        state = (state * 6364136223846793005 + 1442695040888963407) & 0xFFFFFFFFFFFFFFFF
        swap = (state >> 33) % (position + 1)
        order[position], order[swap] = order[swap], order[position]
    return order


def lens_for(run_seed, index):
    """Give every lens once per block of chapters, and never repeat a neighbour's lens."""
    size = len(LENSES)
    block = (index - 1) // size
    order = lens_order(run_seed + block)
    if block:
        previous_last = lens_order(run_seed + block - 1)[size - 1]
        if order[0] == previous_last:
            order[0], order[1] = order[1], order[0]
    return LENSES[order[(index - 1) % size]]


def pick_twist(chapter_seed):
    return TWISTS[_stream(chapter_seed, 2, len(TWISTS))]


def tokens(text):
    """Content words of a string; safe for Indic scripts (never splits vowel signs)."""
    found = set()
    for raw in str(text).split():
        word = raw.strip(PUNCTUATION).casefold()
        if len(word) > 2:
            found.add(word)
    return found


def similarity(candidate, existing):
    """Jaccard overlap of content words; cheap near-duplicate detection."""
    left, right = tokens(candidate), tokens(existing)
    if not left or not right:
        return 0.0
    return len(left & right) / len(left | right)


def select_novel(values, pool, threshold=DUPLICATE_THRESHOLD):
    """Drop near-duplicates of the pool and keep the rest in their original order.

    A dropped duplicate is never replaced by a weaker one, so a field may end up with
    fewer entries than the model supplied. A field is never emptied completely: its
    least repetitive entry is always retained.
    """
    scored = []
    for position, value in enumerate(values):
        worst = max((similarity(value, other) for other in pool), default=0.0)
        scored.append((worst, position, value))
    ranked = sorted(scored, key=lambda item: (item[0], item[1]))
    kept = [item for item in ranked if item[0] < threshold]
    if not kept and ranked:
        kept = [ranked[0]]
    kept_positions = {item[1] for item in kept}
    kept.sort(key=lambda item: item[1])
    dropped = [item[2] for item in ranked if item[1] not in kept_positions]
    return [item[2] for item in kept], dropped


def merge_gaps(current, patch, path=()):
    """Fill gaps recursively; preserve populated values, runtime state, and identity."""
    if isinstance(current, dict) and isinstance(patch, dict):
        result = copy.deepcopy(current)
        for key, value in patch.items():
            # Runtime ownership and chapter identity cannot be fabricated by this tool.
            if key in RUNTIME_KEYS:
                continue
            if not path and key in IDENTITY_KEYS:
                continue
            if key not in result:
                if not empty(value):
                    result[key] = copy.deepcopy(value)
            else:
                result[key] = merge_gaps(result[key], value, path + (key,))
        return result
    if path[:1] == ("creative_enrichment",) and isinstance(current, list) and isinstance(patch, list):
        return copy.deepcopy(current + [value for value in patch if value not in current])
    if empty(current) and not empty(patch):
        if current is not None and not isinstance(patch, type(current)):
            return copy.deepcopy(current)
        return copy.deepcopy(patch)
    return copy.deepcopy(current)


def trim_patch(patch, chapter, form=None):
    """Drop keys this tool may never write, and any tag the chapter has already filled."""
    cleaned = {key: value for key, value in patch.items() if key not in PROTECTED_KEYS}
    if form != "poetry" or not empty(chapter.get("segments")):
        cleaned.pop("segments", None)
    for key in ("chapter_title", "chapter_summary"):
        if not empty(chapter.get(key)):
            cleaned.pop(key, None)
    if not empty(chapter.get("further_references")):
        cleaned.pop("further_references", None)
    return cleaned


def validate_poetry_segments(segments, expected_count, word_target):
    """Require a complete ordered segment plan with the chapter's per-segment target."""
    if not isinstance(segments, list) or len(segments) != expected_count:
        raise ValueError(f"segments must contain exactly {expected_count} objects")
    if type(word_target) is not int or word_target < 1:
        raise ValueError("chapter word_target must be a positive integer")
    required = ("segment_index", "name", "word_target", "segment_title",
                "segment_summary", "further_references")
    for index, segment in enumerate(segments, 1):
        if not isinstance(segment, dict):
            raise ValueError(f"segments[{index}] must be an object")
        missing = [key for key in required if key not in segment]
        if missing:
            raise ValueError(f"segments[{index}] is missing: {', '.join(missing)}")
        if type(segment["segment_index"]) is not int or segment["segment_index"] != index:
            raise ValueError(f"segments[{index}].segment_index must be {index}")
        if segment["name"] != str(index):
            raise ValueError(f"segments[{index}].name must be '{index}'")
        if type(segment["word_target"]) is not int or segment["word_target"] != word_target:
            raise ValueError(
                f"segments[{index}].word_target must match chapter word_target "
                f"({word_target})"
            )
        for key in ("segment_title", "segment_summary"):
            if not isinstance(segment[key], str) or not segment[key].strip():
                raise ValueError(f"segments[{index}].{key} must be a non-empty string")
        if not isinstance(segment["further_references"], list):
            raise ValueError(f"segments[{index}].further_references must be a list")
        problems = []
        normalized = normalize_references(segment["further_references"], problems)
        if problems:
            raise ValueError(f"segments[{index}]: {'; '.join(problems)}")
        segment["further_references"] = normalized or []


def flatten_entry(value):
    """Turn one model-supplied entry into a single readable string.

    Local models often answer a structured request with an object (setting, desire,
    obstacle, turn). Downstream writers read plain strings, so structure is flattened to
    text instead of being rejected.
    """
    if isinstance(value, str):
        return value.strip()
    if isinstance(value, dict):
        parts = []
        for key, item in value.items():
            if isinstance(item, str) and item.strip():
                parts.append(f"{key}: {item.strip()}")
            elif isinstance(item, bool):
                parts.append(f"{key}: {item}")
            elif isinstance(item, (int, float)):
                parts.append(f"{key}: {item}")
            elif isinstance(item, list):
                nested = "; ".join(str(part).strip() for part in item if isinstance(part, str) and part.strip())
                if nested:
                    parts.append(f"{key}: {nested}")
        return ", ".join(parts)
    return ""


def check_string_list(values, label, minimum, problems, required=True):
    if values is None and not required:
        return
    if not isinstance(values, list):
        problems.append(f"{label} must be a list of at least {minimum} strings")
        return
    cleaned = [flatten_entry(value) for value in values]
    cleaned = [value for value in cleaned if value]
    if len(cleaned) < minimum:
        problems.append(f"{label} needs at least {minimum} usable entries (got {len(cleaned)})")
        return
    if len(set(cleaned)) != len(cleaned):
        problems.append(f"{label} entries must be distinct")
        return
    values[:] = cleaned


def normalize_references(value, problems):
    """Canonicalise further_references; strip link-like text, never keep a URL."""
    if not isinstance(value, list):
        problems.append("further_references must be a list of reference topics")
        return None
    normalized = []
    for position, entry in enumerate(value, 1):
        if isinstance(entry, str):
            topic = entry
        elif isinstance(entry, dict):
            unexpected = set(entry) - {"no", "reference", "weblink"}
            if unexpected:
                problems.append(f"further_references[{position}] has unsupported keys: {sorted(unexpected)}")
            topic = str(entry.get("reference", ""))
        else:
            problems.append(f"further_references[{position}] must be a topic string or an object")
            continue
        topic = URL_RE.sub("", topic).strip()
        if not topic:
            problems.append(f"further_references[{position}] needs a reference topic")
            continue
        normalized.append({"no": str(len(normalized) + 1), "reference": topic, "weblink": ""})
    return normalized or None


def fold_creative_keys(patch):
    """Fold model-invented top-level creative keys back into creative_enrichment.

    Local models sometimes answer with e.g. "structural_variants_for_the_chapter" at the
    top level. Those values belong under creative_enrichment, so they are merged there
    instead of being stored as oddly named standalone tags.
    """
    creative = patch.get("creative_enrichment")
    creative = creative if isinstance(creative, dict) else {}
    for key in list(patch):
        if key == "creative_enrichment" or key in PROTECTED_KEYS:
            continue
        normalized = re.sub(r"[^a-z]", "", key.casefold())
        for field in CREATIVE_FIELDS + ("variety_note",):
            if field.replace("_", "") not in normalized:
                continue
            value = patch.pop(key)
            if field == "variety_note":
                if not flatten_entry(creative.get(field)) and flatten_entry(value):
                    creative[field] = flatten_entry(value)
            else:
                entries = value if isinstance(value, list) else [value]
                existing = creative.get(field)
                existing = list(existing) if isinstance(existing, list) else []
                existing.extend(entry for entry in (flatten_entry(item) for item in entries) if entry)
                creative[field] = existing
            break
    if creative:
        patch["creative_enrichment"] = creative
    return patch


def validate_patch(raw):
    try:
        patch = json.loads(raw, parse_constant=reject_constant)
    except (ValueError, json.JSONDecodeError) as error:
        raise ValueError(f"response was not valid JSON ({error})")
    if not isinstance(patch, dict) or not patch:
        raise ValueError("response must be one nonempty JSON object")
    patch = fold_creative_keys(patch)
    problems = []
    creative = patch.get("creative_enrichment")
    if not isinstance(creative, dict):
        problems.append("creative_enrichment must be an object")
        creative = {}
    for field, minimum in CREATIVE_REQUIRED.items():
        check_string_list(creative.get(field), f"creative_enrichment.{field}", minimum, problems)
    for field, minimum in CREATIVE_OPTIONAL.items():
        if field in creative:
            check_string_list(creative.get(field), f"creative_enrichment.{field}", minimum, problems, required=False)
    variety_note = flatten_entry(creative.get("variety_note"))
    if not variety_note:
        problems.append("creative_enrichment.variety_note must be a nonempty sentence")
    else:
        creative["variety_note"] = variety_note
    if "further_references" in patch:
        normalized = normalize_references(patch["further_references"], problems)
        if normalized is None:
            patch.pop("further_references", None)
        else:
            patch["further_references"] = normalized
    if problems:
        raise ValueError("; ".join(problems))
    patch["creative_enrichment"] = creative
    return patch


def enforce_novelty(patch, chapter, pool):
    """Drop suggestions that near-duplicate this chapter's own or a neighbour's material."""
    creative = patch.get("creative_enrichment")
    if not isinstance(creative, dict):
        return patch, []
    existing = chapter.get("creative_enrichment")
    existing = existing if isinstance(existing, dict) else {}
    dropped = []
    for field in CREATIVE_REQUIRED:
        values = creative.get(field)
        if not isinstance(values, list):
            continue
        own = existing.get(field)
        own = [value for value in own if isinstance(value, str)] if isinstance(own, list) else []
        creative[field], rejected = select_novel(values, own + pool)
        dropped.extend(f"{field}: {value}" for value in rejected)
    patch["creative_enrichment"] = creative
    return patch, dropped


def describe_additions(before, after):
    """Human-readable list of what the merge actually added."""
    added = []
    for key, value in after.items():
        if key not in before:
            added.append(key)
        elif key == "creative_enrichment" and isinstance(value, dict):
            previous = before.get("creative_enrichment")
            previous = previous if isinstance(previous, dict) else {}
            for field, entries in value.items():
                if isinstance(entries, list):
                    old = previous.get(field)
                    gained = len(entries) - (len(old) if isinstance(old, list) else 0)
                    if gained > 0:
                        added.append(f"creative_enrichment.{field}(+{gained})")
                elif field not in previous:
                    added.append(f"creative_enrichment.{field}")
        elif empty(before.get(key)) and not empty(value):
            added.append(key)
    return ", ".join(added) if added else "nothing"


def _flatten_markdown(value, title: str) -> str:
    """Render a JSON value as readable Markdown via the shared flatten routine.

    Reuses ``writer/tools/flatten.py`` so the enrich prompt presents its inputs the same
    human-readable way the writer's ``context.md`` does (headings, inline
    scalars, bullet lists, "Item N" sub-sections) instead of raw JSON.
    """
    import flatten as flatten_module
    return flatten_module.flatten_json_to_markdown(value, title=title)


def build_prompt(book_context, chapter, neighbours, arc, pool, lens, twist, seed,
                 sources="", voice=""):
    return _render(
        ENRICH_USER_PROMPT_TEMPLATE,
        book_context=_flatten_markdown(book_context, "Book context"),
        sources=sources or "(no gist.md / storyline.md found)",
        voice=voice or "(no override.md found — fall back to the storyline's register)",
        arc=_flatten_markdown(arc, "Book arc"),
        neighbours=_flatten_markdown(neighbours, "Neighbouring chapters"),
        pool=_flatten_markdown(pool[:POOL_LIMIT], "Suggestions already used"),
        chapter=_flatten_markdown(chapter, "Chapter model"),
        seed=seed,
        lens_name=lens[0],
        lens_guidance=lens[1],
        twist=twist,
    )


def repair_prompt(previous, problems):
    return _render(
        REPAIR_PROMPT_TEMPLATE,
        problems=problems,
        previous=clip(previous, 4000),
    )


def run_ollama(prompt, seed, temperature, model_name, system=None, format_json=True,
               chat_context=None):
    """Send one completion request through the shared transport.

    The caller keeps every sampling decision (seed, temperature, JSON mode); the
    HTTP call, retry back-off and error mapping live in ``chatmodel.anychat``.
    """
    options = anychat.Options(
        model=model_name,
        temperature=temperature,
        top_p=0.95,
        top_k=60,
        repeat_penalty=1.12,
        num_ctx=CONTEXT_WINDOW,
        seed=seed,
        json_format=format_json,
        timeout=TIMEOUT,
        retries=MAX_RETRIES - 1,
        retry_delay=5.0,
    )
    vlog(f"[ollama] model={model_name} seed={seed} temperature={temperature} "
         f"prompt={len(prompt)} chars")
    if chat_context is not None:
        return chat_context.generate(
            prompt, system=system if system is not None else ENRICH_SYSTEM_PROMPT,
            options=options,
        )
    return anychat.generate(
        prompt, system=system if system is not None else ENRICH_SYSTEM_PROMPT,
        options=options,
    )


def request_patch(prompt, seed, temperature, model_name, segment_count=None,
                  word_target=None, chat_context=None):
    """Ask for a patch, and give the model a couple of chances to repair a bad reply."""
    reply = None
    last_error = None
    for attempt in range(MAX_REPAIRS + 1):
        ask = prompt if reply is None else repair_prompt(reply, last_error)
        reply = run_ollama(ask, seed + attempt, temperature, model_name,
                           chat_context=chat_context)
        try:
            patch = validate_patch(reply)
            if segment_count is not None:
                validate_poetry_segments(patch.get("segments"), segment_count,
                                         word_target)
            return patch
        except ValueError as error:
            last_error = str(error)
            vlog(f"patch rejected ({attempt + 1}): {last_error}")
    raise ValueError(f"model returned no usable patch: {last_error}")


def _show_request(index, model_name, temperature, prompt):
    """Print one complete request (system + user prompt) for ``--show-prompt`` mode.

    Echoes the prompt only when the caller asked for it, matching the write
    command's ``-p`` output so both forms report the same way.
    """
    system = ENRICH_SYSTEM_PROMPT
    print(f"\n[{index}] ============ COMPLETE REQUEST (enrich) ============")
    print(f"[{index}] model      = {model_name}")
    print(f"[{index}] num_ctx    = {CONTEXT_WINDOW}")
    print(f"[{index}] temperature= {temperature}")
    print(f"[{index}] top_p      = 0.95")
    print(f"[{index}] think      = False, stream = False, format = json")
    print(f"\n[{index}] ----- SYSTEM PROMPT ({len(system)} chars) -----")
    print(system)
    print(f"[{index}] ----- END SYSTEM PROMPT -----")
    print(f"\n[{index}] ----- PROMPT ({len(prompt)} chars) -----")
    print(prompt)
    print(f"[{index}] ----- END PROMPT -----")
    print(f"[{index}] ============ END REQUEST ============\n")


def enrich_chapter(model_file, book, models, show_prompt=False, seed=None, lens_name=None,
                   temperature=DEFAULT_TEMPERATURE, model_name=MODEL, sources="", voice="",
                   selected_segments=None, chat_context=None):
    """Enrich one chapter model.json in place and return a short result record.

    *sources* is the author's declared subject world (gist.md + storyline.md) and
    is the only permissible source of subject matter — passed into the prompt
    verbatim so the tool never researches or invents its own material.

    *voice* is the author's override.md: the mandated register, diction mix and
    craft rules. It governs *how* the enrichment is phrased, while *sources*
    governs *what* it is about. Omitting it let enrich contradict the author's
    declared voice.
    """
    model_file = Path(model_file)
    original = model_file.read_bytes()
    chapter = json.loads(original.decode("utf-8-sig"), parse_constant=reject_constant)
    if not isinstance(chapter, dict) or not chapter:
        raise ValueError("Chapter model must be a nonempty JSON object")
    index = chapter.get("chapter_index")
    if not isinstance(index, int):
        raise ValueError("Chapter model needs an integer chapter_index")
    # Recreate the creative_enrichment tag fresh on every enrich run — never
    # carry older enrichment context forward into the merged chapter.json.
    chapter.pop("creative_enrichment", None)

    run_seed = secrets.randbelow(2**31) if seed is None else seed
    chapter_seed = (run_seed * 1_000_003 + index) % (2**31)
    lens = forced_lens(lens_name) if lens_name else lens_for(run_seed, index)
    twist = pick_twist(chapter_seed)
    neighbours, pool = neighbour_context(book, models, index)
    prompt = build_prompt(book_digest(book), chapter, neighbours, chapter_arc(book), pool,
                          lens, twist, chapter_seed, sources=sources, voice=voice)
    if show_prompt:
        _show_request(index, model_name, temperature, prompt)

    form = book.get("form")
    expected_segments = None
    if form == "poetry" and empty(chapter.get("segments")):
        expected_segments = segment_count_for({**chapter, "form": form})
    patch = request_patch(
        prompt, chapter_seed, temperature, model_name,
        segment_count=expected_segments,
        word_target=chapter.get("word_target"),
        chat_context=chat_context,
    )
    patch = trim_patch(patch, chapter, form=form)
    patch, dropped = enforce_novelty(patch, chapter, pool)
    merged = merge_gaps(chapter, patch)
    additions = describe_additions(chapter, merged)
    title = chapter.get("chapter_title") or chapter.get("name") or str(index)
    record = {"index": index, "title": title, "lens": lens[0], "twist": twist,
              "added": additions, "dropped": len(dropped), "written": False,
              "segments": 0}
    if merged == chapter:
        print(f"[{index}] {title} — nothing new to add.")
        return record
    if DRY_RUN:
        print(f"[{index}] {title} — DRY RUN would add: {additions}")
        return record

    # Poetry materializes its generated segment plan; novels keep the existing
    # word-target-based continuous segmentation. A partial (float-segment) target
    # limits the segment.json writes to the selected indices while still
    # enriching the chapter-level creative block once.
    segment_models = ensure_segments(model_file.parent, merged, form,
                                     selected_segments=selected_segments)
    if form == "poetry":
        record["segments"] = len(segment_models)
    elif segment_models:
        record["segments"] = len(segment_models)
        # Preserve every segment index in the chapter model (a partial enrich
        # must not shrink the plan to the selected subset).
        merged["segments"] = list(range(1, segment_count_for(merged) + 1))
    else:
        merged["segments"] = [1]

    text = json.dumps(merged, ensure_ascii=False, indent=2, allow_nan=False)
    encoded = (text.replace("\n", NEWLINE) + NEWLINE).encode("utf-8")
    if model_file.read_bytes() != original:
        raise RuntimeError("Model changed during generation; refusing to overwrite concurrent edits")
    history = model_file.parent / "history"
    history.mkdir(exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    backup = history / f"model_enrich_{stamp}_{secrets.token_hex(4)}.json"
    with backup.open("xb") as stream:
        stream.write(original)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=model_file.parent, prefix=".enrich-", suffix=".tmp", delete=False) as stream:
            temporary = Path(stream.name)
            stream.write(encoded)
        if model_file.read_bytes() != original:
            raise RuntimeError("Model changed before save; original retained")
        os.replace(temporary, model_file)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()
    models[index] = merged
    record["written"] = True
    print(f"[{index}] {title} — enriched.")
    vlog(f"variety_note: {patch.get('creative_enrichment', {}).get('variety_note', '')}")

    # Publish a decoupled notification (in-process + durable transport).
    notify.emit(
        notify.CHAPTER_ENRICHED,
        model_file.parent.parents[1].name,
        index,
        title=title,
        message=f"Chapter {index} enriched.",
    )
    return record


def main():
    global VERBOSE, DRY_RUN
    parser = argparse.ArgumentParser(
        prog="enrich.py enrich",
        description="Enrich chapter model.json with book-aware, variety-driven tags via Ollama.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""Examples:
  python writer/tools/enrich.py lau 15
  python writer/tools/enrich.py lau 2.3            Chapter 2, segment 3 only (float-segment)
  python writer/tools/enrich.py lau 2.3-2.5        Chapter 2, segments 3 through 5
  python writer/tools/enrich.py lau 2-5,8
  python writer/tools/enrich.py lau all --seed 42
  python writer/tools/enrich.py lau 15 --lens witness --show-prompt
  python writer/tools/enrich.py lau 15 --dry-run
  python writer/tools/enrich.py lau --list-lenses
  python writer/tools/enrich.py lau help

Reads:   workspaces/projects/<bookname>/pipeline/book.json               (book context + form)
         workspaces/projects/<bookname>/pipeline/chapters/<n>/model.json  (target chapter)
Backups: workspaces/projects/<bookname>/pipeline/chapters/<n>/history/model_enrich_<timestamp>_<id>.json
Writes:  only the target model.json; chapter.md is never read or written.
""",
    )
    parser.add_argument("bookname", help="Book folder under workspaces/projects/<bookname>/pipeline/.")
    parser.add_argument("chapters", nargs="?", help="Chapter/segment selector: <n>, <n.m>, <n.m>-<n.k>, <n>-<k>, list, all, or '*'.")
    parser.add_argument("-v", "--verbose", action="store_true")
    parser.add_argument("-p", "--show-prompt", action="store_true",
                        help="Print the prompts before enriching.")
    parser.add_argument("--seed", type=int,
                        help="Run seed; chapter seeds, lenses, and twists derive from it.")
    parser.add_argument("--lens", help="Force one lens for every selected chapter.")
    parser.add_argument("--model", default=None, help="Ollama model name (default: from progress.json, else %(default)s).")
    parser.add_argument("--temperature", type=float, default=DEFAULT_TEMPERATURE,
                        help="Sampling temperature (default: %(default)s).")
    parser.add_argument("--dry-run", action="store_true",
                        help="Report the additions without writing anything.")
    parser.add_argument("--list-lenses", action="store_true",
                        help="List the variation lenses and exit.")
    argv = _normalize_arg_order(sys.argv[1:], {"enrich"}, tool="enrich.py")
    if argv == ["help"]:
        parser.print_help()
        return 0
    args = parser.parse_args(argv)
    VERBOSE = args.verbose
    DRY_RUN = args.dry_run

    if args.list_lenses:
        load_templates(resolve_book_form(args.bookname), resolve_layout_dir(args.bookname))
        width = max(len(name) for name, _ in LENSES)
        for name, guidance in LENSES:
            print(f"{name.ljust(width)}  {guidance}")
        return 0
    if not args.chapters:
        parser.error("chapters is required (a number, range, list, all, or '*')")

    try:
        chapters_root = resolve_chapters_root(args.bookname)
        specs = parse_targets(args.chapters, chapters_root)
        numbers = chapter_numbers(specs)
        segment_map = group_by_chapter(specs)
        book = load_book_model(args.bookname)
        gist, storyline, override = load_book_sources(args.bookname)
        sources = "\n\n".join(part for part in (gist, storyline) if part)
        load_templates(resolve_book_form(args.bookname), resolve_layout_dir(args.bookname))
        if args.lens:
            forced_lens(args.lens)
    except ValueError as error:
        parser.error(str(error))

    # Resolve the model BEFORE any Ollama call (style regeneration included). If
    # the pipeline book.json declares no model, resolve_model raises and the agent
    # stops without assuming a default. A --model CLI override wins.
    model_name = args.model or resolve_model(args.bookname)

    # Plan of works first: style.md regeneration below is itself an Ollama call.
    # Pass the CLI override (not the resolved name) so the banner reports the
    # real source.
    from workplan import print_plan
    print_plan(
        "enrich",
        args.bookname,
        numbers,
        model=args.model,
        form=book.get("form"),
        notes=(
            ["--dry-run: no model files will be written"] if DRY_RUN else []
        ) + [f"targets: {', '.join(str(s) for s in specs)}"],
        dry_run=DRY_RUN,
    )

    regenerate_style_md(args.bookname, book, model_name=model_name)

    # Load every chapter model once so neighbours can be compared with each other.
    models = {}
    for number in parse_chapter_input("all", chapters_root):
        try:
            models[number] = read_model(_chapter_file(chapters_root / str(number)))
        except (OSError, ValueError) as error:
            vlog(f"[{number}] unreadable model (skipped as context): {error}")

    results = []
    failures = 0
    for number in numbers:
        selected_segments = segment_map.get(number)
        try:
            results.append(enrich_chapter(_chapter_file(chapters_root / str(number)), book, models,
                                          args.show_prompt, args.seed, args.lens,
                                          args.temperature, model_name, sources=sources,
                                          voice=override, selected_segments=selected_segments))
        except Exception as error:
            print(f"[{number}] FAILED: {error}", file=sys.stderr)
            failures += 1

    enriched = [r for r in results if r.get("written")]
    unchanged = [r for r in results if not r.get("written")]
    lenses = {}
    for result in results:
        lenses[result["lens"]] = lenses.get(result["lens"], 0) + 1
    applied = ", ".join(f"{name}({count})" for name, count in sorted(lenses.items()))

    print()
    print("=" * 60)
    print(f"Enrichment complete for '{args.bookname}' ({book.get('form', 'novel')})")
    print(f"  Total chapters selected : {len(numbers)}")
    print(f"  Enriched               : {len(enriched)}")
    print(f"  Unchanged              : {len(unchanged)}")
    print(f"  Failed                 : {failures}")
    if applied:
        print(f"  Lenses used            : {applied}")
    if enriched:
        print("  Chapters enriched:")
        for result in enriched:
            print(f"    [{result['index']}] {result['title']} — {result['lens']}")
    if unchanged:
        print("  Chapters with nothing new:")
        for result in unchanged:
            print(f"    [{result['index']}] {result['title']} — {result['lens']}")
    # Always reconcile progress.json and regenerate config.json from book.json
    # after the run, so the plan and the generated reports cannot drift apart.
    # A dry run wrote no models, but the sync is still safe: it only reflects
    # the actual chapter state.
    from workplan import sync_outputs
    progress_changed, config_changed = sync_outputs(args.bookname, updated_by="enrich")
    print(f"  progress.json          : {'updated' if progress_changed else 'already current'}")
    print(f"  config.json            : {'updated' if config_changed else 'already current'}")
    print("=" * 60)
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())