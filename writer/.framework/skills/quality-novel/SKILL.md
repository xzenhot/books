---
name: quality-novel
description: Review a novel chapter against the seed analysis's quality parameters and revise until it passes — the final audit before a chapter is marked complete. Generates (or updates) the human-editable filter.md from the chapter models' context, then applies the human's quality directives to all chapters.
---

# Novel Quality — Review and Apply Quality Parameters

## Audit Metadata

Chapter models and drafts are exempt. This skill may generate or rewrite
`filters/quality/filter.md` and the pipeline `style.md`; both are non-exempt and
must carry `updated_by` and `updated_date` per
`.framework/rules/audit-metadata.md`, stamped as the invoking `review` agent (or
`filter:quality`). Never stamp history/version snapshots.

Use this skill for a novel pipeline to audit a finished chapter against the **quality parameters** defined in the seed analysis, and revise it until it passes. This is the final gate before a chapter is marked `completed`.

## Cleanup Before Audit (mandatory)

Before auditing, clean each scoped chapter draft:

1. **Remove any `## সারাংশ` / `## Summary` section** — the heading (any level) and
   the prose under it, up to the next same-or-higher heading or end of file.
   Summary is planner metadata, never reader-facing text.
2. **Remove a leading title heading** — a leading Markdown heading line (e.g.
   `## Chapter One`) and any `## শিরোনামঃ` / `## Title` label. A title already
   lives in the chapter model and would otherwise print twice. Never remove the
   prose body.
3. **Strip non-target-language content** — remove words written in a script other
   than the book's declared language script (from `book.json` → `language`). This
   is removal, not translation: Latin, Devanagari, Tamil, CJK, Cyrillic, etc. are
   dropped; target-script words, digits, and punctuation are kept.

All steps are idempotent.

## Your Task

1. **Generate the command file** — create (or update) the human-editable `filter.md` from the chapter models' context, so the human has a ready-made, context-aware template to write quality directives into.
2. **Apply the human's directives** — read the human's quality instructions from `filter.md` and apply them to **every chapter**.

## The Quality Parameters

Apply the seed analysis's quality metrics to every chapter:

- **Philosophical depth** — genuine insight, not wordplay.
- **Metaphorical richness** — layered, coherent imagery.
- **Human accessibility** — resonant with a modern reader.
- **Civilizational relevance** — speaks beyond its moment.
- **Literary quality** — the prose is crafted, not merely correct.
- **Ethical framework** — grounded in the epic's values.

## Generating the filter.md (Runtime, Context-Aware)

The `filter.md` is **generated from the chapter models** — it is not a static template. At runtime, read the chapter models and populate the file with the book's actual context, so the human's directives are grounded in what the chapters actually contain.

1. Read the book plan at `workspaces/projects/<bookname>/pipeline/book.json` (falling back to `model.json`) for the book name and chapter list.
2. Read each chapter model at `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` to gather the context:
   - `chapter_index`, `chapter_name`, `chapter_title`
   - `subject`, `era`, `place`, `figures`, `events`
   - `theme`, `contemporary_mapping`
   - `stereotype` (form, signature, reference, theme_set)
   - `syntax` (form, sample)
   - `quality_parameters` (the metrics and their ratings)
   - `state`
3. Write (or update) `workspaces/projects/<bookname>/pipeline/filters/quality/filter.md` with:
   - A header explaining that directives apply to **all chapters**.
   - A **context summary** — a compact table of each chapter's name, subject, theme, and quality parameters, so the human can see at a glance what they are reviewing.
   - An empty `## Instructions` section below a `---` line, where the human writes their quality directives.
4. **Preserve existing instructions.** If `filter.md` already contains human directives below the `---` line, keep them intact — only refresh the context summary above the line.

## Applying the Directives

1. Read the command file at `workspaces/projects/<bookname>/pipeline/filters/quality/filter.md`.
2. If the `## Instructions` section is empty, audit the chapter against the seed analysis's quality parameters and pass it if it meets them.
3. If the instructions specify directives, apply them **exactly as written** to **every chapter** (unless a directive is scoped to a specific chapter).
4. Revise any chapter that falls short, looping back to an earlier filter (research, correctness, theme, syntax, override) if the root cause lies there.
5. Record the result in each chapter's model.

## Planned Segment Completeness

For any segmented chapter, a chapter-level review passes only when every planned
`segment_index` in `chapter.json` has a non-empty `latest/segment.md`, falling
back to a non-empty `editor/segment.md`. A chapter-root `chapter.md` draft does
not substitute for missing planned segments.

- If any planned segment is missing, record `quality_review.status: "incomplete"`
  and list the missing segment indices in `quality_review.notes`.
- Keep the chapter state `"written"`; do not mark it `"completed"` or publish-ready.
- A partial segment review cannot pass the whole chapter until all planned
  segments have been reviewed.

## Rules

- **Depth over cleverness** — prioritize genuine insight over wordplay.
- **Consistency** — the voice is maintained throughout.
- **Metaphorical coherence** — a seed metaphor is developed fully, not abandoned.
- **Subject grounding** — the chapter reflects the epic's story, not just style.
- **Emotional resonance** — the chapter moves the reader, not just informs.
- **Timelessness** — written as if it will be read a hundred years from now.
- **The human's word is final.** Apply the directives exactly; do not reinterpret or soften them.
- **Apply to all chapters.** An unscoped directive applies to every chapter (1 through N).

## Chapter Model

For each chapter, update `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json`. Preserve all existing fields, and add or update:

- `quality_review` — an object recording the result: `{ status, notes }`, where
  `status` is `"passed"`, `"revised"`, or `"incomplete"`, and `notes` is an
  array of directives applied, defects fixed, or missing planned segments.
- `state` — set to `"completed"` only when quality passes and every planned
  segment has a non-empty publish-stage poem.

Do not overwrite unrelated fields; merge the quality state into the existing model.

## Guardrails

- Work only in the named pipeline and its chapter models.
- Do not create or modify `workspaces/projects/<bookname>/published/`.
- Do not run research, correctness, theme, syntax, or override.
- The result must remain a novel (prose) chapter; do not apply poetry-only sections or voices.

## Output

- **Command file** — create or update `workspaces/projects/<bookname>/pipeline/filters/quality/filter.md`, generated from the chapter models' context.
- **Chapter models** — update `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` with the `quality_review` result for each chapter. A segmented chapter passes only when every planned segment is present and non-empty; it is `completed` only when this filter passes.
