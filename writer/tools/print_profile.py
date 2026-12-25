#!/usr/bin/env python3
"""print_profile.py - build the print profile of a published book version.

`/book print <bookname>` requires an already-published book and always operates
on its **latest** `workspaces/projects/<bookname>/published/version<n>/`. It creates

    <version>/profile/preface.md
    <version>/profile/author.md
    <version>/profile/index.md

Everything is derived from data that already exists in the published version
(chapter models and `book.md`), so the command works offline and never invents
biography or bibliography. Optional pipeline metadata (`book.json`,
`profile.json`) is used only to fill identity fields that the version itself
does not carry.

Only the three profile pages are written; the published version is immutable for
every other file, per `.framework/rules/source-versioning.md`.
"""

from __future__ import annotations

import os as _os
import sys as _sys
import unicodedata

_sys.path.insert(0, _os.path.dirname(_os.path.abspath(__file__)))
from env import bootstrap as _env_bootstrap  # noqa: E402

_env_bootstrap()

import json  # noqa: E402
import re  # noqa: E402
import shutil  # noqa: E402
from datetime import datetime, timezone  # noqa: E402
from pathlib import Path  # noqa: E402

import cover_art  # noqa: E402

REPO_ROOT = Path(__file__).resolve().parent.parent
BOOKS_ROOT = REPO_ROOT.parent
from project_paths import published_dir, pipeline_dir, printer_dir
PUBLISHED_ROOT = BOOKS_ROOT / "workspaces" / "projects"
PIPELINE_ROOT = BOOKS_ROOT / "workspaces" / "projects"
PRINTER_ROOT = BOOKS_ROOT / "workspaces" / "projects"

def _published(bookname):
    if PUBLISHED_ROOT.name.lower() == "projects":
        return PUBLISHED_ROOT / bookname / "published"
    return PUBLISHED_ROOT / bookname

def _pipeline(bookname):
    if PIPELINE_ROOT.name.lower() == "projects":
        return PIPELINE_ROOT / bookname / "pipeline"
    return PIPELINE_ROOT / bookname

def _printer(bookname):
    return PRINTER_ROOT / bookname / "printer"
AGENT = "print"
VERSION_RE = re.compile(r"(?:version)?([0-9]+)")

# Bengali (the books here are Bengali) and a minimal English variant.
_PREFACE = {
    "bn": (
        "# ভূমিকা\n"
        "\n"
        "{summary}\n"
        "\n"
        "এই বইয়ের {chapters}টি অধ্যায়ে {count}টি আলাদা কবিতা আছে। "
        "প্রতিটি কবিতা তার নিজের সময়ে দাঁড়ায়; একটির শেষে অন্যটি শুরু হয় না, "
        "বরং একই অরণ্যের ভিন্ন ঋতু, ভিন্ন আলো ও ভিন্ন নীরবতা এসে জড়ো হয়।\n"
        "\n"
        "কবিতাগুলোর ভেতরে ফুল ও গাছের নিজস্ব মৌসুমি উপস্থিতি আছে—কোনোটিই "
        "পাঠকের অপেক্ষায় ফোটে না, কোনোটিই পাঠকের চলে যাওয়ায় থামে না। "
        "ভাঙা মন্দির তার ভাঙা অবস্থায় থাকে, ঝরনা তার নিজের ছন্দে বয়ে চলে, "
        "আর আলো প্রতিদিন ফিরে আসে কোনো ঘোষণা ছাড়াই।\n"
        "\n"
        "এই সংকলন এমন পাঠকের জন্য নয় যে উত্তর খোঁজে; এ একসঙ্গে থাকার বই—"
        "কিছুক্ষণ পাশে দাঁড়িয়ে দেখা, কিছু না নিয়ে ফিরে যাওয়া।\n"
        "\n"
        "## অধ্যায়সমূহ\n"
        "\n"
        "{toc}\n"
    ),
    "en": (
        "# Preface\n"
        "\n"
        "{summary}\n"
        "\n"
        "This book holds {chapters} chapters and {count} separate poems. Each poem "
        "stands in its own time; one does not begin where another ended. Instead the "
        "same forest returns in a different season, a different light, a different "
        "silence.\n"
        "\n"
        "The flowers and trees keep their own seasonal presence. None blooms waiting "
        "to be read, none stops because a reader has gone. The ruined temple stays "
        "ruined, the waterfall keeps its own rhythm, and the light comes back each "
        "day without announcing itself.\n"
        "\n"
        "This is not a book for a reader who wants answers. It is a book of staying "
        "beside something for a while, and leaving with nothing taken.\n"
        "\n"
        "## Chapters\n"
        "\n"
        "{toc}\n"
    ),
}

_AUTHOR_FALLBACK = {
    "bn": (
        "# লেখক পরিচিতি\n"
        "\n"
        "{author} এই বইয়ের লেখক।\n"
        "\n"
        "এই পৃষ্ঠাটি প্রকাশিত সংস্করণ থেকে তৈরি, তাই এখানে কেবল সেই তথ্য রাখা "
        "হয়েছে যা বইটির সঙ্গে সংরক্ষিত আছে। লেখকের বিস্তারিত পরিচিতি যোগ করতে "
        "চাইলে বইটির প্রিন্ট প্রোফাইলে `about_author` লিখে `/book print` আবার চালান।\n"
    ),
    "en": (
        "# About the Author\n"
        "\n"
        "{author} wrote this book.\n"
        "\n"
        "This page is generated from the published version, so it records only what "
        "travels with the book. To add a fuller biography, set `about_author` in the "
        "book's print profile and run `/book print` again.\n"
    ),
}

_INDEX_HEADER = {
    "bn": "# সূচি\n\n{entries}\n",
    "en": "# Contents\n\n{entries}\n",
}

# --- Page catalogue -------------------------------------------------------
# Every page the print profile can carry. `format` is the file the printer
# consumes: RTF for front/back matter, Markdown for the reading pages.
# The framework's reference print profile. Defaults for every generated page come
# from here, so a book without its own profile still prints with a complete,
# printer-ready structure instead of empty pages.
TEMPLATE_DIR = REPO_ROOT / ".framework" / "templates" / "printer"
TEMPLATE_PROFILE = TEMPLATE_DIR / "profile.json"
TEMPLATE_PAGES = TEMPLATE_DIR / "pages"

# Template page design -> the file this agent writes for that slot. The template
# ships copyright/dedicate/title/publisher as RTF; the generated equivalents keep
# those names so the profile's page list resolves unchanged.
PAGE_SLOTS = {
    "cover": ("pages/cover/front.jpg", "art"),
    "blurb": ("pages/blurb/preface.md", "md"),
    "publisher.title": ("pages/publisher/title.rtf", "rtf"),
    "publisher.copyright": ("pages/publisher/copyright.rtf", "rtf"),
    "publisher.dedicate": ("pages/publisher/dedicate.rtf", "rtf"),
    "publisher.publisher": ("pages/publisher/publisher.rtf", "rtf"),
    "index": ("pages/index/index.md", "md"),
    "author": ("pages/author/author.md", "md"),
    "appendix": ("pages/appendix/appendix.md", "md"),
    "content": ("pages/content/content.md", "md"),
    "backcover": ("pages/backcover/back.jpg", "art"),
}

# Top-level profile pages, kept alongside the template slots for a book whose
# profile has no page list.
PAGES = (
    ("cover", "pages/cover/front.jpg", "art"),
    ("cover_text", "cover.rtf", "rtf"),
    ("title", "title.rtf", "rtf"),
    ("copyright", "copyright.rtf", "rtf"),
    ("dedication", "dedication.rtf", "rtf"),
    ("publisher", "publisher.rtf", "rtf"),
    ("preface", "preface.md", "md"),
    ("author", "author.md", "md"),
    ("index", "index.md", "md"),
    ("appendix", "appendix.md", "md"),
    ("backcover", "pages/backcover/back.jpg", "art"),
    ("backpage", "backpage.rtf", "rtf"),
)

# Default labels, so every page renders in the book's declared language.
_LABELS = {
    "bn": {
        "by": "লিখেছেন",
        "publisher": "প্রকাশক",
        "copyright": "কপিরাইট",
        "rights": "সর্বস্বত্ব সংরক্ষিত",
        "edition": "সংস্করণ",
        "year": "বছর",
        "isbn": "আইএসবিএন",
        "dedication": "উৎসর্গ",
        "preface": "ভূমিকা",
        "author": "লেখক পরিচিতি",
        "contents": "সূচি",
        "appendix": "পরিশিষ্ট",
        "about_book": "বই সম্পর্কে",
        "poems": "কবিতা",
        "chapters": "অধ্যায়",
    },
    "en": {
        "by": "by",
        "publisher": "Publisher",
        "copyright": "Copyright",
        "rights": "All rights reserved",
        "edition": "Edition",
        "year": "Year",
        "isbn": "ISBN",
        "dedication": "Dedication",
        "preface": "Preface",
        "author": "About the Author",
        "contents": "Contents",
        "appendix": "Appendix",
        "about_book": "About the Book",
        "poems": "poems",
        "chapters": "chapters",
    },
}


def _rtf_escape(text: str) -> str:
    """Encode text for an RTF body, unicode-escaping everything non-ASCII.

    Bengali has no single-byte RTF code page, so every non-ASCII character is
    emitted as ``\\uNNNN?`` (signed 16-bit, with the required fallback char).
    """
    out: list[str] = []
    for char in text:
        code = ord(char)
        if char in {"\\", "{", "}"}:
            out.append("\\" + char)
        elif char == "\n":
            out.append("\\par\n")
        elif 32 <= code < 127:
            out.append(char)
        else:
            signed = code - 65536 if code > 32767 else code
            out.append(f"\\u{signed}?")
    return "".join(out)


def _rtf_document(lines: list[tuple[str, int, bool]]) -> str:
    """Render ``(text, font_size, bold)`` lines as a centred RTF page."""
    body = []
    for text, size, bold in lines:
        if not text:
            body.append("{\\fs20\\f4 \\par}")
            continue
        weight = "\\b " if bold else ""
        body.append(
            "{\\fs%d\\f4%s{\\ltrch %s}\\li0\\ri0\\sa0\\sb120\\fi0\\qc\\par}"
            % (size, weight, _rtf_escape(text))
        )
    header = (
        "{\\rtf1\\ansi\\ansicpg1252\\uc1\\htmautsp\\deff2"
        "{\\fonttbl{\\f0\\fcharset0 Times New Roman;}{\\f4\\fcharset0 AdorshoLipi;}}"
        "{\\colortbl\\red0\\green0\\blue0;}"
        "\\pard\\plain\\ltrpar\\itap0\n"
    )
    return header + "\n".join(body) + "\n}\n"


def _profile_json(version: Path, bookname: str) -> dict:
    """Read the canonical printer profile, then the pipeline's as a fallback."""
    for path in (
        _printer(bookname) / "profile.json",
        _pipeline(bookname) / "profile" / "publish" / "default" / "profile.json",
    ):
        data = _read_json(path)
        if isinstance(data.get("book"), dict):
            return data
    return {}


def _meta(book: dict, profile: dict) -> dict:
    """Merge identity from book.json, the book's profile, and the template.

    Precedence, most specific first: the book's own profile, then `book.json`,
    then the framework template's defaults (author, publisher, year, copyright
    line). The template is what makes an unconfigured book print with a complete
    structure instead of blank fields.
    """
    template = _template_profile()
    template_block = template.get("book", {}) if isinstance(template, dict) else {}
    block = profile.get("book", {}) if isinstance(profile, dict) else {}
    options = block.get("options", {}) if isinstance(block, dict) else {}
    template_options = template_block.get("options", {}) if isinstance(template_block, dict) else {}

    def pick(*values):
        for value in values:
            if isinstance(value, str) and value.strip():
                return value.strip()
            if isinstance(value, (int, float)):
                return str(value)
        return ""

    return {
        # The template's author is a real byline; `user_name` is a folder slug and
        # must rank below it, so a book without its own author still prints well.
        "author": pick(block.get("author"), book.get("author"),
                       template_block.get("author"), book.get("user_name")),
        "about_author": pick(block.get("about_author"), book.get("about_author"),
                             template_block.get("about_author")),
        "about_book": pick(block.get("about_book"), book.get("book_summary"),
                           template_block.get("about_book")),
        "publisher_name": pick(block.get("publisher_name"), book.get("publisher"),
                               template_block.get("publisher_name")),
        "publisher_address": pick(block.get("publisher_address"),
                                  template_block.get("publisher_address")),
        "isbn": pick(block.get("isbn"), book.get("isbn"), template_block.get("isbn")),
        "copyright": pick(block.get("copyright"), options.get("footer_text"),
                          template_block.get("copyright"), template_options.get("footer_text")),
        "year": pick(block.get("year_of_production"), book.get("year"),
                     template_block.get("year_of_production")),
        "edition": pick(block.get("edition"), template_block.get("edition")),
        "dedication": pick(block.get("dedication"), book.get("dedication"),
                           template_block.get("dedication")),
    }


def _now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _nfd(text: str) -> str:
    """Normalize Bengali to the decomposed form the books already use."""
    return unicodedata.normalize("NFD", text)


def check_bookname(bookname: str) -> str:
    name = (bookname or "").strip()
    if not name or name in {".", ".."} or any(c in name for c in '/\\:<>"|?*'):
        raise ValueError("Bookname must be a single folder name")
    return name


def latest_version(bookname: str) -> Path:
    """Return the highest-numbered published version folder of *bookname*."""
    bookname = check_bookname(bookname)
    root = _published(bookname)
    if not root.is_dir():
        raise ValueError(
            f"'{bookname}' has not been published. Run "
            f"`/book publish {bookname}` first."
        )
    versions: list[tuple[int, Path]] = []
    for path in root.iterdir():
        if not path.is_dir():
            continue
        match = VERSION_RE.fullmatch(path.name)
        if match:
            versions.append((int(match.group(1)), path))
    if not versions:
        raise ValueError(
            f"No published version found in {root}. Run "
            f"`/book publish {bookname}` first."
        )
    return max(versions, key=lambda pair: pair[0])[1]


def resolve_version(bookname: str, version: str | int | None) -> Path:
    """Resolve an optional published version name, defaulting to the latest."""
    if version is None:
        return latest_version(bookname)
    raw = str(version).strip()
    match = VERSION_RE.fullmatch(raw)
    if not match:
        raise ValueError(
            f"Invalid print version {raw!r}. Use 8 or version8."
        )
    number = int(match.group(1))
    root = _published(bookname)
    candidate = root / f"version{number}"
    if not candidate.is_dir():
        raise ValueError(
            f"Published version {number} not found for '{bookname}'."
        )
    return candidate


def _read_json(path: Path) -> dict:
    try:
        return json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        return {}


def _book_title(version: Path, bookname: str) -> str:
    book_md = version / "book.md"
    if book_md.is_file():
        for line in book_md.read_text(encoding="utf-8-sig").splitlines():
            stripped = line.strip()
            if stripped.startswith("# "):
                return stripped[2:].strip()
    return bookname


def _chapter_numbers(version: Path) -> list[str]:
    """Return version-listed chapters in the published progress order."""
    chapters_dir = version / "chapters"
    if not chapters_dir.is_dir():
        return []
    names = {p.name for p in chapters_dir.iterdir() if p.is_dir()}
    progress = _read_json(version / "progress.json")
    rows = progress.get("chapters")
    if isinstance(rows, list) and rows:
        version_match = VERSION_RE.fullmatch(version.name)
        version_number = int(version_match.group(1)) if version_match else None
        published_names = []
        for row in rows:
            if not isinstance(row, dict):
                continue
            if row.get("published") is not True and row.get("status") != "published":
                continue
            row_version = row.get("published_version")
            if version_number is not None and row_version is not None:
                try:
                    if int(row_version) != version_number:
                        continue
                except (TypeError, ValueError):
                    continue
            name = str(row.get("chapter_number") or row.get("name") or "")
            if name in names and name not in published_names:
                published_names.append(name)
        return published_names
    return sorted(names, key=lambda n: (0, int(n)) if n.isdecimal() else (1, n))


def _read_chapters(version: Path) -> list[dict]:
    """Return chapter records: title, summary, and ordered poem titles."""
    records: list[dict] = []
    for name in _chapter_numbers(version):
        folder = version / "chapters" / name
        model = _read_json(folder / "chapter.json")
        title = str(model.get("chapter_title") or model.get("title") or name).strip()
        summary = str(model.get("chapter_summary") or "").strip()
        poems: list[str] = []
        segments = model.get("segments")
        if isinstance(segments, list):
            for segment in segments:
                if not isinstance(segment, dict):
                    continue
                poem = str(segment.get("segment_title") or "").strip()
                if poem:
                    poems.append(poem)
        records.append({
            "name": name,
            "title": title,
            "summary": summary,
            "poems": poems,
        })
    return records


def _pipeline_book(bookname: str) -> dict:
    return _read_json(_pipeline(bookname) / "book.json")


def _language(book: dict) -> str:
    value = str(book.get("language") or "").strip().lower()
    return "en" if value.startswith("en") else "bn"


def _looks_like_slug(value: str) -> bool:
    """True for a folder/handle such as ``pijush`` or ``jane_doe``, not a name."""
    text = value.strip()
    return bool(re.fullmatch(r"[a-z0-9._-]+", text)) and " " not in text


def _display_name(value: str) -> str:
    """Render a slug as a display name; leave a real name untouched."""
    text = value.strip()
    if not _looks_like_slug(text):
        return text
    return " ".join(part.capitalize() for part in re.split(r"[._\-\s]+", text) if part)


def _author_name(book: dict, version: Path, bookname: str) -> tuple[str, str]:
    """Resolve the author, preferring data published with the version itself.

    Returns ``(name, source)``. A slug-shaped value (``pijush``, ``jane_doe``) is
    never printed verbatim - it is rendered as a display name and reported, so a
    placeholder handle cannot silently become the book's byline.
    """
    for label, candidate in (
        ("printer profile",
         _read_json(_printer(bookname) / "profile.json")
         .get("book", {}).get("author")),
        ("pipeline profile",
         _read_json(_pipeline(bookname) / "profile" / "publish" / "default" / "profile.json")
         .get("book", {}).get("author")),
        ("book.json", book.get("author")),
    ):
        if isinstance(candidate, str) and candidate.strip():
            return _display_name(candidate), label
    slug = book.get("user_name")
    if isinstance(slug, str) and slug.strip():
        return _display_name(slug), "user_name"
    return "", "none"


def _about_author(book: dict, version: Path, bookname: str) -> str:
    for candidate in (
        _read_json(_printer(bookname) / "profile.json")
        .get("book", {})
        .get("about_author"),
        _read_json(_pipeline(bookname) / "profile" / "publish" / "default" / "profile.json")
        .get("book", {})
        .get("about_author"),
        book.get("about_author"),
    ):
        if isinstance(candidate, str) and candidate.strip():
            return candidate.strip()
    return ""


def _toc(records: list[dict]) -> str:
    lines: list[str] = []
    for record in records:
        lines.append(f"- **{record['title']}**")
        for poem in record["poems"]:
            lines.append(f"  - {poem}")
    return "\n".join(lines)


def _summary(book: dict, records: list[dict], lang: str) -> str:
    """The book's own summary when the pipeline is present, else a plain one."""
    summary = str(book.get("book_summary") or "").strip()
    if summary:
        return summary
    titles = ", ".join(record["title"] for record in records[:3])
    if lang == "en":
        if titles:
            return f"This book gathers {len(records)} chapters, opening with {titles}."
        return "This book is a collection of poems."
    if titles:
        return f"এই বইটি {len(records)}টি অধ্যায়ের একটি সংকলন। শুরু হয় {titles} দিয়ে।"
    return "এই বইটি একটি কবিতা-সংকলন।"


def _write_page(path: Path, body: str, timestamp: str) -> None:
    """Write a stamped profile page, normalized to the books' Unicode form."""
    text = _nfd(body if body.endswith("\n") else body + "\n")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def _page_cover(title: str, meta: dict, lang: str) -> str:
    labels = _LABELS[lang]
    lines: list[tuple[str, int, bool]] = [("", 20, False)]
    lines.append((title, 46, True))
    lines.append(("", 20, False))
    if meta["author"]:
        lines.append((meta["author"], 26, False))
    lines.append(("", 20, False))
    if meta["publisher_name"]:
        lines.append((meta["publisher_name"], 20, False))
    return _rtf_document(lines)


def _page_title(title: str, meta: dict, lang: str) -> str:
    labels = _LABELS[lang]
    lines: list[tuple[str, int, bool]] = [(title, 40, True), ("", 20, False)]
    if meta["author"]:
        lines.append((f"{labels['by']} {meta['author']}", 24, False))
    if meta["publisher_name"]:
        lines.append(("", 20, False))
        lines.append((meta["publisher_name"], 20, False))
    return _rtf_document(lines)


def _page_copyright(meta: dict, lang: str) -> str:
    labels = _LABELS[lang]
    lines: list[tuple[str, int, bool]] = [("", 20, False)]
    if meta["copyright"]:
        lines.append((meta["copyright"], 20, False))
    else:
        lines.append((f"© {meta['year'] or ''} {meta['author']}".strip(), 20, False))
        lines.append((labels["rights"], 20, False))
    lines.append(("", 20, False))
    if meta["publisher_name"]:
        lines.append((f"{labels['publisher']}: {meta['publisher_name']}", 20, False))
    for key, label in (("publisher_address", None), ("isbn", "isbn"),
                       ("edition", "edition"), ("year", "year")):
        if meta.get(key):
            prefix = f"{labels[label]}: " if label else ""
            lines.append((f"{prefix}{meta[key]}", 20, False))
    return _rtf_document(lines)


def _page_dedication(meta: dict, lang: str) -> str:
    labels = _LABELS[lang]
    text = meta["dedication"] or labels["dedication"]
    lines: list[tuple[str, int, bool]] = [("", 20, False), (text, 28, False)]
    return _rtf_document(lines)


def _page_publisher(meta: dict, lang: str) -> str:
    labels = _LABELS[lang]
    lines: list[tuple[str, int, bool]] = [("", 20, False)]
    if meta["publisher_name"]:
        lines.append((f"{labels['publisher']}: {meta['publisher_name']}", 20, False))
    if meta["publisher_address"]:
        lines.append((meta["publisher_address"], 20, False))
    if not meta["publisher_name"] and not meta["publisher_address"]:
        lines.append(("", 20, False))
    return _rtf_document(lines)


def _page_backpage(title: str, meta: dict, lang: str, records: list[dict]) -> str:
    labels = _LABELS[lang]
    lines: list[tuple[str, int, bool]] = [("", 20, False)]
    about = meta["about_book"]
    if about:
        lines.append((labels["about_book"], 22, True))
        lines.append(("", 20, False))
        for chunk in _wrap(about, 70):
            lines.append((chunk, 20, False))
    lines.append(("", 20, False))
    lines.append((f"{title} · {len(records)} {labels['chapters']}", 20, False))
    if meta["author"]:
        lines.append((meta["author"], 20, False))
    return _rtf_document(lines)


def _wrap(text: str, width: int) -> list[str]:
    """Break text into lines near *width* characters, on word boundaries."""
    words = text.split()
    lines: list[str] = []
    current = ""
    for word in words:
        if not current:
            current = word
        elif len(current) + 1 + len(word) <= width:
            current += " " + word
        else:
            lines.append(current)
            current = word
    if current:
        lines.append(current)
    return lines or [""]


def _page_appendix(title: str, book: dict, records: list[dict], lang: str) -> str:
    """Appendix: the book's material notes, derived from its own declarations."""
    labels = _LABELS[lang]
    lines: list[str] = [f"# {labels['appendix']}", "", f"## {title}", ""]
    era = str(book.get("era") or "").strip()
    genre = str(book.get("generic") or book.get("genre") or "").strip()
    if genre:
        lines.append(f"- **{'ধরন' if lang == 'bn' else 'Genre'}:** {genre}")
    if era:
        lines.append(f"- **{'কাল' if lang == 'bn' else 'Setting'}:** {era}")
    themes = book.get("themes")
    if isinstance(themes, list) and themes:
        joined = " · ".join(str(t).strip() for t in themes if str(t).strip())
        if joined:
            lines.append(f"- **{'বিষয়' if lang == 'bn' else 'Themes'}:** {joined}")
    lines.append("")
    lines.append(f"## {labels['contents']}")
    lines.append("")
    for position, record in enumerate(records, 1):
        lines.append(f"{position}. **{record['title']}**")
        for poem in record["poems"]:
            lines.append(f"   - {poem}")
    lines.append("")
    return "\n".join(lines)


def _template_profile() -> dict:
    """Read the framework's reference print profile, or ``{}`` when absent."""
    return _read_json(TEMPLATE_PROFILE)


def _book_storyline(bookname: str) -> str:
    """Read the book's storyline — the authority on what the cover may depict.

    The storyline declares the book's world: its objects, season, and imagery. The
    print agent must derive the cover from it, never from a generic default.
    """
    for path in (
        _pipeline(bookname) / "storyline.md",
        PIPELINE_ROOT / bookname / "backlog" / "storyline.md",
        BOOKS_ROOT / "workspaces" / "projects" / bookname / "backlog" / "storyline.md",
        BOOKS_ROOT / "workspaces" / "backlog" / bookname / "storyline.md",
    ):
        if path.is_file():
            try:
                return path.read_text(encoding="utf-8-sig")
            except OSError:
                continue
    return ""


# What a storyline may name, and the motif/palette each implies. Matching is done
# on the book's own words, so the cover follows the book rather than a template.
# Most specific objects come first: a book naming both a waterfall and a forest
# gets the waterfall, because that is the image the storyline leads with.
_STORY_OBJECTS = (
    # `weight` breaks ties: a specific landmark (a waterfall) outranks the general
    # setting that merely surrounds it (the forest), while first-mention order still
    # decides between objects of comparable weight.
    (("ঝরনা", "ঝর্ণা", "waterfall", "জলপ্রধান"),
     {"motif": "waterfall", "sky": "#12302c", "ground": "#06110f",
      "light": "pale_bone", "haze": "river_steel"}, 3),
    (("ভাঙা মন্দির", "ভগ্ন মন্দির", "মন্দির", "temple", "ruin"),
     {"motif": "arch", "sky": "#2a2723", "ground": "#0d0c0b",
      "light": "old_gold", "haze": "mist"}, 3),
    (("শ্যাওলা", "শৈবাল", "moss", "lichen"),
     {"motif": "moss_wall", "sky": "#243a26", "ground": "#0a120a",
      "light": "moss", "haze": "deep_forest"}, 2),
    (("পাথর", "শিলা", "প্রস্তর", "stone", "rock"),
     {"motif": "still_water", "sky": "#2a2e30", "ground": "#0b0d0e",
      "light": "ash_blue", "haze": "wet_stone"}, 2),
    (("শাল", "শালবন", "বন", "অরণ্য", "forest", "jungle"),
     {"motif": "canopy", "sky": "#1c3324", "ground": "#070f0a",
      "light": "old_gold", "haze": "deep_forest"}, 1),
    (("ফুল", "পুষ্প", "পলাশ", "শিমুল", "flower", "blossom"),
     {"motif": "blossom", "sky": "#2c1c1a", "ground": "#0d0707",
      "light": "ember", "haze": "rust"}, 2),
)


# Human-readable names for each object, used to compose the visual thesis.
_OBJECT_LABELS = {
    "waterfall": {"bn": "ঝরনা", "en": "waterfall"},
    "arch": {"bn": "ভাঙা মন্দিরের প্রাচীর", "en": "ruined temple wall"},
    "moss_wall": {"bn": "শ্যাওলার আস্তরণ", "en": "moss-covered stone"},
    "still_water": {"bn": "স্থির জল", "en": "still water"},
    "canopy": {"bn": "শালবনের ছাউনি", "en": "sal canopy"},
    "blossom": {"bn": "ঋতুর ফুল", "en": "seasonal blossom"},
}

_THESIS = {
    "bn": "{objects} — আলো তার ভেতর দিয়ে পড়ে, কোনো সাক্ষী ছাড়াই।",
    "en": "{objects} — light falling through, without a witness.",
}


def _join_objects(labels: list[str], lang: str) -> str:
    """Join object names naturally in the book's language."""
    labels = [label for label in labels if label]
    if not labels:
        return ""
    if len(labels) == 1:
        return labels[0]
    joiner = " ও " if lang == "bn" else " and "
    return ", ".join(labels[:-1]) + joiner + labels[-1]


def derive_art_brief(bookname: str, book: dict) -> dict:
    """Derive the cover brief from the book's own storyline.

    This is what makes a cover belong to its book. The storyline decides which
    objects may appear and in what season; ``book.json`` supplies the language,
    genre and era. The brief is always produced — a book whose storyline names
    nothing recognisable still gets a brief built from its title and genre, so
    ``cover-brief.json`` exists on every print run.

    Returns a brief shaped like ``cover-brief.json`` (``thesis``, ``source``,
    ``front``, ``back``).
    """
    storyline = _book_storyline(bookname)
    title = str(book.get("book_long_title") or book.get("book_name") or bookname).strip()
    lang = _language(book)
    lowered = storyline.lower()

    hits: list[tuple[int, int, dict]] = []
    for keywords, mapping, weight in _STORY_OBJECTS:
        positions = [lowered.find(word.lower()) for word in keywords if word.lower() in lowered]
        if positions:
            hits.append((weight, min(positions), mapping))

    # Rank by specificity first, then by where the book first names the object: a
    # waterfall outranks the forest around it, and among equals the image the
    # storyline leads with wins. Two objects carry the front; the rest inform the
    # back tone, so the cover stays legible instead of cluttered.
    hits.sort(key=lambda triple: (-triple[0], triple[1]))
    chosen = [mapping for _, _, mapping in hits] or [
        {"motif": "canopy", "sky": "#1c3324", "ground": "#070f0a",
         "light": "old_gold", "haze": "deep_forest"}
    ]

    front = dict(chosen[0])
    front["motifs"] = [mapping["motif"] for mapping in chosen[:2]]
    front["light"] = next(
        (mapping["light"] for mapping in chosen if mapping["motif"] == "waterfall"),
        chosen[0]["light"],
    )
    front["haze"] = chosen[0]["haze"]

    # A later object becomes the quieter back tone.
    back_object = chosen[1] if len(chosen) > 1 else front
    back = {"sky": back_object["sky"], "ground": back_object["ground"]}

    # Season drives mood: the book's era and its flowers decide the light.
    season_words = {
        "still": ("বসন্ত", "spring", "শীত", "winter", "নীরব", "silence"),
        "ominous": ("কালবৈশাখী", "ঝড়", "storm", "বর্ষা", "monsoon"),
    }
    mood = "still"
    for candidate, words in season_words.items():
        if any(word.lower() in lowered for word in words):
            mood = candidate
            break
    front["mood"] = mood

    # The thesis names the objects actually drawn, so it describes this cover and
    # not a generic idea of one.
    labels = [
        _OBJECT_LABELS.get(motif, {}).get(lang, motif)
        for motif in front["motifs"]
    ]
    joined = _join_objects(labels, lang)
    thesis = (
        _THESIS[lang].format(objects=joined)
        if joined
        else f"{title} — {book.get('generic') or book.get('genre') or ''}".strip(" —")
    )

    return {
        "thesis": thesis,
        "source": "storyline" if hits else "fallback",
        "front": front,
        "back": back,
    }


def _page_plan(profile: dict) -> list[tuple[str, str, str]]:
    """Resolve the pages to write: ``[(slot, relative path, kind), ...]``.

    The book's own profile decides the page list and order when it declares one;
    every referenced page is mapped onto the slot this agent knows how to fill.
    A profile without a page list (or with no profile at all) falls back to the
    template's canonical page order, so the output always matches what the
    printer expects.
    """
    by_folder = {value[0].rsplit("/", 1)[0]: key for key, value in PAGE_SLOTS.items()}
    by_file = {value[0]: key for key, value in PAGE_SLOTS.items()}

    def slots_from(pages) -> list[tuple[str, str, str]]:
        resolved: list[tuple[str, str, str]] = []
        seen: set[str] = set()
        for entry in sorted(
            (e for e in pages if isinstance(e, dict)),
            key=lambda e: e.get("order") or 0,
        ):
            # A page entry may name its files explicitly (the template's
            # publisher folder lists title/copyright/dedicate/publisher RTFs).
            # Those children are the real pages, so resolve them before falling
            # back to the folder-level slot.
            matched_children = False
            for child in entry.get("paths") or []:
                target = str(child.get("file_path") or "")
                slot = by_file.get(target)
                if slot and slot not in seen:
                    seen.add(slot)
                    resolved.append((slot, PAGE_SLOTS[slot][0], PAGE_SLOTS[slot][1]))
                    matched_children = True
            if matched_children:
                continue
            folder = str(entry.get("file_path") or "").rstrip("/")
            slot = by_folder.get(folder)
            if slot and slot not in seen:
                seen.add(slot)
                resolved.append((slot, PAGE_SLOTS[slot][0], PAGE_SLOTS[slot][1]))
        return resolved

    book = profile.get("book", {}) if isinstance(profile, dict) else {}
    declared = book.get("pages") if isinstance(book, dict) else None
    plan: list[tuple[str, str, str]] = []
    if isinstance(declared, list) and declared:
        plan = slots_from(declared)

    if not plan:
        template = _template_profile()
        template_pages = (template.get("book") or {}).get("pages") if template else None
        if isinstance(template_pages, list) and template_pages:
            plan = slots_from(template_pages)

    if not plan:
        plan = [(slot, PAGE_SLOTS[slot][0], PAGE_SLOTS[slot][1]) for slot in PAGE_SLOTS]

    # The reference page list has no author-bio slot, but a printed book needs
    # one. Add it after the blurb/preface so the byline always travels with the
    # book, without disturbing the template's own page order.
    if not any(slot == "author" for slot, _, _ in plan):
        anchor = next((i for i, (slot, _, _) in enumerate(plan) if slot == "blurb"), -1)
        plan.insert(anchor + 1, ("author", "pages/author/author.md", "md"))
    return plan


def _template_page_rtf(slot_file: str) -> str | None:
    """Return a shipped template page design (RTF) for the slot, if one exists."""
    candidates = {
        "pages/publisher/title.rtf": "publisher/title.rtf",
        "pages/publisher/copyright.rtf": "publisher/copyright.rtf",
        "pages/publisher/dedicate.rtf": "publisher/dedicate.rtf",
        "pages/publisher/publisher.rtf": "publisher/publisher.rtf",
    }
    relative = candidates.get(slot_file)
    if not relative:
        return None
    path = TEMPLATE_PAGES / relative
    if not path.is_file():
        return None
    return path.read_text(encoding="utf-8-sig")


def _art_size(profile: dict) -> tuple[int, int]:
    """Derive the cover canvas from the profile's page geometry at 300 dpi.

    Falls back to the template's front-cover size (1679 x 2558) when the profile
    carries no page setup.
    """
    book = profile.get("book", {}) if isinstance(profile, dict) else {}
    options = book.get("options", {}) if isinstance(book, dict) else {}
    width_mm = options.get("page_width_mm")
    height_mm = options.get("page_height_mm")
    try:
        width_mm = float(width_mm)
        height_mm = float(height_mm)
    except (TypeError, ValueError):
        return cover_art.DEFAULT_SIZE
    if width_mm <= 0 or height_mm <= 0:
        return cover_art.DEFAULT_SIZE
    dpi = 300.0
    return (int(round(width_mm / 25.4 * dpi)), int(round(height_mm / 25.4 * dpi)))


def build(bookname: str, version: Path | str | int | None = None) -> tuple[Path, list[Path]]:
    """Write the print-profile pages for *bookname*.

    Every page is generated in the language declared by the pipeline
    ``book.json`` (``language``), falling back to Bengali. Front/back matter is
    written as RTF for the printer; preface, author, index and appendix are
    Markdown. Only ``profile/`` is written - published prose is never touched.

    Returns the version folder and the written page paths.
    """
    bookname = check_bookname(bookname)
    if isinstance(version, (str, int)):
        version = resolve_version(bookname, version)
    else:
        version = version or latest_version(bookname)
    if not version.is_dir():
        raise ValueError(f"Published version not found: {version}")

    book = _pipeline_book(bookname)
    lang = _language(book)
    records = _read_chapters(version)
    if not records:
        raise ValueError(
            f"{version} has no published chapters; nothing to build a profile from."
        )

    title = _book_title(version, bookname)
    printer = _printer(bookname)
    printer.mkdir(parents=True, exist_ok=True)
    profile_dir = printer
    canonical_profile = printer / "profile.json"
    if not canonical_profile.is_file():
        pipeline_profile = _pipeline(bookname) / "profile" / "publish" / "default" / "profile.json"
        if pipeline_profile.is_file():
            shutil.copy2(pipeline_profile, canonical_profile)
            if (pipeline_profile.parent / "pages").is_dir():
                for source in (pipeline_profile.parent / "pages").rglob("*"):
                    if not source.is_file():
                        continue
                    target = printer / "pages" / source.relative_to(pipeline_profile.parent / "pages")
                    if not target.exists():
                        target.parent.mkdir(parents=True, exist_ok=True)
                        shutil.copy2(source, target)
        elif TEMPLATE_DIR.is_dir():
            shutil.copy2(TEMPLATE_DIR / "profile.json", canonical_profile)
            template_pages = TEMPLATE_DIR / "pages"
            if template_pages.is_dir():
                for source in template_pages.rglob("*"):
                    if not source.is_file():
                        continue
                    target = printer / "pages" / source.relative_to(template_pages)
                    if not target.exists():
                        target.parent.mkdir(parents=True, exist_ok=True)
                        shutil.copy2(source, target)
        else:
            canonical_profile.write_text(
                json.dumps({"version": 3, "name": "default", "book": {}}, indent=2)
                + "\n",
                encoding="utf-8",
            )

    # The canonical profile must always say which book and published version it
    # describes, so a copy read on its own - or handed to a printer - is
    # traceable. A template or legacy copy leaves the block null.
    profile = _profile_json(version, bookname)
    if canonical_profile.is_file():
        stamp = _read_json(canonical_profile)
        stamp["source"] = {
            "book_name": bookname,
            "source_format": "published",
            "source_path": bookname,
            "version": int(VERSION_RE.fullmatch(version.name).group(1)),
        }
        # A template copy names no book, so the profile's own title and footer
        # are filled from the book plan. Values the book already set are kept.
        block = stamp.setdefault("book", {})
        options = block.setdefault("options", {})
        if not block.get("display_name"):
            block["display_name"] = book.get("book_long_title") or book.get("book_name") or bookname
        if not options.get("footer_text"):
            options["footer_text"] = block["display_name"]
        canonical_profile.write_text(
            json.dumps(stamp, indent=2, ensure_ascii=False) + "\n",
            encoding="utf-8",
            newline="\n",
        )
        profile = stamp
    meta = _meta(book, profile)
    if not meta["author"]:
        meta["author"], author_source = _author_name(book, version, bookname)
    else:
        author_source = "profile"
    if not meta["author"]:
        meta["author"] = "—"
    else:
        meta["author"] = _display_name(meta["author"])
    if meta["about_author"]:
        meta["about_author"] = meta["about_author"].strip()
    total_poems = sum(len(record["poems"]) for record in records) or len(records)
    timestamp = _now()

    preface = _PREFACE[lang].format(
        summary=_summary(book, records, lang),
        chapters=len(records),
        count=total_poems,
        toc=_toc(records),
    )
    about = meta["about_author"]
    if about:
        author_body = (
            f"# {'লেখক পরিচিতি' if lang == 'bn' else 'About the Author'}\n\n"
            f"**{meta['author']}**\n\n{about}\n"
        )
    else:
        author_body = _AUTHOR_FALLBACK[lang].format(author=meta["author"])
    if author_source in {"user_name", "pipeline profile", "version profile"} and _looks_like_slug(
        str(book.get("user_name") or "")
    ):
        print(
            f"Note: author resolved from '{author_source}' as '{meta['author']}'. "
            f"Set a real name in the print profile or book.json author for a proper byline."
        )
    entries = "\n".join(
        f"{position}. **{record['title']}** — {len(record['poems'])} "
        f"{'কবিতা' if lang == 'bn' else 'poems'}"
        for position, record in enumerate(records, 1)
    )
    index_body = _INDEX_HEADER[lang].format(entries=entries)

    bodies = {
        "cover_text": _page_cover(title, meta, lang),
        "title": _page_title(title, meta, lang),
        "copyright": _page_copyright(meta, lang),
        "dedication": _page_dedication(meta, lang),
        "publisher": _page_publisher(meta, lang),
        "preface": preface,
        "author": author_body,
        "index": index_body,
        "appendix": _page_appendix(title, book, records, lang),
        "backpage": _page_backpage(title, meta, lang, records),
    }
    # Template slots reuse the generated content under the template's own file
    # names, so a profile written against the reference page list resolves.
    bodies.update({
        "blurb": preface,
        "publisher.title": bodies["title"],
        "publisher.copyright": bodies["copyright"],
        "publisher.dedicate": bodies["dedication"],
        "publisher.publisher": bodies["publisher"],
        "content": f"# {title}\n\n{_toc(records)}\n",
    })

    written: list[Path] = []

    # Cover art is ALWAYS generated by this command — an artistic abstract derived
    # from the book itself. Any cover already present in the profile (the
    # template's stock photo, or an earlier copy) is overwritten, so a printed
    # book never ships with borrowed art. Both images come from one render so the
    # front and back share the same palette and light.
    plan = _page_plan(profile)
    art_targets = [filename for _, filename, kind in plan if kind == "art"]
    book_block = profile.get("book", {}) if isinstance(profile, dict) else {}
    options = book_block.get("options", {}) if isinstance(book_block, dict) else {}
    for key in ("front_cover_image_path", "back_cover_image_path"):
        relative = (
            "pages/cover/front.jpg"
            if key == "front_cover_image_path"
            else "pages/backcover/back.jpg"
        )
        value = options.get(key)
        if key == "front_cover_image_path" or (
            isinstance(value, str) and value.strip()
        ):
            if relative not in art_targets:
                art_targets.append(relative)
    if art_targets:
        # The art brief lives with the cover it describes; the older profile-root
        # location is still read so an existing brief is never silently ignored.
        brief_path = next(
            (path for path in (
                profile_dir / "pages" / "cover" / "cover-brief.json",
                profile_dir / "cover-brief.json",
            ) if path.is_file()),
            profile_dir / "pages" / "cover" / "cover-brief.json",
        )
        brief = cover_art.load_brief(brief_path)
        # The brief is ALWAYS materialised on every print run. Its thesis is always
        # re-derived from the book, so it describes the objects this run draws; any
        # hand-set palette or composition is preserved on top of the derivation.
        derived_brief = derive_art_brief(bookname, book)
        if brief:
            merged = dict(derived_brief)
            for section in ("front", "back"):
                merged_section = dict(derived_brief.get(section, {}))
                merged_section.update(
                    {k: v for k, v in (brief.get(section) or {}).items() if v}
                )
                merged[section] = merged_section
            # A hand-written thesis wins only if the derivation produced none.
            merged["thesis"] = derived_brief.get("thesis") or brief.get("thesis")
            brief = merged
        else:
            brief = derived_brief
        # Always write the brief beside the cover it describes, so the art is
        # reproducible and reviewable on its own.
        brief_path.parent.mkdir(parents=True, exist_ok=True)
        brief_path.write_text(
            json.dumps(brief, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
        )
        origin = brief.get("source", "storyline")
        try:
            brief_location = brief_path.relative_to(PUBLISHED_ROOT).as_posix()
        except ValueError:
            brief_location = brief_path.as_posix()
        print(f"Note: cover brief written from {origin} "
              f"({brief_location})")
        front, back = cover_art.render(bookname, _art_size(profile), brief)
        pairs = {"cover": front, "backcover": back}
        for relative in art_targets:
            key = "backcover" if "backcover" in relative.replace("\\", "/") else "cover"
            target = profile_dir / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            pairs[key].save(target, "JPEG", quality=92, optimize=True, dpi=(300, 300))

    for page, filename, kind in plan:
        path = profile_dir / filename
        if kind == "art":
            if path.is_file():
                written.append(path)
            continue
        body = bodies.get(page)
        if body is None:
            continue
        if kind == "md":
            lines = body.splitlines()
            heading = lines[0] if lines and lines[0].startswith("# ") else f"# {title}"
            rest = (
                "\n".join(lines[1:]).strip()
                if lines and lines[0].startswith("# ")
                else body.strip()
            )
            body = (
                f"{heading}\n\n- **updated_by:** {AGENT}\n- **updated_date:** {timestamp}\n\n{rest}\n"
            )
        _write_page(path, body, timestamp)
        written.append(path)
    progress_source = version / "progress.json"
    if progress_source.is_file():
        printer = _printer(bookname)
        printer.mkdir(parents=True, exist_ok=True)
        shutil.copy2(progress_source, printer / "progress.json")
    return version, written


def main(argv: list[str] | list[object] | None = None) -> int:
    import argparse

    parser = argparse.ArgumentParser(
        prog="print_profile.py",
        description="Build the canonical printer setup for a named or latest published version.",
    )
    parser.add_argument("bookname")
    parser.add_argument("version", nargs="?", help="Published version, such as 8 or version8")
    parser.add_argument(
        "--version",
        dest="version_flag",
        metavar="N",
        help="Published version, such as 8 or version8.",
    )
    args = parser.parse_args([str(a) for a in (argv if argv is not None else _sys.argv[1:])])
    try:
        version, written = build(args.bookname, args.version_flag or args.version)
    except (OSError, ValueError) as error:
        parser.exit(1, f"ERROR: {error}\n")
    print(f"Print profile for {args.bookname} ({version.name}):")
    for path in written:
        try:
            print(f"  - {path.relative_to(PUBLISHED_ROOT).as_posix()}")
        except ValueError:
            print(f"  - {path.as_posix()}")
    progress_copy = _printer(args.bookname) / "progress.json"
    if progress_copy.is_file():
        print(f"  - progress snapshot: {progress_copy}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
