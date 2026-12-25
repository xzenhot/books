---
name: novel
description: Write or rewrite a novel chapter as flat, continuous prose (no section headings), bounded by the project gist. Use compatible chapter.json guidance and the assigned signature and theme. Applies the transformer style from `.framework/editor/poetry/styles/<style>/style.md` (default `pijush`) as the voice and tone authority, with any human override applied as additional craft constraints within that voice. Writes the chapter to chapters/<n>/chapter.md, archiving any prior copy to segments/1/version/.
---

# Novel Write — Flat Prose

## Audit Metadata

This skill writes only `chapters/<n>/chapter.md` and its history/version
snapshots, all inside the exempt `chapters/**` tree, so it stamps no audit
fields. If it ever writes a non-chapter `.md`/`.json`, stamp it as the invoking
write agent per `.framework/rules/audit-metadata.md`.

Use this skill for a novel pipeline to write (or rewrite) one chapter's core content so it becomes deeper, more finished, and more human — always within the project gist and in the resolved transformer style from `.framework/editor/poetry/styles/<style>/style.md` (default `pijush`).

## Execution Route

The write agent invokes this skill only for an `online` write. In that route,
perform the required reads and writes directly; never invoke Python, the
repository CLI, or a helper script. For an `offline` write, the write agent
resolves and runs `python writer/tools/book.py write ...` after confirmation; this
skill is not invoked because the CLI owns the complete offline write. The
offline Python writer must enforce the same project-gist guardrail, treat it
as the highest story authority, and stop if the gist is missing or empty.

## The Flatten Rule (ESTABLISHED)

The chapter output is **always flat, continuous prose** — never sectioned. Section headings such as `## Workshop`, `## Story`, and `## Discussion` are **removed entirely**; only the prose that followed them remains, merged into continuous paragraphs. Do not leave empty headings, stray `#` markers, or orphaned labels. The only heading permitted is the chapter title (`# {chapter_title}`) if the pipeline convention requires a title. This rule is absolute and overrides any other instruction in this skill.

## Scope

This skill works on **one chapter at a time** in an existing pipeline, driven by the chapter's metadata:

- Chapter guidance: `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` — structured chapter metadata (topic/title, `chapter_summary`, `category`, `subject`, `era`, `place`, `figures`, `events`, `theme`, `theme_essence`, `metaphor_family`, `contemporary_mapping`, `stereotype` including `signature`/`reference`/`syntax_sample`/`theme_set`, and `word_target`). Use only details compatible with the project gist; `chapter.md` is not read as a source.
- Effective master override: chapter `override.md` when it contains at least 20 whitespace-separated words; otherwise `workspaces/projects/<bookname>/pipeline/override.md`.
- Optional mood: `workspaces/projects/<bookname>/pipeline/chapters/<n>/mood.json`
- Human override instructions (always present; seeded at scaffold): `workspaces/projects/<bookname>/pipeline/filters/override/filter.md`
- Output: `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md`

`<n>` is the chapter identifier: `Introduction`, `1`, `2`, ... `N`, `Conclusion`.

## What to Read

Before writing, read these files in order:

1. `workspaces/projects/<bookname>/pipeline/gist.md` — read first; stop if it is missing or empty. It is the highest authority for story premise, setting, figures, events, conflict, and resolution.
2. `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json` — the chapter model; follow only details consistent with the gist.
3. `workspaces/projects/<bookname>/pipeline/chapters/<n>/mood.json` — chapter mood, if present and compatible with the gist.
4. `workspaces/projects/<bookname>/pipeline/characters.json` — the full character roster, if it exists; do not add figures beyond the gist's story.
5. `workspaces/projects/<bookname>/pipeline/book.json` — the book identity and summary, if broader context is needed.
6. Resolve the effective master override for this chapter. Read `chapters/<n>/override.md` first and use it only if it has at least 20 whitespace-separated words; otherwise read the book-root `override.md`. Apply it as binding craft direction, not a replacement story.
7. `workspaces/projects/<bookname>/pipeline/filters/override/filter.md` — read its `## Instructions` section for every rewrite; apply it as craft direction only.
8. `.framework/editor/poetry/styles/<style>/style.md` — the transformer style template. If its folder contains `signature.md`, read that as the interpretive authority for voice and tone.
9. `workspaces/projects/<bookname>/pipeline/storyline.md` — thematic grounding, subordinate to the gist for story premise and events.
10. `workspaces/projects/<bookname>/pipeline/bookseed.md` — supplemental vocabulary only; it cannot override the gist or add story facts.

## Chapter Layout Contract

- `chapters/<n>/chapter.md` is the live working draft, authored by this skill. It is written to the chapter root, not the segment writer folder.
- `chapters/<n>/chapter.json` remains the authoritative runtime metadata file.
- `segments/1/version/` holds archived copies of any prior `chapter.md` before this skill overwrites it.
- `segments/1/editor/` is for editorial notes only, and `segments/1/translator/` is for translated derivatives only.

## Archive Before Overwrite

1. If `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` does **not** exist, create it — this is a first write; no archive is required.
2. If it **already** exists, copy it to `workspaces/projects/<bookname>/pipeline/chapters/<n>/segments/1/version/` (creating that folder if missing) before overwriting. Name the copy `chapter_v<k>.md`, where `<k>` is one greater than the highest existing `chapter_v*.md` in that version folder (start at `1`).
3. Never overwrite an existing archived copy; always increment.
4. After archiving, overwrite `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` with the new draft. Do not write the result into `segments/1/writer/`.

## Rewriting Rules

1. **Flatten.** Remove the **Workshop** and **Discussion** frame headings entirely; merge their prose with the **Story** into continuous paragraphs. The output is flat prose, not a three-section frame.
2. **Honor the model within the gist.** Follow the chapter's `chapter_summary`, `included_characters`, `quality_parameters`, `theme`, `theme_essence`, and `era`/`place` only where they are consistent with the canonical project gist.
3. **Deepen, don't redirect.** The gist is the story authority. Do not follow chapter metadata that introduces conflicting events, figures, settings, or an alternate plot; omit the conflict and report it if no coherent chapter remains.
4. **lyricsal prose.** Use long, flowing sentences; precise sensory detail; embodied metaphor; and rhythmic closure. Elevate the register without becoming ornate or artificial.
5. **Character interiority.** Reveal what the central figure does not say aloud: doubt, memory, longing, fatigue, resolve, tenderness, and the quiet choice to love again.
6. **Civilizational weight.** Treat domestic acts — tea, food, listening, welcome, repair — as civilizational labor, not small chores.
7. **Length.** Aim near the novel's target word count (5,500+ words by default); any chapter count from 80% through 120% of the target, inclusive, is acceptable. Deepen scenes, add dialogue, extend inner thought, and enrich setting and gesture, but do not pad or trim solely to hit the exact count.
8. **Thread the theme.** Weave the chapter's assigned theme and its essence into the story's images and turning points.
9. **Hand the reader forward.** End with a resonant image or unresolved pull that leads naturally to the next chapter.

## The Style Layer (`<style>`, default `pijush`)

The transformer style always applies. It selects a **transformer style** from
`.framework/editor/poetry/styles/<style>/style.md` that reshapes
the written content:

1. **Resolution.** Resolve `<style>` to `.framework/editor/poetry/styles/<style>/style.md`, using `pijush` when the invocation omits `<style>`. If the folder or `style.md` does not exist, stop and report, listing the available folders under `.framework/editor/poetry/styles/` — never silently write without the resolved style.
2. **Authority.** If the style folder contains `signature.md`, read it and treat it as the interpretive authority for resolving ambiguity or tension within `style.md` (voice, identity, and tonal decisions).
3. **Application.** Apply the style to the rewritten prose. It governs voice, imagery, and register; it does not override the gist or add story content.
4. **Layer order.** The project gist governs story content; chapter metadata narrows focus only within it, and storyline provides compatible thematic grounding. The selected style governs voice, tone, diction, and rhythm. The master `override.md` and `filters/override/filter.md` add craft constraints only; neither may replace the gist's story.

## The Override Layer (`filters/override/filter.md`)

`workspaces/projects/<bookname>/pipeline/filters/override/filter.md` is the **pipeline override command file** — a human-authored instruction file created by the scaffold step. It must **always be present** in the pipeline. Apply it to **every** rewrite:

- If the file is somehow missing, recreate its baseline from `.framework/editor/novel/filters/override/SKILL.md` (form-customized, empty `## Instructions`) before rewriting; if you cannot, rewrite without override and report the missing file.
- If the `## Instructions` section (below the `---` line) is empty, rewrite the chapter normally — no override applies.
- If it holds instructions (bullets or paragraphs), treat **each one as binding** and apply it as the final layer to the chapter written to `chapters/<n>/chapter.md`.
- The human's word is final: apply instructions exactly; do not reinterpret, soften, or skip them.

## Language

Read the `language` field from the pipeline (`book.json` or `chapter.json`). Use that language for the rewritten content. If the language is `en`, use English. If it is another language code, write in that language. Do not assume a default language.

## Output Format

Write the rewritten chapter to `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.md` as **flat, continuous prose** — no section headings. The only heading permitted is the chapter title (`# {chapter_title}`) if the pipeline convention requires a title. Do not add `## Workshop`, `## Story`, `## Discussion`, or any other section labels.

Do not add extra metadata, comments, or explanation outside the chapter text.

## Storytelling techniques

Keep the Story section continuous — not disconnected fragments.

1. **Section structure.** Divide Story into as many sub-sections as needed for the target length; each has its own hook, pressure, turn, and unresolved pull into the next.
2. **Dialogue.** Dialogue reveals personality, class, desire, and conflict; it carries emotion and power, not just information; voices differ by role, age, education, region, and social position.
3. **Inner thought.** Show what characters do not say aloud: doubts, memories, calculations, shame, longing, fear, conviction.
4. **Philosophical questions.** Let questions arise naturally from the story; do not answer every one — let some echo in the reader's mind.
5. **Political and social intelligence.** Weave in power, diplomacy, alliances, betrayal, class pressure, and competing interpretations of the same event.
6. **Craft devices.** Foreshadowing (dreams, omens, broken objects, repeated phrases); flashback (memories that deepen present emotion); juxtaposition (quiet beside violence, love beside duty, ceremony beside grief); sensory detail (sight, sound, smell, touch, taste); cliffhangers (end sub-sections on an unanswered question or danger).

To expand without filler: add distinct scenes and locations; extend dialogue into real exchanges with tension and subtext; deepen inner monologue; add multiple philosophical questions; describe setting, clothing, weather, light, gesture, sound, and silence; add political, social, or emotional complexity.

## First chapter rule

`filters/workshop/Introduction.md` is always the first chapter. It must open with a
hint of the larger story's eventual consequence, so the reader understands from the
first page that a large, possibly epic narrative has begun — and it must carry
suspense: a question, mystery, or emotional tension that pulls the reader into the
next chapter.

## Assembling the book

Assembly is owned by the publish agent (`.framework/agents/publish/agent.md`); this
skill writes chapters only. When the publish agent assembles `book.md`, it: opens
with `book_long_title` and the gist as epigraph; appends every chapter in canonical
order (`Introduction`, `1` … `N`, `Conclusion`) separated by `---` dividers; ensures
an Introduction and Conclusion exist (writing a Conclusion that mirrors the
Introduction's frame if missing); and updates `progress.json`.

## What Not to Do

- Do not scaffold pipelines.
- Do not run filters.
- Do not consult the backlog `workspaces/projects/<bookname>/backlog/override.md`; apply only the pipeline override command file `workspaces/projects/<bookname>/pipeline/filters/override/filter.md`.
- Do not write the chapter into `segments/1/writer/` — the output is `chapters/<n>/chapter.md` only. Prior copies are archived to `segments/1/version/`.
- Do not write to `workspaces/projects/<bookname>/published/` — this skill produces the chapter in the pipeline only.
- Do not update `progress.json` — progress tracking is the writer workflow's responsibility.
- Do not merge versions or decide which version is final.
- Do not re-introduce section headings — the flatten rule is absolute.
