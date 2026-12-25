---
name: poetry
description: Write or rewrite a poetry chapter as a collection of independent poems — one poem per segment. Every segment is its own complete, standalone poem, authored from its own segments/<m>/segment.json (segment_title, segment_summary, word_target, segment_enrichment), written to segments/<m>/writer/segment.md, and assembled into chapters/<n>/chapter.md as an anthology. A segment_count: 1 chapter is a single poem. Driven by the chapter's chapter.json, honoring the assigned signature and theme. Applies the transformer style from `.framework/editor/poetry/styles/<style>/style.md` (default `pijush`) as the voice and tone authority; applies any human override as additional craft constraints within that voice.
---

# Poetry Write — One Poem Per Segment

## Audit Metadata

This skill writes only `chapters/<n>/chapter.md`, its segment poems under
`chapters/<n>/segments/<m>/writer/`, and their history/version
snapshots, all inside the exempt `chapters/**` tree, so it stamps no audit
fields. If it ever writes a non-chapter `.md`/`.json`, stamp it as the invoking
write agent per `.framework/rules/audit-metadata.md`.

Use this skill for a poetry pipeline to write (or rewrite) one chapter's core content so it becomes deeper, more finished, and more human — always in the resolved transformer style from `.framework/editor/poetry/styles/<style>/style.md` (default `pijush`).

## Execution Route

The write agent invokes this skill only for an `online` write. In that route,
perform the required reads and writes directly; never invoke Python, the
repository CLI, or a helper script. For an `offline` write, the write agent
resolves and runs `python writer/tools/book.py write ...` after confirmation; this
skill is not invoked because the CLI owns the complete offline write. The
offline Python writer must enforce the same project-gist guardrail and stop if
the gist is missing or empty.

**A poetry chapter is an anthology of independent poems, not one long poem.** Each
segment is its **own complete poem** with its own title, subject, and closing —
never a stanza or continuation of the previous segment, and never the same poem
re-stated. When `chapter.json` declares `segment_count` (or its `segments[]` plan
holds more than one record), compose **one full poem per segment**:

- Segment `m` is authored entirely from `segments/<m>/segment.json` — its
  `segment_title`, `segment_summary`, `word_target`, and `segment_enrichment`
  (`angle`, `story_option`, `subject_rotation`, `sensory_detail`,
  `research_question`, `structural_variant`, `variety_note`).
- Each segment poem is written to `segments/<m>/writer/segment.md`.
- The finished `chapter.md` is the **ordered anthology** of those poems (each
  under its `segment_title`), not a single merged piece.
- Each `writer/segment.md` contains one final Markdown version: the segment title
  heading, the poem once, and a one-line summary. Never include a duplicate
  unformatted draft before the Markdown version. If the generated response has
  an exact repeated plain-text preamble before the title heading, retain only the
  final Markdown block.

A `segment_count: 1` chapter is the exception: a single poem written to
`chapter.md` directly.

## The Flatten Rule (single-poem output)

For a **single-segment** chapter, the chapter output is **always flat, continuous poetic prose** — never sectioned. Section headings such as `## Question`, `## Oration`, and `## Benediction` are **removed entirely**; only the prose that followed them remains, merged into continuous paragraphs. Do not leave empty headings, stray `#` markers, or orphaned labels. The only heading permitted is the chapter title (`# {chapter_title}`) if the pipeline convention requires a title. This rule is absolute and overrides any other instruction in this skill.

For a **multi-segment** chapter, the same flatten rule applies to each segment poem (each is continuous prose, no section headings — it is a complete poem, not a sub-section); the assembled `chapter.md` uses each segment's `segment_title` as its permitted heading — see *Segment Composition*.

## Scope

This skill works on **one chapter at a time** in an existing pipeline, driven by the chapter's metadata:

- Chapter guidance: `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` — structured chapter focus and metadata. It is not the story authority; use only details consistent with the project gist. `chapter.md` is not read as a source.
- Human override instructions (always present; seeded at scaffold): `workspaces/projects/<bookname>/pipeline/filters/override/filter.md`
- Output: `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md`

## Project Gist Guardrail (mandatory for every write)

For online writes, read `workspaces/projects/<bookname>/pipeline/gist.md`
**before** the chapter or segment models; stop and report if it is missing or
empty. For offline writes, the Python writer loads and injects this same gist
as its highest-priority story instruction and must likewise stop if it is
missing or empty. The gist is the canonical boundary for premise, setting,
figures, events, conflict, and resolution. Chapter/segment summaries and
enrichment can select a focus or craft approach only within that boundary; they
cannot replace it or introduce a different story. Apply only model details
compatible with the gist. If the requested segment cannot be written without
contradicting the gist, stop and report the conflict instead of improvising a
new plot or changing the model.

## What to Read

Before writing, read these files in order:

1. `workspaces/projects/<bookname>/pipeline/gist.md` — the canonical story guardrail. Read it first, before interpreting chapter or segment instructions.
2. `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` — the chapter model; use only details consistent with the gist. Resolve `chapter_title` (the poem's title), `word_target`, `segment_count`, and ordered `segments[]`. For a multi-segment chapter, each segment's `segment_title`, `segment_summary`, `word_target`, and `segment_enrichment` comes from `segments/<m>/segment.json`; these narrow the focus but never overrule the gist.
3. `workspaces/projects/<bookname>/pipeline/book.json` — the book identity and summary, if broader context is needed.
4. Resolve the **effective master override** for this chapter: use `workspaces/projects/<bookname>/pipeline/chapters/<n>/override.md` only if it contains at least 20 whitespace-separated words; otherwise use `workspaces/projects/<bookname>/pipeline/override.md`. This is mandatory on every write and governs craft, not story content.
5. `workspaces/projects/<bookname>/pipeline/filters/override/filter.md` — the pipeline override command file. Read its `## Instructions` section for every rewrite; apply it as craft direction only.
6. `.framework/editor/poetry/styles/<style>/style.md` — the transformer style template. If its folder contains `signature.md`, read that as the interpretive authority for voice and tone.
7. `workspaces/projects/<bookname>/pipeline/storyline.md` — thematic grounding, subordinate to the gist for story premise and events.
8. `workspaces/projects/<bookname>/pipeline/bookseed.md` — supplemental vocabulary only; it cannot override the gist or add story facts.

## Segment Composition (multi-segment chapters)

When the chapter is an anthology of independent poems, the mapping is
**deterministic** — never reassign at random, never re-derive, never merge or
split:

1. Read `chapter.json` → `segment_count` and the ordered `segments[]` plan.
2. For each `m` in `1 … segment_count`, read `segments/<m>/segment.json` — its
   `segment_title`, `segment_summary`, `word_target`, and `segment_enrichment`
   (`angle`, `story_option`, `subject_rotation`, `sensory_detail`,
   `research_question`, `structural_variant`, `variety_note`).
3. Compose segment `m` as a **complete, standalone poem** from **that segment's
   own** plan and profile: its `segment_title` (the poem's title), its
   `segment_summary` (a compatible focus, not a replacement story), its image
   (from `sensory_detail`), its turn (from `subject_rotation`), its structure
   (from `structural_variant`), and the chapter's shared `variety_note`. The
   project gist is the story authority; storyline adds compatible thematic
   grounding. Apply the resolved style/override to voice and craft only. Each
   poem stands alone — it must not read as a fragment, a stanza, or a
   continuation of another segment.
4. `word_target` is **per poem** — write segment `m` to its own `word_target`,
   never the chapter's total divided by `segment_count`.
5. Write the segment poem to `chapters/<n>/segments/<m>/writer/segment.md`,
   archiving any prior copy there first. Do not write into
   `segments/1/writer/` unless the chapter is single-segment.
6. After every poem is written, assemble `chapters/<n>/chapter.md` as the
   **ordered anthology** of the poems (each under its `segment_title`),
   archiving any prior `chapter.md` first.

**Float-segment targeting.** When the command names a `<n>.<m>` target (e.g.
`3.2`), write **only** segment `m` of chapter `n`; leave every other segment's
`writer/segment.md` untouched, then still assemble `chapter.md` from **all**
written segment poems (the new one plus the preserved ones). A bare `<n>` still
means "every segment of chapter `n`".

A single-segment chapter (poetry `segment_count: 1`) skips the loop: compose one
poem and write it to `chapters/<n>/chapter.md` directly.

## The Title (mandatory, every poem)

Resolve each poem's title from its own segment record. For a multi-segment
chapter, segment `m`'s poem title is `segments/<m>/segment.json` →
`segment_title` (fall back to the chapter's `chapter_title`); write it as the
poem's single permitted heading (`# {segment_title}`) at the top of that
segment's `writer/segment.md`, and use it as the heading in the assembled
`chapter.md`. For a single-segment chapter, resolve the title from `chapter.json`
→ `chapter_title` (fall back to `title`) and write `# {chapter_title}`. Never
omit the title, never substitute an invented title, and never add any other
heading.

## The Word Target (mandatory, every poem)

Resolve `word_target` per poem: for a multi-segment chapter, each
`segments/<m>/segment.json` → `word_target` is authoritative for that poem (fall
back to `chapter.json` → `word_target`, then `book.json` → `chapters[]` → the
book-level value). Treat the target as an acceptable ±20% band: any body count
from 80% through 120% of the target, inclusive, is good. Aim near the target,
but once inside the band do not pad, cut, or rewrite solely to reach the exact
count. A specific line-count or length directive in `override.md` or
`filters/override/filter.md` may refine or supersede this band.

## Chapter Layout Contract

- `chapters/<n>/chapter.md` is the live working draft. For a multi-segment chapter it is the **ordered anthology** of the independent segment poems; for a single-segment chapter it is the one poem. It is written to the chapter root.
- `chapters/<n>/segments/<m>/writer/segment.md` holds each segment's own writer-stage poem (multi-segment chapters only). It is the raw draft and is **not** versioned — the write agent overwrites it in place.
- `chapters/<n>/segments/<m>/editor/segment.md` holds the **reviewed/finalized** segment poem.
- `chapters/<n>/segments/<m>/latest/` holds the most recent finalized segment copy — **the publish source** (falling back to `editor/segment.md` when absent); refreshed by review and publish.
- `chapters/<n>/segments/<m>/version/` holds archived copies of any prior editor poem, made by the review agent **before** overwriting the editor copy.
- `chapters/<n>/chapter.json` remains the authoritative runtime metadata file.

## Movement Contract (stages)

```text
write agent  →  writer/segment.md   (raw draft; NOT versioned)
review agent →  version/            (archive prior editor copy)
             →  editor/segment.md   (reviewed)
             →  latest/segment.md   (finalized copy; publish source)
publish      →  reads latest/segment.md (falls back to editor/)
```

This skill (the poetry writer) writes only the **writer** stage and the assembled
`chapter.md`; it never archives writer copies. Versioning is the review agent's
responsibility and applies only to the **editor** stage.

## Archive Before Overwrite

This skill archives **only** the chapter-root `chapter.md` it is about to
overwrite. Writer-stage segment poems are **not** archived here — they are
overwritten in place (versioning of the editor stage is done by the review agent,
not the writer).

1. If `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` does **not** exist, create it — this is a first write; no archive is required.
2. If it **already** exists, copy it to `workspaces/projects/<bookname>/pipeline/chapters/<n>/segments/1/version/` (creating that folder if missing) before overwriting. Name the copy `chapter_v<k>.md`, where `<k>` is one greater than the highest existing `chapter_v*.md` in that version folder (start at `1`).
3. Never overwrite an existing archived copy; always increment.
4. After archiving, overwrite `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` (single-segment) or assemble it from the segment poems (multi-segment). Do not write a multi-segment result into `segments/1/writer/`.

## Rewriting Rules

1. **Flatten.** Remove the **Question**, **Oration**, and **Benediction** headings entirely; merge their prose into continuous paragraphs. The output is flat poetic prose, not a three-section frame.
2. **Topic and category.** Ground the prose in the chapter's topic and thematic category from `chapter.json` (its `chapter_title`/`chapter_summary`).
3. **Verse qualities.** Use compression, image, anaphora, rhythm, and line-break as instruments. Let metaphors carry abstraction rather than explaining it.
4. **Honor the signature.** Write in the chapter's assigned signature voice — its movement, motifs, and diction should carry the theme.
5. **Thread the theme.** Weave the chapter's assigned theme and its essence into the prose's images and turning points. Keep that theme traceable to `storyline.md` — never invent subject matter, figures, places, or imagery beyond what the storyline and gist declare.
6. **Stay inside the gist guardrail.** The pipeline gist is the highest authority for premise, setting, figures, events, conflict, and resolution. Chapter/segment summaries and enrichment notes are subordinate: use only their compatible focus and craft suggestions. Never let them redirect the poem into a different story or contradict the gist. If no compatible reading is possible, stop and report the conflict. Never quote the gist verbatim.
7. **Length.** Aim near the chapter's resolved `word_target` (see *The Word Target*); any count within its 80–120% band is acceptable. Do not pad or trim to hit the exact number. When no `word_target` is declared, target 500–800 words.

## The Style Layer (`<style>`, default `pijush`)

The transformer style always applies. It selects a **transformer style** from
`.framework/editor/poetry/styles/<style>/style.md` that reshapes
the written content:

1. **Resolution.** Resolve `<style>` to `.framework/editor/poetry/styles/<style>/style.md`, using `pijush` when the invocation omits `<style>`. If the folder or `style.md` does not exist, stop and report, listing the available folders under `.framework/editor/poetry/styles/` — never silently write without the resolved style.
2. **Authority.** If the style folder contains `signature.md`, read it and treat it as the interpretive authority for resolving ambiguity or tension within `style.md` (voice, identity, and tonal decisions).
3. **Application.** Apply the style to the rewritten prose. It governs voice, imagery, and register; it does not override the gist or add story content.
4. **Layer order.** The project gist governs story content; chapter/segment metadata narrows focus only within it, and storyline provides compatible thematic grounding. The selected style governs voice, tone, diction, and rhythm. The master `override.md` and `filters/override/filter.md` add craft constraints only; neither may replace the gist's story.

## The Master Override (`override.md`)

The effective master override is the chapter's `override.md` when it contains at
least 20 whitespace-separated words; otherwise it is the book-root
`workspaces/projects/<bookname>/pipeline/override.md`. The selected file carries
mandatory, book-specific craft constraints. Resolve it on **every** write
(before `filters/override/filter.md`) and apply every directive within the
selected style's voice and tone. It may refine a general craft choice but does
not replace the style's identity, register, or tonal character:

- If it says **"লাইন ব্রেক দিন" (give line breaks)**, break the poem into short
  lines — one clause or image per line — **overriding** the flat continuous-prose
  flatten rule below.
- If it gives a **line-count limit** (e.g. "১৬-২২ লাইনের মধ্যে সীমাবদ্ধ রাখুন" —
  keep it strictly within 16–22 lines), honor that exact range. The line-count
  limit is binding and wins over the default word target.
- If it says **"শব্দকে পুন পুন ব্যবহার করবেন না" (do not repeat a word)**, use a
  synonym instead of repeating any word within a line or passage.
- If it says **"কোন একটি নির্দিষ্ট লাইন সংখ্যায় রাখবেন না"** (do not keep any one
  fixed line count — sometimes 2–6, sometimes 7–12, sometimes 13–18), **vary the
  line count and the poem's shape from chapter to chapter**. Do not reuse a fixed
  stanza/line structure across poems.
- If it says **"সব সময় কবিতা ক্লোজ করার দরকার নেই। ওপেন রাখবেন"** (the poem need
  not always close; leave it open), end some poems on an unresolved image or
  question rather than a conclusive turn.
- If it says **"একই প্যাটার্নের কবিতা লিখবেন না" / "প্যাটার্ন রিপিট করবেন না"**
  (do not write the same-pattern poem), never fix a recurring slot for the muse,
  the question, or the closing — vary their position (the muse may appear early,
  mid, or late; the question may or may not close the poem).
- **The muse's position is never fixed.** If the override says the lover (e.g.
  Sagarika) must appear but its line is landing repeatedly at the same spot (e.g.
  a "সাগরিকা, তুমি …" address around line 14–15), **move it** — she may surface in
  the opening, the middle, or the close; as a direct address, a third-person
  image, or a bare name; a fragment, not always a full couplet. Vary the phrasing
  too — do not reuse the same "সাগরিকা, তুমি …" turn in consecutive poems.
- If it asks for **~5% Hindi-Urdu flavor** (e.g. সन्नाटा, হাওয়া, মিত্তি, দর্দ),
  weave one or two such common words in where they fit, not in every poem.
- Every directive (dramatic opening, philosophical questions, myth-over-truth,
  everyday symbols, a named muse, the living mountain) must **shape** the prose
  silently — never be quoted, named, or recited as the poem's own content.

When an override directive differs from a general skill default, apply that
specific constraint while preserving the selected style's voice and tone.

## The Override Layer (`filters/override/filter.md`)

`workspaces/projects/<bookname>/pipeline/filters/override/filter.md` is the **pipeline override command file** — a human-authored instruction file created by the scaffold step. It must **always be present** in the pipeline. Apply it to **every** rewrite:

- If the file is somehow missing, recreate its baseline from `.framework/editor/poetry/filters/override/SKILL.md` (form-customized, empty `## Instructions`) before rewriting; if you cannot, rewrite without override and report the missing file.
- If the `## Instructions` section (below the `---` line) is empty, rewrite the chapter normally — no override applies.
- If it holds instructions (bullets or paragraphs), treat **each one as binding** and apply it as the final layer to the chapter written to `chapters/<n>/chapter.md`.
- The human's word is final: apply instructions exactly; do not reinterpret, soften, or skip them.

## Language

Read the `language` field from the pipeline (`book.json` first, then
`chapter.json`). Use that language for the rewritten content. If the language is
`en`, use English. If it is another language code, write in that language. Do not
assume a default language.

**The language is read from `book.json` — never from `override.md`.** The master
override (`override.md`) is a *craft* directive (voice, line breaks, repetition,
symbol, muse, length) and may itself be written in any language; its language is
never the output language. Even if `override.md` is worded in English (or
mentions "translated to English"), the poem's language is determined solely by
`book.json` → `language`. Read that field on every write and write the poem in it.

## Override Is Craft, Not Content

The pipeline override command file (`filters/override/filter.md`) and the
effective master prompt (chapter `override.md` when it has at least 20
whitespace-separated words, otherwise the book-root `override.md`) hold **craft
directives**, never subject matter. Rules
such as "start dramatically", "break lines", "do not repeat a word — use a
synonym", "establish myth, wrap truth in symbol", "draw symbols from everyday
life", "keep the muse present", and "make the mountain live" must shape the
prose silently — they must never be quoted, named, or recited as the poem's own
lines. Avoid repeating a word within a line or passage; reach for a synonym.

## Output Format

For a **multi-segment** chapter, write each segment as its own **complete poem**
to `workspaces/projects/<bookname>/pipeline/chapters/<n>/segments/<m>/writer/segment.md`
(flat, continuous poetic prose — no section headings — unless the master
`override.md` instructs otherwise, e.g. line breaks), then assemble
`workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` as the ordered
anthology of those poems, each under its `segment_title` heading. No segment
poem may read as a fragment, stanza, or continuation of another segment.

For a **single-segment** chapter, write the poem to
`workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` as **flat, continuous
poetic prose** — no section headings — **unless the master `override.md`
instructs otherwise** (e.g. line breaks). Follow that format constraint while
preserving the resolved style's voice and tone. Always begin the file with the
chapter title as the single permitted heading (`# {chapter_title}`), resolved from
`chapter.json`. Do not add `## Question`, `## Oration`, `## Benediction`, or any
other section labels.

Aim near the chapter's resolved `word_target` (see *The Word Target*); any count
within 80–120% is acceptable. Do not pad or trim solely to reach the exact
number.

Do not add extra metadata, comments, or explanation outside the chapter text.

## What Not to Do

- Do not scaffold pipelines.
- Do not run filters.
- Do not consult the backlog `workspaces/projects/<bookname>/backlog/override.md`; apply the chapter-first effective master override and the pipeline override command file `workspaces/projects/<bookname>/pipeline/filters/override/filter.md`.
- Do not write a single-segment chapter into `segments/1/writer/` — its output is `chapters/<n>/chapter.md` only. For a multi-segment chapter, each segment poem is written to its own `segments/<m>/writer/segment.md` and then assembled into `chapters/<n>/chapter.md`. The writer stage is **not** versioned (no writer→version copies); only the chapter-root `chapter.md` is archived to `segments/1/version/` before overwrite.
- Do not write to `workspaces/projects/<bookname>/published/` — this skill produces the chapter in the pipeline only.
- Do not update `progress.json` — progress tracking is the writer workflow's responsibility.
- Do not merge versions or decide which version is final.
- Do not re-introduce section headings — the flatten rule is absolute.
