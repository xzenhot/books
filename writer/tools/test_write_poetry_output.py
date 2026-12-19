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


def test_anthology_length_counts_all_poems_but_no_titles_or_summaries():
    anthology = (
        "# First poem\n\none two three\n\n## Summary\nfirst summary\n\n"
        "# Second poem\n\nfour five\n\n## সারাংশঃ\nsecond summary"
    )

    assert write._count_anthology_body_words(anthology) == 5


def test_plain_text_poem_length_keeps_first_line():
    assert write._count_body_words("first line\nsecond line") == 4


def test_word_target_band_is_twenty_percent():
    assert write._word_target_bounds(100) == (80, 120)


def test_poem_at_lower_word_target_boundary_is_not_extended(monkeypatch):
    def unexpected_extension(*args, **kwargs):
        raise AssertionError("an in-band poem should not be extended")

    monkeypatch.setattr(write, "run_ollama", unexpected_extension)
    poem = " ".join(["word"] * 80)

    result = write._ensure_length(1, poem, 100, "en", "model", "")

    assert result == poem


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
    prompt = write.build_prompt(
        "poem context", 1, language="en", title="Title", word_target=100
    )

    assert write.POETRY_OUTPUT_MARKER in write.SYSTEM_PROMPT_BN
    assert write.POETRY_OUTPUT_MARKER in write.SYSTEM_PROMPT_EN
    assert write.BOOKSEED_MARKER in write.SYSTEM_PROMPT_BN
    assert write.BOOKSEED_MARKER in write.SYSTEM_PROMPT_EN
    assert write.WORD_TARGET_MARKER in write.SYSTEM_PROMPT_BN
    assert write.WORD_TARGET_MARKER in write.SYSTEM_PROMPT_EN
    assert "Summary" in prompt
    assert write.POETRY_OUTPUT_MARKER in prompt
    assert "80–120 words inclusive" in prompt


def test_pipeline_bookseed_is_loaded_and_added_as_a_separate_prompt_section(
    tmp_path, monkeypatch
):
    pipeline = tmp_path / "pipeline"
    chapter = pipeline / "chapters" / "1"
    chapter.mkdir(parents=True)
    seed = "শালবন\nমাইকোরাইজা\nবনের ছাউনির স্তর"
    (pipeline / "bookseed.md").write_text(seed, encoding="utf-8")
    monkeypatch.setattr(write, "USER_PROMPT_TEMPLATE", "Chapter context:\n{context}")
    monkeypatch.setattr(write, "_ACTIVE_DIR", None)

    bookseed = write.load_bookseed(chapter)
    prompt = write.build_prompt("Chapter model", 1, bookseed=bookseed)

    assert bookseed == seed
    assert "Chapter model" in prompt
    assert write.BOOKSEED_MARKER in prompt
    assert seed in prompt


def test_novel_segment_prompt_receives_bookseed(monkeypatch):
    seed = "শালবন\nবাঁকা শিকড়"
    monkeypatch.setattr(
        write, "USER_PROMPT_SEGMENT_TEMPLATE", "Chapter context:\n{context}"
    )

    prompt = write.build_segment_prompt(
        "Chapter model", 1, 1, 2, 500, "", bookseed=seed
    )

    assert write.BOOKSEED_MARKER in prompt
    assert seed in prompt
    assert "400–600 words inclusive" in prompt


def test_system_prompt_keeps_override_additional_to_style_tone(monkeypatch):
    monkeypatch.setattr(write, "SYSTEM_PROMPT_EN", "Base writer instructions.")
    monkeypatch.setattr(write, "load_subjects", lambda: "")

    prompt = write.build_system_prompt(
        "en", override="Add a required opening.", style="Selected style tone."
    )

    assert "not a replacement for the resolved style's voice or tone" in prompt
    assert prompt.index("Add a required opening.") < prompt.index("Selected style tone.")


def test_system_prompt_places_the_gist_above_other_story_guidance(monkeypatch):
    monkeypatch.setattr(write, "SYSTEM_PROMPT_EN", "Base writer instructions.")
    monkeypatch.setattr(write, "SYSTEM_PROMPT_BN", "লেখার মূল নির্দেশনা।")
    monkeypatch.setattr(write, "load_subjects", lambda: "")

    english = write.build_system_prompt(
        "en", gist="The canonical plot.", storyline="Theme notes.",
        style="Selected style tone.",
    )
    bengali = write.build_system_prompt(
        "bn", gist="মূল কাহিনি।", storyline="থিমের নোট।",
        style="নির্বাচিত শৈলী।",
    )

    assert "CANONICAL STORY GIST — HIGHEST STORY AUTHORITY" in english
    assert "return only GIST_CONFLICT:" in english
    assert english.index("Selected style tone.") < english.index(
        "CANONICAL STORY GIST — HIGHEST STORY AUTHORITY"
    )
    assert "chapter model, segment plan" in english
    assert "ক্যানোনিক্যাল গল্পের gist — গল্পের সর্বোচ্চ কর্তৃত্ব" in bengali
    assert "শুধু GIST_CONFLICT:" in bengali
    assert bengali.index("নির্বাচিত শৈলী।") < bengali.index(
        "ক্যানোনিক্যাল গল্পের gist — গল্পের সর্বোচ্চ কর্তৃত্ব"
    )


def test_prompt_loader_strips_workspace_audit_metadata(tmp_path, monkeypatch):
    (tmp_path / "prompt.md").write_text(
        "- **updated_by:** write\n- **updated_date:** 2026-12-15T08:28:51Z\n\nPrompt text.",
        encoding="utf-8",
    )
    monkeypatch.setattr(write, "_ACTIVE_DIR", tmp_path)

    assert write._load_text("prompt.md") == "Prompt text."
