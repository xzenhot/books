from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import write  # noqa: E402


def test_duplicate_plain_preamble_keeps_the_final_markdown_block():
    opening = "সত্য কেবল স্থিরতার নীরবতার গভীরে বাস করে।"
    body = (
        "বনপথ ছেড়ে এসে থামলো সে, ভাঙা প্রাঙ্গণের প্রান্তে। "
        "ঝুঁকে পড়া দ্বার, খসে যাওয়া বেদি মানুষের শ্রমের চিহ্ন। "
        "এই দীর্ঘ বাক্যটি কেবল পরীক্ষার জন্য, যেন সম্পূর্ণ অনুচ্ছেদটি"
        " পুনরাবৃত্তি শনাক্ত করার বিশ শব্দের সীমা অতিক্রম করে।"
    )
    markdown = (
        "## ভাঙা দ্বারের নিঃশ্বাস\n"
        f"## {opening}\n"
        f"{body}\n"
        "## সারাংশঃ\n"
        "পথিক মন্দিরের নীরবতায় স্থির হয়।"
    )
    response = f"{opening}\n{body}\n\n{markdown}"

    assert write._strip_duplicate_markdown_preamble(response) == markdown


def test_single_markdown_poem_is_not_trimmed():
    markdown = "## Segment title\n\nA complete poem.\n\n## Summary\nOne-line summary."

    assert write._strip_duplicate_markdown_preamble(markdown) == markdown


def test_poetry_length_counts_exclude_title_and_summary():
    markdown = "## Segment title\n\none two three\n\n## Summary\nfour five six"

    assert write._count_body_words(markdown) == 3


def test_plain_text_poem_length_keeps_first_line():
    assert write._count_body_words("first line\nsecond line") == 4


def test_poetry_assembler_does_not_duplicate_segment_title(tmp_path):
    chapter = tmp_path / "chapters" / "1"
    segment = chapter / "segments" / "1"
    writer_dir = segment / "writer"
    writer_dir.mkdir(parents=True)
    title = "Segment title"
    (chapter / "chapter.json").write_text('{"chapter_title":"Chapter title"}', encoding="utf-8")
    (segment / "segment.json").write_text(
        '{"segment_title":"Segment title"}', encoding="utf-8"
    )
    (writer_dir / "segment.md").write_text(
        "## Segment title\n\nA complete poem.\n\n## Summary\nOne-line summary.",
        encoding="utf-8",
    )

    assembled = write._assemble_poetry_chapter(chapter, 1, [])

    assert assembled.startswith(f"# {title}\n")
    assert assembled.count("Segment title") == 1


def test_legacy_pipeline_prompt_gets_authoritative_output_contract(tmp_path, monkeypatch):
    prompt_dir = tmp_path / "write-poetry"
    prompt_dir.mkdir()
    (prompt_dir / "system_prompt_bn.md").write_text("Legacy headings.", encoding="utf-8")
    (prompt_dir / "system_prompt_en.md").write_text("Legacy headings.", encoding="utf-8")
    (prompt_dir / "user_prompt_template.md").write_text(
        "Write {title} ({summary_heading}): {context}", encoding="utf-8"
    )
    monkeypatch.setattr(write, "_ACTIVE_DIR", None)
    monkeypatch.setattr(write, "SYSTEM_PROMPT_BN", "")
    monkeypatch.setattr(write, "SYSTEM_PROMPT_EN", "")
    monkeypatch.setattr(write, "USER_PROMPT_TEMPLATE", "")

    write.load_templates("poetry", tmp_path)
    prompt = write.build_prompt("poem context", 1, language="en", title="Title")

    assert write.POETRY_OUTPUT_MARKER in write.SYSTEM_PROMPT_BN
    assert write.POETRY_OUTPUT_MARKER in write.SYSTEM_PROMPT_EN
    assert "Summary" in prompt
    assert write.POETRY_OUTPUT_MARKER in prompt


def test_prompt_loader_strips_workspace_audit_metadata(tmp_path, monkeypatch):
    (tmp_path / "prompt.md").write_text(
        "- **updated_by:** write\n- **updated_date:** 2026-12-15T08:28:51Z\n\nPrompt text.",
        encoding="utf-8",
    )
    monkeypatch.setattr(write, "_ACTIVE_DIR", tmp_path)

    assert write._load_text("prompt.md") == "Prompt text."
