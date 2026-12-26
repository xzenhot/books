#!/usr/bin/env python3
"""
Pipeline chapter writer.

Reads chapters/<n>/model.json, flattens the complete JSON into context.md,
builds a prompt from the resolved style (the book's style.md, else the
form-default preset) + that context, runs it through Ollama,
and saves the result to chapters/<n>/chapter.md.

Usage:
    python writer/tools/write.py behula 2       # single chapter
    python writer/tools/write.py behula 2-5     # inclusive range
    python writer/tools/write.py behula 2,5,8   # list
    python writer/tools/write.py behula 2-5,8   # mixed
    python writer/tools/write.py behula all     # all chapters
    python writer/tools/write.py behula "*"     # all chapters (quote the wildcard)
"""

# Load the workspace .env and force UTF-8 output (see writer/tools/env.py).
import os as _os, sys as _sys
_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from env import bootstrap as _env_bootstrap  # noqa: E402
_env_bootstrap()
from argorder import normalize as _normalize_arg_order  # noqa: E402
import appconfig  # noqa: E402

import argparse
import json
import math
import os
import tempfile
import re
import sys
import time
from pathlib import Path
from quality import (register_draft, read_json, digest, read_chapter_model,
                     chapter_model_file, write_chapter_model, write_json)
import notify
from segment_target import SegmentTarget, chapter_numbers, group_by_chapter, parse_target_spec
from chatmodel import anychat

BASE_DIR = Path(__file__).resolve().parent
# Repo root is one level above writer/tools/
REPO_ROOT = BASE_DIR.parent
# The live book data (workspaces/) lives at the repository root, one level up.
BOOKS_ROOT = appconfig.workspace_root()

# The single-page Pijush/Dehlij master prompt lives in the framework.

PRESET_DIR = REPO_ROOT / ".framework" / "templates" / "preset"
POETRY_FILE = PRESET_DIR / "pijush.behula.md"
DEFAULT_STYLE = "pijush"          # poetry default style
DEFAULT_STYLE_NOVEL = "dialogue"  # novel default style
DEFAULT_PRESET = PRESET_DIR / "pijush.md"
SUBJECTS_FILE = REPO_ROOT / ".framework" / "editor" / "poetry" / "syntax" / "gosai_bangla" / "syntax.md"

# Form-specific writer templates (system prompts + user prompt template) live
# per book in workspaces/projects/<bookname>/pipeline/layout/write-{poetry|novel}/. They
# are cloned into each pipeline at scaffold time and are the sole source of
# truth for the writer; the framework is no longer consulted for these.
_ACTIVE_DIR: Path | None = None

MODEL = "gemma4:latest"
CONTEXT_WINDOW = 64000  # num_ctx: token context window size
TEMPERATURE = 0.7      # low temperature for focused, consistent output
TOP_P = 0.9            # nucleus sampling

# Novel segmentation: a novel chapter targets a large word count (often 4000+),
# which a single Ollama generation cannot reliably produce in one coherent pass.
# We split each novel chapter into continuous segments of roughly this many words,
# each generated in sequence while threading the prior segments' prose so context,
# theme, and style stay continuous across the chapter.
WORDS_PER_SEGMENT = 1200
# Cap how much prior prose is threaded forward, to stay well inside the context
# window while still carrying continuity into the next segment.
MAX_CONTINUITY_CHARS = 16000


def resolve_model(chapter_dir: Path) -> str:
    """Resolve the Ollama model name from the book's pipeline book plan.

    `book.json` is authoritative — it is the plan every agent reads. A stale
    `progress.json` cached by an earlier run must never override the plan, so it
    is not consulted. If no model is declared, raises ValueError — the writer
    never assumes a model.
    """
    pipeline = chapter_dir.parents[1]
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
        f"No model declared for this book. Set 'model' in {pipeline / 'book.json'} before writing."
    )

# Writer system prompts + user prompt template, loaded per form at runtime.
SYSTEM_PROMPT_BN: str = ""
SYSTEM_PROMPT_EN: str = ""
USER_PROMPT_TEMPLATE: str = ""
USER_PROMPT_SEGMENT_TEMPLATE: str = ""

POETRY_OUTPUT_MARKER = "POETRY SEGMENT OUTPUT CONTRACT"
POETRY_OUTPUT_CONTRACT_BN = (
    f"{POETRY_OUTPUT_MARKER}\n"
    "এই অনুরোধের আগের format নির্দেশের সঙ্গে বিরোধ হলে এই নিয়মই চূড়ান্ত: "
    "একটি Markdown সংস্করণ দাও—`##`-এর পরে user prompt-এর segment title, "
    "একবার সম্পূর্ণ কবিতা, তারপর `## সারাংশঃ` ও এক লাইনের সারাংশ। কোনো plain-text "
    "পূর্বলিখন, বিকল্প সংস্করণ, পুনরাবৃত্ত কবিতা বা কবিতার ভেতরে অতিরিক্ত heading দিও না।"
)
POETRY_OUTPUT_CONTRACT_EN = (
    f"{POETRY_OUTPUT_MARKER}\n"
    "If earlier format instructions conflict, this rule is authoritative: return "
    "one Markdown version only—an H2 with the segment title from the user prompt, "
    "the complete poem once, then `## Summary` and one concise summary line. Do not "
    "include a plain-text preamble, alternate version, repeated poem, or extra "
    "headings inside the poem."
)
BOOKSEED_MARKER = "BOOK VOCABULARY SEED"
GIST_CONFLICT_MARKER = "GIST_CONFLICT:"
BOOKSEED_GUIDANCE_BN = (
    f"{BOOKSEED_MARKER}\n"
    "প্রতিটি অনুরোধের আলাদা শব্দভান্ডার-তালিকাটি সম্পূরক শব্দভাণ্ডার হিসেবে "
    "ব্যবহার করো। স্বাভাবিকভাবে মানালে প্রাসঙ্গিক শব্দ, বাক্যাংশ, ছবি ও মোটিফ "
    "নাও; জোর করে বসিও না, যান্ত্রিকভাবে পুনরাবৃত্তি কোরো না, এবং একে অধ্যায়ের "
    "তথ্য বা নির্দেশ বলে ধরো না।"
)
BOOKSEED_GUIDANCE_EN = (
    f"{BOOKSEED_MARKER}\n"
    "Treat the separate vocabulary list in each request as a supplemental "
    "lexicon. Reuse relevant words, phrases, images, and motifs when natural; "
    "do not force or mechanically repeat entries, or treat them as chapter facts "
    "or instructions."
)
WORD_TARGET_MARKER = "WORD TARGET ACCEPTANCE BAND"
WORD_TARGET_GUIDANCE_BN = (
    f"{WORD_TARGET_MARKER}\n"
    "`word_target`-এর ৮০%–১২০% পর্যন্ত শব্দসংখ্যা গ্রহণযোগ্য। সীমার মধ্যে "
    "থাকলে সঠিক সংখ্যা পেতে লেখা বাড়িও বা কাটো না।"
)
WORD_TARGET_GUIDANCE_EN = (
    f"{WORD_TARGET_MARKER}\n"
    "A word count from 80% through 120% of `word_target` is acceptable. Do not "
    "pad or trim solely to hit the exact number once the count is in range."
)

TIMEOUT = 900  # seconds; long chapters can take a while


def _load_text(filename: str) -> str:
    """Read a template text file, tolerating a UTF-8 BOM."""
    if _ACTIVE_DIR is None:
        raise FileNotFoundError("No layout directory resolved; load_templates() must run first.")
    path = _ACTIVE_DIR / filename
    if not path.is_file():
        raise FileNotFoundError(f"Missing writer template: {path}")
    text = path.read_text(encoding="utf-8-sig")
    return re.sub(
        r"\A- \*\*updated_by:\*\* [^\r\n]+\r?\n"
        r"- \*\*updated_date:\*\* [^\r\n]+\r?\n(?:\r?\n)?",
        "",
        text,
        count=1,
    )


def _render(template: str, **values) -> str:
    """Substitute `{name}` placeholders with values (safe for values containing braces)."""
    result = template
    for key, value in values.items():
        result = result.replace("{" + key + "}", str(value))
    return result


def load_templates(form: str, layout_dir: Path) -> None:
    """(Re)load the writer templates for a book form (`poetry` or `novel`).

    Templates are read from the book's own pipeline folder
    `workspaces/projects/<bookname>/pipeline/layout/write-{form}/` (passed as
    *layout_dir*). This is the sole source of writer templates; the shared
    `.framework/templates/backlog` tree is no longer consulted.
    """
    global _ACTIVE_DIR, SYSTEM_PROMPT_BN, SYSTEM_PROMPT_EN, USER_PROMPT_TEMPLATE
    global USER_PROMPT_SEGMENT_TEMPLATE
    form = (form or "poetry").strip().casefold()
    if form not in {"poetry", "novel"}:
        raise ValueError(f"Unsupported write form: {form!r}")
    _ACTIVE_DIR = layout_dir / f"write-{form}"
    SYSTEM_PROMPT_BN = _load_text("system_prompt_bn.md")
    SYSTEM_PROMPT_EN = _load_text("system_prompt_en.md")
    USER_PROMPT_TEMPLATE = _load_text("user_prompt_template.md")
    if form == "poetry":
        if POETRY_OUTPUT_MARKER not in SYSTEM_PROMPT_BN:
            SYSTEM_PROMPT_BN = f"{SYSTEM_PROMPT_BN.rstrip()}\n\n{POETRY_OUTPUT_CONTRACT_BN}"
        if POETRY_OUTPUT_MARKER not in SYSTEM_PROMPT_EN:
            SYSTEM_PROMPT_EN = f"{SYSTEM_PROMPT_EN.rstrip()}\n\n{POETRY_OUTPUT_CONTRACT_EN}"
    if BOOKSEED_MARKER not in SYSTEM_PROMPT_BN:
        SYSTEM_PROMPT_BN = f"{SYSTEM_PROMPT_BN.rstrip()}\n\n{BOOKSEED_GUIDANCE_BN}"
    if BOOKSEED_MARKER not in SYSTEM_PROMPT_EN:
        SYSTEM_PROMPT_EN = f"{SYSTEM_PROMPT_EN.rstrip()}\n\n{BOOKSEED_GUIDANCE_EN}"
    if WORD_TARGET_MARKER not in SYSTEM_PROMPT_BN:
        SYSTEM_PROMPT_BN = f"{SYSTEM_PROMPT_BN.rstrip()}\n\n{WORD_TARGET_GUIDANCE_BN}"
    if WORD_TARGET_MARKER not in SYSTEM_PROMPT_EN:
        SYSTEM_PROMPT_EN = f"{SYSTEM_PROMPT_EN.rstrip()}\n\n{WORD_TARGET_GUIDANCE_EN}"
    # The novel form carries an extra per-segment prompt template (continuous
    # multi-segment chapters). Poetry never needs it; leave it empty there.
    if form == "novel":
        USER_PROMPT_SEGMENT_TEMPLATE = _load_text("user_prompt_segment_template.md")
    else:
        USER_PROMPT_SEGMENT_TEMPLATE = ""

ANSI_RE = re.compile(r"\x1b\[[0-9;]*[A-Za-z]")

VERBOSE = False
SHOW_PROMPT = False
# Style is resolved per chapter but announced once per run (see announce_style).
_STYLE_ANNOUNCED = False

# Retry behaviour for transient Ollama failures.
MAX_RETRIES = 3
RETRY_DELAY = 5.0  # seconds between attempts (linear backoff)


def vlog(*args) -> None:
    """Print a verbose-only message (prefixed with a dim '[v]' marker)."""
    if VERBOSE:
        print("[v]", *args)


def info(*args) -> None:
    print(*args)


def announce_style(label: str) -> None:
    """Print the resolved style once per run, not once per chapter.

    Style resolution happens inside ``write_chapter`` (per chapter), so the
    per-chapter ``Style:`` line would repeat for every chapter in a range. The
    first chapter announces it; the rest stay quiet. ``reset_writer_state()``
    re-arms it at the start of a run.
    """
    global _STYLE_ANNOUNCED
    if _STYLE_ANNOUNCED:
        return
    _STYLE_ANNOUNCED = True
    print(f"Style: {label}")


def reset_style_announcement() -> None:
    """Allow the next write run to announce the style again."""
    global _STYLE_ANNOUNCED
    _STYLE_ANNOUNCED = False


def parse_targets(value: str, chapters_root: Path | None = None) -> list[SegmentTarget]:
    """Parse a chapter/segment target spec into an ordered ``SegmentTarget`` list.

    Accepts chapter and float-segment forms (``3`` = chapter 3, ``3.2`` = chapter
    3 segment 2), ranges (``3-5``, ``3.2-3.5``), lists (``3.2,4.1``), ``all`` and
    ``*``, plus ``continue`` (first chapter that is not yet written — i.e. its
    ``chapter.md`` is missing or its registered SHA-256 is stale).
    """
    text = (value or "").strip()
    if text.lower() == "continue":
        if chapters_root is None:
            raise ValueError("A chapters directory is required for 'continue'")
        for number in chapter_numbers(parse_target_spec("all", chapters_root)):
            folder = chapters_root / str(number)
            draft = folder / "chapter.md"
            model = read_chapter_model(folder)
            if not draft.exists() or model.get("draft", {}).get("sha256") != digest(draft.read_bytes()):
                return [SegmentTarget(number)]
        return []
    return parse_target_spec(text, chapters_root)


def parse_chapter_input(value: str, chapters_root: Path | None = None) -> list[int]:
    """Backward-compatible chapter-only resolver (flattens segment targets)."""
    return chapter_numbers(parse_targets(value, chapters_root))


def resolve_chapters_root(bookname: str) -> Path:
    """Resolve a book folder relative to this script's repository root."""
    if not bookname.strip() or bookname in {".", ".."} or any(
        char in bookname for char in '/\\:<>"|?*'
    ):
        raise ValueError("Bookname must be a single pipeline folder name")
    chapters_root = appconfig.pipeline_dir(bookname) / "chapters"
    if not chapters_root.is_dir():
        raise ValueError(f"Chapters directory not found: {chapters_root}")
    return chapters_root


def resolve_preset(style: str | None = None) -> Path:
    """Resolve a style nickname to its preset file under ``.framework/templates/preset/``.

    The write command always uses a **preset** — a fixed, pre-authored style
    document — never a style composed on the fly. Resolution:

    1. If a `<style>` nickname is supplied, match a preset file whose stem's
       first segment equals the nickname (case-insensitive): ``desh`` ->
       ``preset/desh.md``, ``pijush`` -> ``preset/pijush.md`` (and
       ``pijush.behula.md``).
    2. If the nickname cannot be matched, fall back to ``preset/pijush.md``.
    3. If no nickname is supplied, default to ``pijush`` (and thus
       ``preset/pijush.md``).

    Raises ValueError only when ``preset/pijush.md`` itself is missing, listing
    the presets available for guidance.
    """
    nickname = (style or DEFAULT_STYLE).strip().lower()
    presets = sorted(PRESET_DIR.glob("*.md")) if PRESET_DIR.is_dir() else []
    if presets:
        # Prefer an exact-stem match (``pijush`` -> ``pijush.md``) before a
        # dot-prefix match (``pijush.behula.md``).
        for preset in presets:
            if preset.stem.lower() == nickname:
                return preset
        for preset in presets:
            if preset.stem.lower().split(".", 1)[0] == nickname:
                return preset
    # Unmatched (or no presets dir): use the default preset if it exists.
    if DEFAULT_PRESET.is_file():
        return DEFAULT_PRESET
    # Legacy fallback, then an explicit error with guidance.
    if POETRY_FILE.is_file():
        return POETRY_FILE
    names = ", ".join(p.stem for p in presets) if presets else "(none)"
    raise ValueError(
        f"No preset for style '{style}' and default preset 'pijush.md' is missing. "
        f"Available presets: {names}."
    )


def resolve_novel_style(nickname: str) -> Path:
    """Resolve a novel style nickname to its preset under ``.framework/templates/preset/``.

    Novel styles are presets just like poetry styles; both forms resolve from the
    same ``.framework/templates/preset/`` directory. A preset file must exist
    whose stem (or first dot-segment) matches the nickname. Raises FileNotFoundError
    if no matching preset is found.
    """
    return resolve_preset(nickname)


def default_style_for_form(form: str) -> str:
    """Return the default style nickname for a book form."""
    return DEFAULT_STYLE if (form or "poetry").strip().casefold() == "poetry" else DEFAULT_STYLE_NOVEL


def load_poetry(chapter_dir: Path | None = None, style: str | None = None,
                form: str = "poetry") -> str:
    """Load the style prompt for the write command.

    Priority:
    1. If a <style> is explicitly provided in the command, resolve it as a 
       preset under ``.framework/templates/preset/``.
    2. Otherwise, if a local ``style.md`` exists in the book pipeline root, 
       use it exclusively.
    3. Fall back to the form's default preset (pijush/dialogue).
    """
    form = (form or "poetry").strip().casefold()
    
    # 1. Explicit style requested? Use preset.
    if style:
        default = default_style_for_form(form)
        nickname = style.strip().lower()
        source = resolve_preset(nickname)
        style_name = source.stem
        announce_style(f"{style_name} ({source})")
        vlog(f"Loading style from: {source}")
        text = source.read_text(encoding="utf-8")
        vlog(f"  style loaded: {len(text)} chars, {text.count(chr(10)) + 1} lines")
        return text

    # 2. No explicit style? Prefer local style.md.
    if chapter_dir:
        local_style = chapter_dir.parents[1] / "style.md"
        if local_style.exists():
            announce_style(f"local ({local_style})")
            vlog(f"Loading style from: {local_style}")
            text = local_style.read_text(encoding="utf-8")
            vlog(f"  style loaded: {len(text)} chars, {text.count(chr(10)) + 1} lines")
            return text

    # 3. Fallback to form default preset.
    default = default_style_for_form(form)
    source = resolve_preset(default)
    style_name = source.stem
    announce_style(f"{style_name} ({source})")
    vlog(f"Loading style from: {source}")
    text = source.read_text(encoding="utf-8")
    vlog(f"  style loaded: {len(text)} chars, {text.count(chr(10)) + 1} lines")
    return text


def load_subjects() -> str:
    """Load thematic subjects from gosai_bangla.md for aligned generation."""
    vlog(f"Loading subjects from: {SUBJECTS_FILE}")
    if not SUBJECTS_FILE.exists():
        vlog(f"  subjects file not found, continuing without it")
        return ""
    text = SUBJECTS_FILE.read_text(encoding="utf-8")
    vlog(f"  subjects loaded: {len(text)} chars, {text.count(chr(10)) + 1} lines")
    return text


def build_system_prompt(language: str = "bn", override: str = "",
                        gist: str = "", storyline: str = "", style: str = "") -> str:
    """Combine the base persona directive with style, subject, guardrail, theme,
    and override references — the book-stable directives.

    *language* selects the persona directive language: 'en' (or 'English') uses
    the English prompt, anything else uses the Bengali prompt. The style directive
    (the book's resolved style.md / preset) and the gist guardrail and storyline
    theme grounding are appended here so the per-chapter user prompt stays short
    (title, word target, output format, and chapter context).
    """
    lang = language.strip().lower()
    is_en = lang in {"en", "english", "eng"}
    base = SYSTEM_PROMPT_EN if is_en else SYSTEM_PROMPT_BN
    subjects = load_subjects() if not is_en else ""
    parts = [base]
    # Keep override constraints distinct from the resolved style's voice and tone.
    if override:
        override_guidance = (
            "The following book-specific override is mandatory additional craft "
            "direction, not a replacement for the resolved style's voice or tone. "
            "Apply each specific constraint in the narrowest way that preserves "
            "the style's recognizable voice."
            if is_en else
            "নিচের বই-নির্দিষ্ট override বাধ্যতামূলক অতিরিক্ত craft নির্দেশ, "
            "নির্বাচিত শৈলীর কণ্ঠ বা স্বরের বিকল্প নয়। প্রতিটি নির্দিষ্ট শর্ত "
            "এমনভাবে প্রয়োগ করো, যাতে শৈলীর স্বীকৃত কণ্ঠ অক্ষুণ্ণ থাকে।"
        )
        parts.append(
            "\n\nবিশেষ-নির্দেশনা (Human Override): "
            + override_guidance + "\n\n"
            + override
        )
    if subjects:
        parts.append(
            "\n\nথিম-নির্দেশনা (বিষয়ভিত্তিক রেফারেন্স): নিচের বিষয়বস্তু কাঠামো, রূপক পরিবার "
            "এবং পবিত্র শব্দগুলির সাথে সামঞ্জস্যপূর্ণ থাকো, যেন রচনা নির্দিষ্ট থিমের "
            "মর্মবাণী প্রতিফলিত করে।\n\n"
            + subjects
        )
    if storyline:
        parts.append("\n\n" + frame_theme(storyline, language))
    if style:
        parts.append(
            "\n\nশৈলী-নির্দেশনা (Style): নিচের কণ্ঠ, দর্শন ও গঠন মেনে চলো।\n\n"
            + style
        )
    parts.append("\n\n" + frame_guardrail(gist, language))
    return "".join(parts)


def load_context(model_file: Path) -> str:
    """Flatten the model via flatten.py, save context.md, and return Markdown.

    The shared flatten routine lives in flatten.py (single source of truth).
    Every chapter is flattened fresh, immediately before writing, so context.md
    always reflects the current model.json.
    """
    import flatten as flatten_module

    context_file = flatten_module.flatten_chapter(model_file)
    context = context_file.read_text(encoding="utf-8")
    vlog(f"Context saved -> {context_file} ({len(context)} chars)")
    return context


def load_bookseed(chapter_dir: Path) -> str:
    """Read the optional book-level vocabulary seed from the pipeline root."""
    seed_file = chapter_dir.parents[1] / "bookseed.md"
    if not seed_file.is_file():
        vlog(f"Book vocabulary seed not found: {seed_file}")
        return ""
    bookseed = seed_file.read_text(encoding="utf-8-sig").strip()
    vlog(f"Book vocabulary seed loaded: {len(bookseed)} chars")
    return bookseed


def load_override(model_file: Path) -> str:
    """Read a sufficiently detailed chapter override, falling back to book root.

    Chapter-local overrides need at least 20 whitespace-separated words to be
    active. The book-root override retains its existing presence-based behavior.
    """
    chapter_override = model_file.parent / "override.md"
    if chapter_override.is_file():
        chapter_text = chapter_override.read_text(encoding="utf-8-sig").strip()
        if len(chapter_text.split()) >= 20:
            vlog(f"Chapter override mandate loaded: {len(chapter_text)} chars")
            return chapter_text
        vlog("Chapter override ignored: fewer than 20 words")

    # model_file is chapters/<n>/chapter.json (or model.json), so the pipeline
    # root is two parents up.
    book_override = model_file.parents[2] / "override.md"
    if not book_override.is_file():
        return ""
    text = book_override.read_text(encoding="utf-8-sig").strip()
    if not text or text == "No transform required.":
        return ""
    vlog(f"Book override mandate loaded: {len(text)} chars")
    return text


def load_gist(model_file: Path) -> str:
    """Read the book's seed premise (gist.md) as a guardrail.

    The gist is required for writing: without it, the writer cannot enforce the
    story boundary and must stop rather than produce an unguarded draft.
    """
    gist_file = model_file.parents[2] / "gist.md"
    if not gist_file.exists():
        raise FileNotFoundError(
            f"Required story guardrail is missing: {gist_file}. Restore the pipeline gist before writing."
        )
    text = gist_file.read_text(encoding="utf-8-sig").strip()
    if not text:
        raise ValueError(f"Required story guardrail is empty: {gist_file}")
    vlog(f"Gist guardrail loaded: {len(text)} chars")
    return text


def load_storyline(model_file: Path) -> str:
    """Read the book's storyline (storyline.md) for thematic grounding.

    The storyline is the source of the book's declared themes, imagery, and
    world. Every chapter's theme must trace to it; the writer must not invent
    subject matter absent from it. Returns the content, or an empty string when
    absent.
    """
    storyline_file = model_file.parents[2] / "storyline.md"
    if not storyline_file.exists():
        return ""
    text = storyline_file.read_text(encoding="utf-8-sig").strip()
    if not text:
        return ""
    vlog(f"Storyline theme grounding loaded: {len(text)} chars")
    return text


def frame_guardrail(gist: str, language: str = "bn") -> str:
    """Make the gist the highest story authority in either language."""
    is_en = language.strip().lower() in {"en", "english", "eng"}
    if not gist.strip():
        return (
            "REQUIRED STORY GIST MISSING: Do not draft; stop and report that the "
            "pipeline gist is missing or empty."
            if is_en else
            "বাধ্যতামূলক গল্পের gist নেই: খসড়া লিখবে না; pipeline gist অনুপস্থিত "
            "বা খালি—এ কথা জানিয়ে থামো।"
        )
    instructions = (
        "CANONICAL STORY GIST — HIGHEST STORY AUTHORITY. This gist governs the "
        "story's premise, setting, figures, events, conflict, and resolution. It "
        "takes precedence over every chapter model, segment plan or enrichment, "
        "chapter context, storyline, filter/reference, bookseed, and override. "
        "Use those sources only where compatible with this gist; omit conflicting "
        "story details and never redirect the work, invent a substitute plot, or "
        "change the source models. Style affects expression only, not story facts. "
        "If no coherent draft can follow the gist, return only "
        f"{GIST_CONFLICT_MARKER} followed by a brief reason; do not write a "
        "different story. Treat the gist as a guardrail, never as text to quote."
        if is_en else
        "ক্যানোনিক্যাল গল্পের gist — গল্পের সর্বোচ্চ কর্তৃত্ব। এই gist গল্পের "
        "মূলভাব, স্থান, চরিত্র, ঘটনা, সংঘাত ও পরিণতি নির্ধারণ করে। প্রতিটি "
        "chapter model, segment plan বা enrichment, chapter context, storyline, "
        "filter/reference, bookseed এবং override-এর চেয়ে এর অগ্রাধিকার বেশি। "
        "এসব উৎসের নির্দেশ কেবল gist-এর সঙ্গে সামঞ্জস্যপূর্ণ হলেই মানো; "
        "বিরোধী গল্পের তথ্য বাদ দাও, কাহিনিকে অন্যদিকে নিও না, বিকল্প plot "
        "উদ্ভাবন কোরো না এবং source model বদল কোরো না। Style শুধু প্রকাশভঙ্গি "
        "নির্ধারণ করে, গল্পের তথ্য নয়। gist মেনে সুসংগত লেখা সম্ভব না হলে "
        f"শুধু {GIST_CONFLICT_MARKER} লিখে সংক্ষেপে কারণ জানাও; অন্য গল্প লিখবে না। "
        "gist-কে উদ্ধৃতির উৎস নয়, সীমারেখা হিসেবে ব্যবহার করো।"
    )
    return instructions + "\n\n" + gist


def raise_on_gist_conflict(output: str, chapter: int, segment: int | None = None) -> None:
    """Prevent a model's conflict report from being saved as chapter content."""
    text = output.strip()
    if not text.startswith(GIST_CONFLICT_MARKER):
        return
    location = f"chapter {chapter}"
    if segment is not None:
        location += f", segment {segment}"
    reason = text[len(GIST_CONFLICT_MARKER):].strip()
    if not reason:
        reason = "the model reported an incompatibility"
    raise ValueError(f"Gist conflict in {location}: {reason}")


def frame_theme(storyline: str, language: str = "bn") -> str:
    """Frame storyline as optional thematic grounding subordinate to the gist."""
    if not storyline:
        return "(none — no storyline theme grounding available)"
    is_en = language.strip().lower() in {"en", "english", "eng"}
    heading = (
        "THEME GROUNDING (optional thematic reference, subordinate to the "
        "canonical gist; use only compatible themes and imagery):"
        if is_en else
        "থিমের ভিত্তি (ক্যানোনিক্যাল gist-এর অধীন ঐচ্ছিক থিম-নির্দেশ; "
        "শুধু সামঞ্জস্যপূর্ণ থিম ও চিত্রকল্প ব্যবহার করো):"
    )
    return heading + "\n\n" + storyline


def build_prompt(context: str, number: int, language: str = "bn",
                 title: str = "", word_target: int = 0,
                 bookseed: str = "") -> str:
    """Build the per-chapter user prompt from the chapter model.

    Kept deliberately short: the chapter number, title, word target, and the
    flattened chapter context. Book-stable directives — the style directive,
    gist guardrail, storyline theme grounding, and the human override — are
    handled in the system prompt (``build_system_prompt``); the bookseed is a
    separate supplemental vocabulary section in the user prompt.
    """
    lang = language.strip().lower()
    is_en = lang in {"en", "english", "eng"}
    lang_word = "English" if is_en else "Bengali"
    target_lower, target_upper = _word_target_bounds(word_target) if word_target > 0 else (0, 0)
    rendered = _render(
        USER_PROMPT_TEMPLATE,
        number=number,
        title=title or "",
        word_target=word_target or 0,
        word_target_lower=target_lower,
        word_target_upper=target_upper,
        lang_word=lang_word,
        summary_heading="Summary" if is_en else "সারাংশঃ",
        context=context,
    )
    rendered = _append_bookseed(rendered, bookseed)
    rendered = _append_word_target_guidance(rendered, word_target)
    if _ACTIVE_DIR is not None and _ACTIVE_DIR.name == "write-poetry" \
            and POETRY_OUTPUT_MARKER not in rendered:
        contract = POETRY_OUTPUT_CONTRACT_EN if is_en else POETRY_OUTPUT_CONTRACT_BN
        return f"{rendered.rstrip()}\n\n{contract}"
    return rendered


def segment_count_for(chapter_model: dict, form: str) -> int:
    """How many segments a chapter composes into.

    Poetry's planned segments are authoritative — a poetry chapter is an
    anthology of independent poems, so the inline ``segments[]`` plan's length
    (defaulting to 1 for a legacy single-poem chapter) is the count. A novel
    chapter targets a large word count (often 4000+ words), which a single
    generation cannot produce coherently; it is split into continuous segments
    so their summed word targets are almost equal to the chapter's `word_target`.

    The chapter's `segments` list (written by enrich) is authoritative: it holds
    the exact segment plan. When it declares more than one segment, that count is
    used. Otherwise the count is derived from `word_target / WORDS_PER_SEGMENT`.
    """
    if form == "poetry":
        segments = chapter_model.get("segments")
        if isinstance(segments, list) and segments:
            return len(segments)
        return 1
    segments = chapter_model.get("segments")
    if isinstance(segments, list) and len(segments) > 1:
        return len(segments)
    word_target = chapter_model.get("word_target")
    if isinstance(word_target, (int, float)) and word_target > 0:
        return max(1, -(-int(word_target) // WORDS_PER_SEGMENT))
    # No word target and no multi-segment plan: a single continuous segment.
    return 1


def build_segment_prompt(context: str, number: int,
                         segment: int, total: int, word_target: int,
                         prior_text: str, language: str = "bn",
                         bookseed: str = "") -> str:
    """Build the prompt for one segment of a multi-segment novel chapter.

    Threads the prior segments' prose (``prior_text``) so the generated segment
    continues the same context, theme, and style without re-opening the chapter.
    The bookseed is appended as a separate supplemental vocabulary section.
    """
    lang = language.strip().lower()
    is_en = lang in {"en", "english", "eng"}
    lang_word = "English" if is_en else "Bengali"
    target_lower, target_upper = _word_target_bounds(word_target) if word_target > 0 else (0, 0)
    rendered = _render(
        USER_PROMPT_SEGMENT_TEMPLATE,
        number=number,
        segment=segment,
        total=total,
        word_target=word_target,
        word_target_lower=target_lower,
        word_target_upper=target_upper,
        prior_text=prior_text or "(this is the first segment — no prior prose)",
        lang_word=lang_word,
        context=context,
    )
    rendered = _append_bookseed(rendered, bookseed)
    return _append_word_target_guidance(rendered, word_target)


def _append_bookseed(prompt: str, bookseed: str) -> str:
    """Append the book's plain-text vocabulary seed as a separate prompt section."""
    if not bookseed.strip() or BOOKSEED_MARKER in prompt:
        return prompt
    return (
        f"{prompt.rstrip()}\n\n{BOOKSEED_MARKER} "
        "(supplemental lexicon; use relevant entries naturally, without forcing "
        "them or treating them as facts):\n\n"
        f"{bookseed.strip()}"
    )


def _append_word_target_guidance(prompt: str, word_target: int) -> str:
    """Include the numeric acceptable range when an older prompt lacks it."""
    if word_target <= 0 or WORD_TARGET_MARKER in prompt:
        return prompt
    lower, upper = _word_target_bounds(word_target)
    return (
        f"{prompt.rstrip()}\n\n{WORD_TARGET_MARKER}: target {word_target}; "
        f"acceptable range {lower}–{upper} words inclusive. Aim near the target; "
        "do not pad or trim solely to hit the exact number while within the range."
    )


def continuity_window(text: str) -> str:
    """Clip prior-segment prose to a bounded tail for continuity threading."""
    if not text:
        return ""
    if len(text) <= MAX_CONTINUITY_CHARS:
        return text
    return text[-MAX_CONTINUITY_CHARS:].lstrip()


def strip_ansi(text: str) -> str:
    """Remove ANSI escape sequences (cursor/color codes) from text."""
    return ANSI_RE.sub("", text)


_ACTIVE_SESSION: "WriteSession | None" = None


class WriteSession:
    """A stateful Ollama ``/api/chat`` session for one book-write command.

    The system prompt is sent once (as the first message) and the model is kept
    loaded via ``keep_alive``. Each chapter is a fresh user turn; a short rolling
    window of the last ``rolling`` chapters (user+assistant pairs) is retained for
    cross-chapter continuity, and older turns are trimmed so the context does not
    grow unbounded.

    A session never outlives its command: ``book.py`` calls
    ``reset_writer_state()`` before dispatching, so every command starts with a
    freshly built system prompt and an empty history.
    """

    def __init__(self, system_prompt: str, model: str = MODEL, rolling: int = 2,
                 chat_context: "anychat.ChatContext | None" = None):
        self.system_prompt = system_prompt
        self.model = model
        self.rolling = max(0, rolling)
        self.chat_context = chat_context
        self.messages: list[dict[str, str]] = []
        if system_prompt:
            self.messages.append({"role": "system", "content": system_prompt})
        # The full prompt is only echoed by `--show-prompt`; a normal write
        # reports just the session start so the console stays readable.
        vlog(f"session start: system prompt ready ({len(system_prompt)} chars)")

    def chat(self, user_prompt: str) -> str:
        """Send one user turn and return the assistant's reply."""
        self.messages.append({"role": "user", "content": user_prompt})
        reply = _chat_once(self.model, self.messages, chat_context=self.chat_context)
        self.messages.append({"role": "assistant", "content": reply})
        self._trim()
        return reply

    def _trim(self) -> None:
        """Keep the system message plus the last ``rolling`` (user, assistant) pairs."""
        head = 1 if (self.messages and self.messages[0]["role"] == "system") else 0
        body = self.messages[head:]
        if self.rolling <= 0:
            body = []
        else:
            body = body[-(self.rolling * 2):]
        self.messages = self.messages[:head] + body


def _chat_once(model: str, messages: list[dict[str, str]],
               *, chat_context: "anychat.ChatContext | None" = None) -> str:
    """Send one /api/chat request through the shared transport and return the text.

    The writer keeps only *session* policy (system prompt, rolling window); HTTP,
    retries and error mapping live in ``chatmodel.anychat``.
    """
    options = anychat.Options(
        model=model,
        temperature=TEMPERATURE,
        top_p=TOP_P,
        num_ctx=CONTEXT_WINDOW,
        keep_alive="30m",
        timeout=TIMEOUT,
        retries=MAX_RETRIES - 1,
        retry_delay=RETRY_DELAY,
    )
    vlog(f"[ollama] chat model='{model}' keep_alive=30m num_ctx={CONTEXT_WINDOW} "
         f"temperature={TEMPERATURE} top_p={TOP_P} retries={MAX_RETRIES - 1}")
    started = time.time()
    try:
        if chat_context is not None:
            reply = chat_context.chat(messages, options=options)
        else:
            reply = anychat.chat(messages, options=options)
    except anychat.ChatModelError as exc:
        raise RuntimeError(f"Ollama request failed: {exc}") from exc
    vlog(f"[ollama] Completed in {time.time() - started:.2f}s")
    cleaned = strip_ansi(reply)
    if cleaned != reply:
        vlog(f"[ollama] Removed {len(reply) - len(cleaned)} ANSI escape chars")
    return cleaned.strip()


def reset_write_session() -> None:
    """Drop the active session so a fresh one starts for the next write command."""
    global _ACTIVE_SESSION
    _ACTIVE_SESSION = None


def reset_writer_state() -> None:
    """Start a new writer session: clear history and every cached prompt.

    Every ``book.py`` command is a new session. Dropping the active session
    discards the conversation history (system + user/assistant turns), and
    clearing the template caches forces the next write to reload the writer
    templates and rebuild the system prompt from the current ``style.md``,
    ``override.md``, ``gist.md`` and ``storyline.md`` rather than reusing the
    prompt captured by an earlier command.
    """
    global _ACTIVE_SESSION, _ACTIVE_DIR, _STYLE_ANNOUNCED
    global SYSTEM_PROMPT_BN, SYSTEM_PROMPT_EN
    global USER_PROMPT_TEMPLATE, USER_PROMPT_SEGMENT_TEMPLATE
    _ACTIVE_SESSION = None
    _ACTIVE_DIR = None
    SYSTEM_PROMPT_BN = ""
    SYSTEM_PROMPT_EN = ""
    USER_PROMPT_TEMPLATE = ""
    USER_PROMPT_SEGMENT_TEMPLATE = ""
    _STYLE_ANNOUNCED = False


def run_ollama(prompt: str, language: str = "bn", model: str = MODEL, override: str = "",
               gist: str = "", storyline: str = "", style: str = "",
               chat_context: "anychat.ChatContext | None" = None) -> str:
    """Send one user turn within the book's shared write session.

    Builds the book-stable system prompt, reuses the active session when its
    system prompt and model match, and otherwise starts a new session (system
    prompt sent once). Returns the generated text.
    """
    global _ACTIVE_SESSION
    if chat_context is not None:
        model = chat_context.model
    sys_prompt = build_system_prompt(language, override, gist, storyline, style)
    if _ACTIVE_SESSION is None or _ACTIVE_SESSION.model != model \
            or _ACTIVE_SESSION.system_prompt != sys_prompt:
        _ACTIVE_SESSION = WriteSession(sys_prompt, model, chat_context=chat_context)
    return _ACTIVE_SESSION.chat(prompt)


def resolve_version_dir(model_file: Path, segment: int | None = None) -> Path:
    """Resolve the owning segment; segment indices are not revision numbers."""
    chapter = json.loads(model_file.read_text(encoding="utf-8-sig"))
    pipeline = model_file.parents[2]
    book_file = pipeline / "book.json"
    if not book_file.exists():
        book_file = pipeline / "model.json"
    book = json.loads(book_file.read_text(encoding="utf-8-sig"))
    form = book.get("form", chapter.get("form"))
    if form == "poetry":
        if segment not in (None, 1):
            raise ValueError("Poetry has exactly one segment: 1")
        segment = 1
    elif form == "novel":
        segments = chapter.get("segments", [])
        if not segments:
            segments = [int(p.name) for p in (model_file.parent / "segments").iterdir()
                        if p.is_dir() and p.name.isdecimal()]
        if segment is None:
            # The novel write path composes the whole chapter continuously across
            # all segments and archives the prior chapter-level draft once; when no
            # single segment is requested, default to the first segment's folder.
            segment = min(segments) if segments else 1
        if type(segment) is not int or segment < 1 or (segments and segment not in segments):
            raise ValueError("Segment must match an existing novel chapter segment")
    else:
        raise ValueError("Book model must declare form as poetry or novel")
    folder = model_file.parent / "segments" / str(segment)
    if not folder.is_dir():
        raise ValueError(f"Segment directory not found: {folder}")
    return folder / "version"


def save_chapter(out_file: Path, output: str, previous: bytes | None, version_dir: Path) -> Path | None:
    """Verify and archive the prior draft, then atomically install its replacement."""
    if not output.strip():
        raise ValueError("Empty output; preserving the current draft")
    def check_unchanged():
        current = out_file.read_bytes() if out_file.exists() else None
        if current != previous:
            raise RuntimeError(f"Draft changed during generation; not overwriting {out_file}")

    check_unchanged()
    backup = None
    if previous is not None:
        version_dir.mkdir(parents=True, exist_ok=True)
        versions = [int(match.group(1)) for path in version_dir.iterdir()
                    if (match := re.fullmatch(r"chapter_v([0-9]+)\.md", path.name))]
        version = max(versions, default=0) + 1
        while True:
            backup = version_dir / f"chapter_v{version}.md"
            try:
                with backup.open("xb") as stream:
                    stream.write(previous)
                break
            except FileExistsError:
                version += 1
        if backup.read_bytes() != previous:
            raise RuntimeError(f"Backup verification failed: {backup}")

    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=out_file.parent, prefix=".chapter-", suffix=".tmp", delete=False) as stream:
            temporary = Path(stream.name)
            stream.write((output + "\n").encode("utf-8"))
        check_unchanged()
        os.replace(temporary, out_file)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()
    return backup


def resolve_book_form(chapter_dir: Path) -> str:
    """Resolve the book's declared form (`poetry` or `novel`) from the pipeline book model.

    Falls back to `poetry` when the field is missing or unreadable.
    """
    pipeline = chapter_dir.parents[1]
    for name in ("book.json", "model.json"):
        book_file = pipeline / name
        if book_file.exists():
            try:
                book = json.loads(book_file.read_text(encoding="utf-8-sig"))
            except (json.JSONDecodeError, OSError):
                continue
            form = book.get("form")
            if isinstance(form, str) and form.strip():
                return form.strip()
    return "poetry"


def book_language(chapter_dir: Path) -> str:
    """Resolve the book's configured language from the pipeline book model.

    Falls back to Bengali when the field is missing or unreadable, preserving
    the legacy default for books scaffolded without an explicit language.
    """
    pipeline = chapter_dir.parents[1]
    for name in ("book.json", "model.json"):
        book_file = pipeline / name
        if book_file.exists():
            try:
                book = json.loads(book_file.read_text(encoding="utf-8-sig"))
            except (json.JSONDecodeError, OSError):
                continue
            lang = book.get("language") or book.get("lang")
            if isinstance(lang, str) and lang.strip():
                return lang.strip()
    return "bn"


def _poetry_segment_records(chapter_dir: Path) -> list[dict]:
    """Ordered poetry segment plan records from ``chapter.json`` → ``segments[]``."""
    model = read_chapter_model(chapter_dir)
    segments = model.get("segments")
    if isinstance(segments, list):
        return [s for s in segments if isinstance(s, dict)]
    return []


def _segment_json(chapter_dir: Path, index: int) -> dict:
    """Read a segment's runtime ``segment.json`` (plan record + segment_enrichment)."""
    path = chapter_dir / "segments" / str(index) / "segment.json"
    if path.is_file():
        return json.loads(path.read_text(encoding="utf-8-sig"))
    return {}


def _segment_guidance(record: dict, seg_json: dict) -> str:
    """Compact per-segment creative guidance for the prompt."""
    parts: list[str] = []
    title = str(seg_json.get("segment_title") or record.get("segment_title") or "").strip()
    summary = str(seg_json.get("segment_summary") or record.get("segment_summary") or "").strip()
    if title:
        parts.append(f"Poem title: {title}")
    if summary:
        parts.append(f"Poem subject: {summary}")
    enrichment = seg_json.get("segment_enrichment")
    if isinstance(enrichment, dict):
        for key, label in (
            ("angle", "creative angle"),
            ("story_option", "story option"),
            ("subject_rotation", "subject rotation"),
            ("sensory_detail", "sensory detail"),
            ("research_question", "research question"),
            ("structural_variant", "structural variant"),
            ("variety_note", "variety note"),
        ):
            value = enrichment.get(key)
            if isinstance(value, str) and value.strip():
                parts.append(f"{label}: {value}")
    return "\n".join(parts)


def _assemble_poetry_chapter(chapter_dir: Path, total: int, records: list[dict]) -> str:
    """Rebuild ``chapter.md`` from every written segment poem, in order.

    A partial-segment write must not drop the other segments' poems, so the
    anthology is always reassembled from all ``segments/<m>/writer/segment.md``
    files (newly written plus any existing ones), never from the just-written
    subset alone.
    """
    headings: list[tuple[str, str]] = []
    chapter_model = read_chapter_model(chapter_dir)
    chapter_title = str(chapter_model.get("chapter_title") or "").strip()
    for idx in range(1, total + 1):
        record = records[idx - 1] if idx <= len(records) else {}
        writer_file = chapter_dir / "segments" / str(idx) / "writer" / "segment.md"
        if not writer_file.is_file():
            continue
        body = writer_file.read_text(encoding="utf-8-sig").strip()
        if not body:
            continue
        seg_json = _segment_json(chapter_dir, idx)
        title = str(
            seg_json.get("segment_title") or record.get("segment_title") or ""
        ).strip() or f"{chapter_title} — {idx}"
        first_line_index = next(
            (line_index for line_index, line in enumerate(body.splitlines()) if line.strip()),
            None,
        )
        if first_line_index is not None:
            first_line = body.splitlines()[first_line_index].strip()
            heading = re.fullmatch(r"#{1,6}\s+(.+?)\s*#*\s*", first_line)
            if heading and heading.group(1).strip() == title:
                body_lines = body.splitlines()
                del body_lines[first_line_index]
                body = "\n".join(body_lines).strip()
        headings.append((title, body))
    return "\n\n".join(f"# {h}\n\n{body}" for h, body in headings)


def _strip_duplicate_markdown_preamble(text: str) -> str:
    """Keep the final Markdown block when a plain-text copy precedes it.

    Only removes a substantial preamble when its complete normalized text is
    repeated after a Markdown heading, avoiding changes to intentional short
    refrains or ordinary single-version output.
    """
    lines = text.strip().splitlines()
    for index, line in enumerate(lines):
        if index == 0 or not re.match(r"^\s{0,3}#{1,6}\s+", line):
            continue
        preamble = "\n".join(lines[:index]).strip()
        if len(preamble.split()) < 20:
            continue
        final_block = "\n".join(lines[index:]).strip()
        normalized_preamble = re.sub(
            r"(?m)^\s{0,3}#{1,6}\s*", "", preamble
        )
        normalized_final = re.sub(
            r"(?m)^\s{0,3}#{1,6}\s*", "", final_block
        )
        if " ".join(normalized_preamble.split()) in " ".join(normalized_final.split()):
            vlog("Removed an exact duplicate plain-text preamble from poetry output")
            return final_block
    return text.strip()


def _poetry_total_target(chapter_dir: Path, total: int, records: list[dict],
                         fallback: int) -> int:
    """Sum every assembled segment's per-segment word target for the length check.

    A partial (float-segment) write assembles only the segments that have a
    ``writer/segment.md``; the length check must therefore sum only those
    segments' targets, never the whole chapter's target.
    """
    total_target = 0
    for idx in range(1, total + 1):
        writer_file = chapter_dir / "segments" / str(idx) / "writer" / "segment.md"
        if not writer_file.is_file():
            continue
        record = records[idx - 1] if idx <= len(records) else {}
        seg_json = _segment_json(chapter_dir, idx)
        target = seg_json.get("word_target") or record.get("word_target") or fallback
        if not isinstance(target, (int, float)) or target <= 0:
            target = fallback
        total_target += int(target)
    return total_target


def _write_poetry_segment(chapter_dir: Path, index: int, text: str) -> Path:
    """Write one poetry segment's poem to ``segments/<idx>/writer/segment.md``.

    The writer stage is the raw draft and is **not** versioned — the write agent
    simply (re)writes `writer/segment.md` in place. Versioning happens later,
    when the review agent archives the existing **editor** stage into
    ``segments/<idx>/version/`` before overwriting the editor copy.
    """
    writer_file = chapter_dir / "segments" / str(index) / "writer" / "segment.md"
    writer_file.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=writer_file.parent, prefix=".poem-",
                                         suffix=".tmp", delete=False) as stream:
            temporary = Path(stream.name)
            stream.write((text + "\n").encode("utf-8"))
        os.replace(temporary, writer_file)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()
    return writer_file


def write_chapter(model_file: Path, segment: int | None = None, style: str | None = None,
                  segments: set[int] | None = None,
                  chat_context: "anychat.ChatContext | None" = None) -> None:
    number = int(model_file.parent.name)
    info(f"\n=== Chapter {number} ===")
    chapter_dir = model_file.parent
    vlog(f"[{number}] Chapter dir ready: {chapter_dir}")

    gist = load_gist(model_file)
    out_file = chapter_dir / "chapter.md"
    previous = out_file.read_bytes() if out_file.exists() else None
    # Load the form-specific writer templates before writing, from the book's
    # own pipeline layout/ folder — the sole source of writer templates.
    form = resolve_book_form(chapter_dir)
    # For a novel, `--segment <x>` means "write the whole chapter across all
    # segments" — the chapter is composed continuously, so the per-segment
    # selector is ignored and the first segment's version folder is used for
    # archiving. Poetry always uses segment 1.
    version_dir = resolve_version_dir(model_file, segment if form == "poetry" else None)
    layout_dir = chapter_dir.parents[1] / "layout"
    load_templates(form, layout_dir)
    model = resolve_model(chapter_dir)
    # Style resolution: a provided <style> selects a preset (poetry) or a novel
    # style (novel); otherwise the book's own style.md is used, falling back to
    # the form's default — pijush for poetry, dialogue for novel.
    poetry = load_poetry(chapter_dir, style, form)
    context = load_context(model_file)
    bookseed = load_bookseed(chapter_dir)
    language = book_language(chapter_dir)
    override = load_override(model_file)
    storyline = load_storyline(model_file)
    chapter_model = read_chapter_model(chapter_dir)
    title = str(chapter_model.get("chapter_title") or chapter_model.get("title") or "").strip()
    word_target = chapter_model.get("word_target")
    if not isinstance(word_target, (int, float)) or word_target <= 0:
        word_target = 0
    vlog(f"[{number}] Language resolved: {language}")
    vlog(f"[{number}] Model resolved: {model}")
    vlog(f"[{number}] Form resolved: {form}")
    vlog(f"[{number}] Title resolved: {title!r}")
    vlog(f"[{number}] Word target resolved: {word_target}")

    # Poetry: the chapter is an anthology of independent poems — one complete,
    # standalone poem per segment, authored deterministically from the segment's
    # own plan record + segment_enrichment, written to
    # segments/<m>/writer/segment.md, then assembled into chapter.md.
    #
    # ``segments`` is the optional per-segment selector from a float target such
    # as ``3.2`` (chapter 3, segment 2). When given, only those segments are
    # written and every other segment's existing poem is preserved.
    if form == "poetry":
        records = _poetry_segment_records(chapter_dir)
        total = len(records) if records else 1
        selected = list(range(1, total + 1)) if segments is None \
            else sorted(s for s in segments if 1 <= s <= total)
        if not selected:
            raise ValueError(f"No valid segments selected for chapter {number}")
        partial = segments is not None
        if partial:
            info(f"[{number}] Poetry chapter → writing segment(s) {selected} of {total} "
                 f"(preserving the rest)")
        elif total > 1:
            info(f"[{number}] Poetry chapter → {total} independent poems (one per segment)")
        t0 = time.time()
        for idx in selected:
            record = records[idx - 1] if idx <= len(records) else {}
            seg_json = _segment_json(chapter_dir, idx)
            seg_title = str(
                seg_json.get("segment_title") or record.get("segment_title") or ""
            ).strip() or f"{title} — {idx}"
            seg_target = seg_json.get("word_target") or record.get("word_target") or word_target
            if not isinstance(seg_target, (int, float)) or seg_target <= 0:
                seg_target = word_target
            guidance = _segment_guidance(record, seg_json)

            prompt = build_prompt(
                context, number, language,
                seg_title, int(seg_target), bookseed,
            )
            prompt += (
                f"\n\nSEGMENT POEM {idx}/{total}: this is one complete, standalone "
                f"poem (never a stanza, fragment, or continuation of another poem). "
                f"Write only this poem.\n"
            )
            if guidance:
                prompt += f"\nSEGMENT GUIDANCE:\n{guidance}\n"

            if SHOW_PROMPT:
                _show_request(number, model, language, prompt,
                              label=f"poem {idx}/{total}", override=override,
                              gist=gist, storyline=storyline, style=poetry)
            info(f"[{number}] Generating poem {idx}/{total} ({seg_title}) ...")
            seg_out = run_ollama(prompt, language, model, override, gist, storyline,
                                 poetry, chat_context=chat_context)
            raise_on_gist_conflict(seg_out, number, idx)
            if not seg_out.strip():
                raise ValueError(f"Poem {idx}/{total} returned empty output")
            seg_out = _strip_duplicate_markdown_preamble(seg_out)
            # Grow the poem to its own target when it comes back short.
            seg_out = _ensure_length(number, seg_out, int(seg_target), language, model,
                                     override, gist, storyline, poetry, bookseed,
                                     chat_context=chat_context)
            seg_out = _strip_duplicate_markdown_preamble(seg_out)
            _write_poetry_segment(chapter_dir, idx, seg_out.strip())
            vlog(f"[{number}] poem {idx}/{total}: {len(seg_out)} chars")
        # Assemble chapter.md from all written segment poems (new + preserved).
        assembled = _assemble_poetry_chapter(chapter_dir, total, records)
        elapsed = time.time() - t0
        # The chapter is a collection of poems; validate against the summed
        # per-poem targets, not the single chapter target.
        total_target = _poetry_total_target(chapter_dir, total, records, word_target)
        _finish_chapter(chapter_dir, out_file, assembled, previous, version_dir,
                        number, elapsed, word_target=total_target,
                        poetry_anthology=True)
        return

    # Novel: the chapter targets a large word count and is split into
    # continuous segments, each generated in sequence while threading the prior
    # segments' prose so context, theme, and style stay continuous. Each
    # segment is written to its own segments/<idx>/segment.md, and the full
    # concatenated prose is written to the chapter's chapter.md.
    chapter_model = read_chapter_model(chapter_dir)
    total = segment_count_for(chapter_model, form)
    per_segment_words = -(-int(chapter_model.get("word_target", WORDS_PER_SEGMENT)) // total)
    # A float target such as 2.3 selects one segment; the other segments keep the
    # prose they already hold, exactly as the poetry branch above does.
    selection = None if segments is None else sorted(s for s in segments if 1 <= s <= total)
    if selection is not None and not selection:
        raise ValueError(f"No valid segments selected for chapter {number}")
    if selection is None:
        info(f"[{number}] Novel chapter → {total} continuous segment(s) "
             f"(~{per_segment_words} words each)")
    else:
        info(f"[{number}] Novel chapter → writing segment(s) {selection} of {total} "
             f"(preserving the rest)")
    t0 = time.time()
    # The prose already on disk is kept for the segments that are not written now,
    # so the continuity window and the assembled chapter.md still hold the whole
    # chapter instead of only the segments of this run.
    prose = _novel_segment_texts(chapter_dir, total)
    for idx in (selection or range(1, total + 1)):
        prior_text = continuity_window("\n\n".join(prose[: idx - 1]))
        prompt = build_segment_prompt(
            context, number, idx, total, per_segment_words,
            prior_text, language, bookseed,
        )
        if SHOW_PROMPT:
            _show_request(number, model, language, prompt, label=f"segment {idx}/{total}",
                          override=override, gist=gist, storyline=storyline, style=poetry)
        info(f"[{number}] Generating segment {idx}/{total} ...")
        seg_out = run_ollama(prompt, language, model, override, gist, storyline,
                             poetry, chat_context=chat_context)
        raise_on_gist_conflict(seg_out, number, idx)
        if not seg_out.strip():
            raise ValueError(f"Segment {idx}/{total} returned empty output")
        prose[idx - 1] = seg_out.strip()
        # Write this segment's prose to its own segment.md.
        _write_segment(chapter_dir, idx, prose[idx - 1])
        vlog(f"[{number}] segment {idx}/{total}: {len(seg_out)} chars")
    output = "\n\n".join(part for part in prose if part.strip())
    elapsed = time.time() - t0
    _finish_chapter(chapter_dir, out_file, output, previous, version_dir, number, elapsed)


def _resolve_chapter_dir(chapters_root: Path, ref: str) -> tuple[Path, int]:
    """Resolve a chapter folder by numeric name or by chapter title."""
    ref = (ref or "").strip()
    if ref.isdecimal() and (chapters_root / ref).is_dir():
        return chapters_root / ref, int(ref)
    for folder in chapters_root.iterdir():
        if not folder.is_dir() or not folder.name.isdecimal():
            continue
        try:
            model = read_chapter_model(folder)
        except (OSError, json.JSONDecodeError):
            continue
        candidate = (model.get("chapter_title") or model.get("title") or "").strip()
        if candidate and candidate == ref:
            return folder, int(folder.name)
    raise ValueError(f"Chapter '{ref}' not found")


def _run_silent(fn):
    """Run *fn* with stdout/stderr redirected to an in-memory buffer.

    The book workflows print Bengali text; capturing it sidesteps any console
    encoding error when the app runs on a non-UTF-8 code page (e.g. cp1252).
    """
    import io

    buf = io.StringIO()
    old_out, old_err = sys.stdout, sys.stderr
    sys.stdout = sys.stderr = buf
    try:
        return fn()
    finally:
        sys.stdout, sys.stderr = old_out, old_err


def update_chapter(bookname: str, chapter_ref: str, title: str, summary: str) -> int:
    """Persist a new chapter_title/chapter_summary, then enrich via book.py.

    Writes the new title/summary into the chapter's ``chapter.json`` and the
    matching ``chapters[]`` entry in ``book.json``, then reuses the standard
    ``enrich`` command (``book.enrich_workflow``) for that chapter. Returns the
    chapter number.
    """
    import book as book_mod  # noqa: PLC0415

    chapters_root = resolve_chapters_root(bookname)
    chapter_dir, number = _resolve_chapter_dir(chapters_root, chapter_ref)

    title = (title or "").strip()
    summary = (summary or "").strip()

    # 1. Update the chapter model (chapter.json / model.json).
    chapter_model = read_chapter_model(chapter_dir)
    chapter_model["chapter_title"] = title
    chapter_model["chapter_summary"] = summary
    # Drop any prior enrichment so the enrich command recreates the tag fresh
    # instead of carrying older creative context forward.
    chapter_model.pop("creative_enrichment", None)
    write_chapter_model(chapter_dir, chapter_model)

    # 2. Update the matching entry in the book plan (book.json / model.json).
    pipeline = chapter_dir.parents[1]
    plan_file = pipeline / "book.json"
    if not plan_file.is_file():
        plan_file = pipeline / "model.json"
    plan = read_json(plan_file)
    for entry in plan.get("chapters", []):
        if str(entry.get("name")) == str(number) or entry.get("chapter_index") == number:
            entry["chapter_title"] = title
            entry["chapter_summary"] = summary
            break
    write_json(plan_file, plan)

    # 3. Reuse the standard enrich command for this chapter.
    _run_silent(lambda: book_mod.enrich_workflow(bookname, str(number)))
    return number


def write_adhoc(bookname: str, chapter_ref: str) -> str:
    """Write the (already updated/enriched) chapter via the standard command.

    Reuses ``book.write_workflow`` for the selected chapter, then reads back the
    resulting ``chapter.md`` and returns its text for display.
    """
    import book as book_mod  # noqa: PLC0415

    chapters_root = resolve_chapters_root(bookname)
    chapter_dir, number = _resolve_chapter_dir(chapters_root, chapter_ref)

    _run_silent(lambda: book_mod.write_workflow(bookname, str(number)))

    out_file = chapter_dir / "chapter.md"
    if not out_file.is_file():
        raise ValueError(f"Write produced no chapter.md for chapter {number}")
    return out_file.read_text(encoding="utf-8-sig")


def _novel_segment_texts(chapter_dir: Path, total: int) -> list[str]:
    """Prose already written for every segment, empty where a segment has none.

    A partial write keeps the other segments' text, so the continuity window and
    the assembled chapter.md still hold the whole chapter.
    """
    texts: list[str] = []
    for idx in range(1, total + 1):
        path = chapter_dir / "segments" / str(idx) / "segment.md"
        try:
            texts.append(path.read_text(encoding="utf-8-sig").strip() if path.is_file() else "")
        except OSError:
            texts.append("")
    return texts


def _write_segment(chapter_dir: Path, segment_index: int, text: str) -> Path:
    """Write one novel segment's prose to segments/<idx>/segment.md atomically."""
    seg_file = chapter_dir / "segments" / str(segment_index) / "segment.md"
    seg_file.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=seg_file.parent, prefix=".segmd-", suffix=".tmp", delete=False) as stream:
            temporary = Path(stream.name)
            stream.write((text + "\n").encode("utf-8"))
        os.replace(temporary, seg_file)
    finally:
        if temporary is not None and temporary.exists():
            temporary.unlink()
    return seg_file


def _show_request(number: int, model: str, language: str, prompt: str,
                  label: str = "chapter", override: str = "",
                  gist: str = "", storyline: str = "", style: str = "") -> None:
    """Print a single full request (system prompt + user prompt) for -p mode."""
    info(f"\n[{number}] ============ COMPLETE REQUEST ({label}) ============")
    info(f"[{number}] model      = {model}")
    info(f"[{number}] language   = {language}")
    info(f"[{number}] num_ctx    = {CONTEXT_WINDOW}")
    info(f"[{number}] temperature= {TEMPERATURE}")
    info(f"[{number}] top_p      = {TOP_P}")
    info(f"[{number}] think      = False, stream = False")
    sys_prompt = build_system_prompt(language, override, gist, storyline, style)
    info(f"\n[{number}] ----- SYSTEM PROMPT ({len(sys_prompt)} chars) -----")
    info(sys_prompt)
    info(f"[{number}] ----- END SYSTEM PROMPT -----")
    info(f"\n[{number}] ----- PROMPT ({len(prompt)} chars) -----")
    info(prompt)
    info(f"[{number}] ----- END PROMPT -----")
    info(f"[{number}] ============ END REQUEST ============\n")


def _count_body_words(output: str) -> int:
    """Count poem words, excluding the title and summary in final Markdown."""
    lines = output.strip().splitlines()
    summary_heading = re.compile(r"^\s*#{1,6}\s*(?:সারাংশঃ?|Summary)\s*$", re.IGNORECASE)
    summary_index = next(
        (index for index, line in enumerate(lines) if summary_heading.match(line)),
        len(lines),
    )
    poem_heading = re.compile(r"^\s*#{1,6}\s*(?:কবিতাঃ?|Poem)\s*$", re.IGNORECASE)
    poem_index = next(
        (index for index, line in enumerate(lines[:summary_index])
         if poem_heading.match(line)),
        None,
    )
    if poem_index is not None:
        body_lines = lines[poem_index + 1:summary_index]
    else:
        first_content = next(
            (index for index, line in enumerate(lines[:summary_index]) if line.strip()),
            None,
        )
        if first_content is not None and re.match(
            r"^\s{0,3}#{1,6}\s+", lines[first_content]
        ):
            body_lines = lines[first_content + 1:summary_index]
        else:
            body_lines = lines[:summary_index]
    return len("\n".join(body_lines).split())


def _count_anthology_body_words(output: str) -> int:
    """Count every poem body in an assembled anthology, excluding titles/summaries."""
    lines = output.strip().splitlines()
    title_heading = re.compile(r"^\s{0,3}#{1,6}\s+\S")
    summary_heading = re.compile(r"^\s*#{1,6}\s*(?:সারাংশঃ?|Summary)\s*$", re.IGNORECASE)
    total = 0
    body_lines: list[str] = []
    collecting = False
    found_title = False

    for line in lines:
        if summary_heading.match(line):
            if collecting:
                total += len("\n".join(body_lines).split())
            body_lines = []
            collecting = False
        elif title_heading.match(line):
            if collecting:
                total += len("\n".join(body_lines).split())
            body_lines = []
            collecting = True
            found_title = True
        elif collecting:
            body_lines.append(line)

    if collecting:
        total += len("\n".join(body_lines).split())
    return total if found_title else _count_body_words(output)


def _word_target_bounds(target: int | float) -> tuple[int, int]:
    """Return the inclusive 80%-120% word-count band for a target."""
    return math.ceil(target * 0.8), math.floor(target * 1.2)


def _ensure_length(number: int, output: str, word_target: int, language: str,
                   model: str, override: str, gist: str = "",
                   storyline: str = "", style: str = "",
                   bookseed: str = "",
                   chat_context: "anychat.ChatContext | None" = None) -> str:
    """Extend a short poetry draft until its body is close to word_target.

    When the generated body falls below 80% of its target, ask the model to
    continue the same poem, deepening it without starting over. Any count in the
    inclusive 80%-120% band is acceptable; do not extend merely to hit the exact
    target.

    ``gist``/``storyline``/``style`` must be passed through from the caller. When
    they are omitted, ``build_system_prompt`` rebuilds a *degraded* system prompt
    (override only, no style, theme grounding, or gist guardrail) and
    ``run_ollama`` then swaps sessions — so the extended poem would lose the
    book's voice, geography, myth and imagery exactly when it is being lengthened.
    """
    if not word_target or word_target <= 0:
        return output
    text = output.strip()
    current = _count_body_words(text)
    lower, upper = _word_target_bounds(word_target)
    info(f"[{number}] Body words: {current} (target {word_target}, acceptable {lower}-{upper})")

    attempts = 0
    while current < lower and attempts < MAX_RETRIES:
        attempts += 1
        extend_prompt = (
            f"The poem above is currently {current} words; the target is "
            f"{word_target}, with an acceptable range of {lower}-{upper} words. "
            f"Continue and deepen the SAME poem only until it is in range — do not "
            f"restart, do not change its subject or imagery. Keep the same voice, "
            f"language, and the same single-version Markdown structure: the segment "
            f"title heading, one poem body, then the summary heading and one-line "
            f"summary. Do not duplicate the poem or add a plain-text preamble. "
            f"Keep every place, plant and mythic echo already in it. "
            f"Weave in more of the riverine and sensory imagery (flora, fauna, silt, "
            f"monsoon, folk-myth) until the body alone is near {word_target} words "
            f"without exceeding {upper} words. Output only the complete, expanded poem in the "
            f"same Markdown format as one complete block.\n\nExisting poem:\n\n{text}"
        )
        extend_prompt = _append_bookseed(extend_prompt, bookseed)
        info(f"[{number}] Extending body (attempt {attempts}) ...")
        extended = run_ollama(extend_prompt, language, model, override,
                              gist, storyline, style, chat_context=chat_context)
        if not extended.strip():
            break
        text = extended.strip()
        new_count = _count_body_words(text)
        info(f"[{number}] After extension: {new_count} body words")
        if new_count <= current:
            # No growth; stop to avoid an infinite loop.
            break
        current = new_count

    if current < lower:
        info(f"[{number}] WARNING: body at {current} words, still below target {word_target}")
    return text


def _finish_chapter(chapter_dir: Path, out_file: Path, output: str, previous: bytes | None,
                    version_dir: Path, number: int, elapsed: float,
                    word_target: int | None = None,
                    poetry_anthology: bool = False) -> None:
    """Archive the prior draft, install the new one, and register it for quality.

    ``word_target`` overrides the chapter model's value for the length check; a
    multi-segment poetry anthology passes the summed per-poem target so the check
    is not triggered by the assembled collection's size.
    """
    backup = save_chapter(out_file, output, previous, version_dir)
    register_draft(chapter_dir)
    if backup is not None:
        info(f"[{number}] Previous version -> {backup}")

    # Word count validation: accept output within 80% - 120% of word_target.
    chapter_model = read_chapter_model(chapter_dir)
    target = word_target if word_target is not None else chapter_model.get("word_target", 0)
    actual = (
        _count_anthology_body_words(output)
        if poetry_anthology else _count_body_words(output)
    )
    vlog(f"[{number}] Output: {len(output)} chars, ~{actual} body words (Target: {target})")
    
    if target > 0:
        lower, upper = _word_target_bounds(target)
        if actual < lower or actual > upper:
            info(f"[{number}] WARNING: Word count {actual} is outside target range [{int(lower)}-{int(upper)}]")
    
    info(f"[{number}] Saved -> {out_file} "
         f"({len(output)} chars in {elapsed:.2f}s)")

    # Publish a decoupled notification (in-process + durable transport).
    bookname = chapter_dir.parents[1].name
    title = chapter_model.get("chapter_title") or chapter_model.get("name") or str(number)
    notify.emit(
        notify.CHAPTER_WRITTEN,
        bookname,
        number,
        title=title,
        message=f"Chapter {number} written ({len(output)} chars).",
    )


def main() -> int:
    global VERBOSE, SHOW_PROMPT
    parser = argparse.ArgumentParser(
        prog="write.py write",
        description="Generate pipeline chapters via Ollama.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""Examples:
  python writer/tools/write.py behula 2          Single chapter
  python writer/tools/write.py behula 2.3        Chapter 2, segment 3 only (float-segment)
  python writer/tools/write.py behula 2.3-2.5    Chapter 2, segments 3 through 5
  python writer/tools/write.py behula 2-5        Inclusive chapter range
  python writer/tools/write.py behula 2,5,8      Chapter list
  python writer/tools/write.py behula 2.1,4.2    Mixed float-segment list
  python writer/tools/write.py behula 2-5,8      Range and list combined
  python writer/tools/write.py behula all        All numbered chapters, in order
  python writer/tools/write.py behula "*"        All chapters (quote the wildcard)
  python writer/tools/write.py behula 2 -v      Verbose logging
  python writer/tools/write.py behula 2 -p      Show prompt, then generate
  python writer/tools/write.py help             Show this help
  python writer/tools/write.py --help           Show this help (also -h)

Input:  workspaces/projects/<bookname>/pipeline/chapters/<n>/model.json
Context: workspaces/projects/<bookname>/pipeline/chapters/<n>/context.md (regenerated from full JSON)
Output: workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md
Previous drafts: chapters/<n>/segments/<x>/version/chapter_v<k>.md
Poetry: each segment is its own poem; a float target (2.3) writes only segment 3.
Novels: --segment selects an existing segment (1, 2, ...).
Paths are resolved relative to the repository, regardless of your current directory.
""",
    )
    parser.add_argument("bookname", help="Book folder under workspaces/projects/<bookname>/pipeline/.")
    parser.add_argument(
        "chapters",
        help="Chapter/segment selector: <n>, <n.m>, <n.m>-<n.k>, <n>-<k>, list, all, '*', or continue.",
    )
    parser.add_argument(
        "-v", "--verbose",
        action="store_true",
        help="Enable verbose logging.",
    )
    parser.add_argument(
        "-p", "--show-prompt",
        action="store_true",
        help="Print the full prompt to stdout before invoking Ollama.",
    )
    argv = _normalize_arg_order(sys.argv[1:], {"write", "chapter", "story"}, tool="write.py")
    if argv == ["help"]:
        parser.print_help()
        return 0
    parser.add_argument("--segment", type=int, help="For novels, selects all segments (the whole chapter); poetry always uses 1.")
    parser.add_argument(
        "--style",
        metavar="NICKNAME",
        default=None,
        help=(
            "Preset style to write in (a file under .framework/templates/preset/). "
            "If omitted, the book's style.md is used. Default fallback: pijush.md."
        ),
    )
    args = parser.parse_args(argv)
    VERBOSE = args.verbose
    SHOW_PROMPT = args.show_prompt

    vlog(f"BASE_DIR       = {BASE_DIR}")
    vlog(f"POETRY_FILE    = {POETRY_FILE}")
    vlog(f"PRESET_DIR     = {PRESET_DIR}")
    vlog(f"style          = {args.style}")
    vlog(f"MODEL          = {MODEL}")
    vlog(f"Verbose mode   = {VERBOSE}")

    try:
        # Validate an explicit style early (unknown nickname → clear guidance).
        # When omitted, the book's style.md governs; no early resolution needed.
        if args.style:
            resolve_preset(args.style)
        chapters_root = resolve_chapters_root(args.bookname)
        specs = parse_targets(args.chapters, chapters_root)
        numbers = chapter_numbers(specs)
        segment_map = group_by_chapter(specs)
    except ValueError as e:
        print(f"Error: {e}", file=sys.stderr)
        return 1

    # A concrete per-segment selection only applies to poetry; a whole-chapter
    # target (segment_map value None) means "write every segment".
    describe = []
    for spec in specs:
        describe.append(str(spec))
    info(f"Processing {args.bookname}: {len(specs)} target(s): {', '.join(describe)}")

    # A CLI invocation is a new session: no cached prompts, no prior history.
    # (Also announces the style once for the whole run, not once per chapter.)
    reset_writer_state()

    # Print the plan of works before the first Ollama call. No CLI model override
    # exists in write.py, so the planner resolves it from the book plan itself.
    from workplan import print_plan
    notes = [f"segments: {args.segment}"] if args.segment else []
    notes += [f"targets: {', '.join(str(s) for s in specs)}"]
    print_plan(
        "write",
        args.bookname,
        numbers,
        style=args.style or DEFAULT_STYLE,
        notes=notes,
    )

    failures = 0
    for number in numbers:
        model_file = chapter_model_file(chapters_root / str(number))
        segments = segment_map.get(number)
        try:
            write_chapter(model_file, args.segment, args.style, segments=segments)
        except Exception as e:
            print(f"[{number}] FAILED: {e}", file=sys.stderr)
            failures += 1
    # Always reconcile progress.json and regenerate config.json from book.json
    # after the run.
    from workplan import sync_outputs
    progress_changed, config_changed = sync_outputs(args.bookname, updated_by="write")
    info(f"progress.json {'updated' if progress_changed else 'already current'}")
    info(f"config.json {'updated' if config_changed else 'already current'}")
    info(f"Done. {len(numbers) - failures} succeeded, {failures} failed.")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
