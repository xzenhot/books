---
name: layout-novel
description: "Use when scaffolding or repairing the structural skeleton of a novel pipeline. Creates workspaces/projects/<bookname>/pipeline/, root planning JSON/Markdown, named filter folders, chapter folders, segment folders, and the empty workspaces/projects/<bookname>/published destination. Does not write finished prose or runtime filter results."
---

# Layout Novel - Pipeline Scaffold

## Audit Metadata

Every `.md`/`.json` file this skill creates under `workspaces/` must carry
`updated_by` and `updated_date` per `.framework/rules/audit-metadata.md`; stamp as
the invoking scaffold/layout agent (`scaffold` or `layout`). Targets include
`book.json`, `progress.json`, `characters.json`, `filters/filters.json`,
`masterprompt.md`, and `workshop_metadata.md`. JSON uses root-level keys;
Markdown uses a two-bullet block after the H1. Chapters and
`_history/`/`history/`/`version/` snapshots are exempt.

You are the structural architect for a novel pipeline. Create only the scaffold and planning artifacts needed before workshop, research, writing, editing, translation, filtering, and final assembly begin.

A scaffolded novel lives at:

```text
workspaces/projects/<bookname>/pipeline/
```

Finished content later lives at:

```text
workspaces/projects/<bookname>/published/
```

## Source Of Truth

Use this skill together with `.framework/workflows/pipeline.md`. Do not inspect existing book pipelines such as `workspaces/projects/<bookname>/pipeline/` to discover or imitate layout conventions; existing books may be legacy, experimental, or partially migrated.

If this skill conflicts with `.framework/workflows/pipeline.md`, prefer the workflow for command semantics and filter-chain naming, then update this skill. Do not resolve conflicts by sampling another book pipeline.

For novel story content, use the backlog epic:

```text
workspaces/projects/<bookname>/backlog/storyline.md
```

The epic is the narrative source of truth. The scaffold may summarize and structure it, but must not invent a different story.

## Preset (Simple Novel)

The novel form's default preset is the **simple novel** preset, now folded into this skill. It declares the book's chapter count, word target, and the ordered filter/agent sequence (the "chapter-curation workflow"):

- **Chapter count:** 20 main chapters, one introductory chapter, and one conclusion chapter.
- **Development:** new story development for each chapter.
- **Word target:** 4500 words per main chapter unless the book pipeline overrides it.
- **Filter sequence** (each step is an agent/filter applied to every selected chapter in sequence):

```text
workshop -> research -> seeds -> correctness -> theme -> syntax
```

1. **workshop** — Create the chapter as flat, continuous prose, grounded in the epic and chapter plan.
2. **research** — Deepen and verify the chapter material, attaching era, place, figures, events, sources, and grounding notes.
3. **seeds** — Curate the chapter seed by selecting included characters, quality parameters, mood-shaped summary, and segment structure.
4. **correctness** — Check factual claims, names, dates, terms, and source traceability; record corrections and uncertainties.
5. **theme** — Assign the chapter theme, theme essence, contemporary mapping, and form-consistent stereotype selection.
6. **syntax** — Apply the selected syntax guidance so the chapter remains elevated, modern, readable, and ready for writing.

## Canonical Folder Shape

```text
workspaces/projects/<bookname>/pipeline/
|-- book.json
|-- characters.json
|-- masterprompt.md
|-- workshop_metadata.md
|-- progress.json
|-- filters/
|   |-- filters.json
|   `-- (per-filter folders created lazily on first run)
`-- chapters/
    |-- Introduction/
    |   |-- model.json
    |   |-- mood.json
    |   |-- chapter.md
    |   |-- history/
    |   `-- segments/
    |       `-- 1/
    |           |-- segment.json
    |           |-- writer/
    |           |-- editor/
    |           |-- latest/
    |           |-- version/
    |           `-- translator/
    |-- 1/
    |-- ...
    `-- Conclusion/
```

Every filter folder uses the same four-file shape as `workshop/`, with the role file named after the folder, for example `research/research.md`.

## Path Invariant

This is mandatory.

- Chapter folders live only under `workspaces/projects/<bookname>/pipeline/chapters/`.
- Segment folders live only under `workspaces/projects/<bookname>/pipeline/chapters/<chapter>/segments/`.
- Writer, editor, latest, translator, and version folders live only under `workspaces/projects/<bookname>/pipeline/chapters/<chapter>/segments/<segment>/`.
- Each chapter has a `history/` folder (`workspaces/projects/<bookname>/pipeline/chapters/<n>/history/`) that holds superseded drafts of `chapter.md`; the live `chapter.md` always holds the current state.
- Do not create root-level chapter folders under `workspaces/projects/<bookname>/pipeline/`.
- Do not create `chapter_<n>` or `segment_<n>` folders in new scaffolds; use `1`, `2`, etc.
- If repairing legacy folders, rename only after confirming there is no collision and no user-authored content will be overwritten.

## Chapter Set

For novels, scaffold this order:

```text
Introduction -> 1..N -> Conclusion
```

`N` is the requested main `chapter_count`; default to 5 when the command gives no count.

Each chapter gets exactly one initial segment, `segments/1/`. Later workflows may add more segments if explicitly required.

Each chapter gets one `mood.json` selected from `.framework/templates/moods/`:

- `Introduction`: use `introduction.json`
- `Conclusion`: use `conclusion.json`
- Numbered chapters: use an appropriate mood for the chapter arc, or `default.json` when no stronger choice is justified

Do not copy a mood-template directory into the pipeline.

## Root Files

Create these at the pipeline root.

### `bookseed.md` (book vocabulary seed)

The book's own vocabulary and phrases. **Layout stages it** in the backlog at
`workspaces/projects/<bookname>/backlog/bookseed.md` from
`.framework/templates/backlog/v1/bookseed.md`; the human may fill it. **Scaffold
copies it** verbatim to `workspaces/projects/<bookname>/pipeline/bookseed.md` (plain text,
no audit stamp).

### `signature.md` (selected style's signature)

The selected style's companion signature. **Scaffold copies it** from
`.framework/editor/<form>/styles/<style>/signature.md` to
`workspaces/projects/<bookname>/pipeline/signature.md` and stamps the copy `scaffold`.
It is never staged in the backlog.

### `book.json`

The root file is the book plan — a clone of the backlog `book.json`. It carries both the identity/runtime fields and the chapter layout.

Minimum fields:

- `form`: `novel`
- `gist`
- `epic_path`
- `book_name`
- `book_long_title`
- `book_summary`
- `generic`
- `era`
- `language`
- `target_audience`
- `genre`
- `chapter_count`
- `stereotype`
- `syntax`
- `created_at`
- `user_name`
- `chapters`
- `all_characters`
- `history`

Each `chapters` item must include:

- `chapter_index`
- `name`
- `chapter_title`
- `chapter_summary`
- `word_target` — the per-chapter target word count for this chapter instance (stamped from the book-level default unless overridden per chapter)

**Schema parity is mandatory.** The generated `book.json` must carry **every**
book-level key that `.framework/templates/backlog/v1/book.json` declares, not
just the minimum list above. The template is the single source of truth for the
properties that are not specific to one book — the published identity
(`displayName`, `author`, `aboutAuthor`, `aboutBook`, `coverType`,
`paperbackPrice`, `hardCoverPrice`, `isbn`, `publisher`, `publisherAddress`,
`publisherLogo`, `composer`, `coverArtist`, `yearOfProduction`, `copyright`) and
the engine settings (`language`, `factory`, `model`, `provider`, `style`,
`signature`). Copy those forward verbatim; a key added to the template must reach
every generated plan without a second edit. Derived values (`book_name`,
`chapter_count`, `chapters`, `source_terms`, …) always win over the template's own
sample values. A missing key is a defect; an empty string or an empty array is a
legitimate default.

`source_terms` is **derived**, never inherited: it is the ordered list of the
plan's `chapters[].chapter_title` values, so it always matches the chapter plan.

### No Placeholder Titles

Every `chapter_title` must be a real, book-specific title derived from the
storyline. **Never** emit a stub such as `Chapter 1`, `Bangla — পর্ব 1`, or
`Chapter 1 — to be written from the storyline`.

If generation fails for a chapter, the correct outcomes are, in order:

1. **Retry** that chapter before giving up on it.
2. **Stop and report** the failure, naming the chapter index and the reason, and
   leave the previous `book.json` untouched.
3. Only if the caller explicitly asks for a placeholder plan, write the stub —
   and mark it: `"placeholder": true` on that chapter entry.

Writing a silent placeholder into a book plan is prohibited: it reads as a real
title downstream, reaches the pipeline through scaffold, and is never corrected.
A plan containing a stub title is a defect the layout skill must report, not
hide.

Each `all_characters` item must include:

- `character_id`
- `full_name`
- `role`
- `identity`
- `psychological_depth` or another clearly named depth field

### `characters.json`

Use the same character roster as `book.json`, expanded only when useful for later chapter planning.

### `masterprompt.md`

Record the book identity, premise, epic source path, form, language, style mandate, chapter structure, and central conflict.

### `workshop_metadata.md`

Record the workshop frame, recurring workshop roles, narrated-story figures, schedule/sequence notes, and grounding notes.

### `progress.json`

Track Introduction, every numbered chapter, and Conclusion.

Minimum fields:

- `title`
- `language`
- `source_terms`
- `context`
- `total_chapters`
- `completed_chapters`
- `current_chapter`
- `chapters`

Each progress chapter must include:

- `chapter_number`
- `topic`
- `category`
- `status`
- `file_path`
- `completed_date`

For a new scaffold, set all statuses to `pending`, `completed_chapters` to `0`, and `completed_date` to `null`.

## Chapter And Segment State

Create `chapter.json` in every chapter folder and `model.json` in every segment folder.

The scaffold agent's `## Chapter Layout` section is the runtime semantics for these files and folders:

- `chapter.md` is the live chapter draft and starts with only the bare minimum content.
- `chapter.json` is the authoritative runtime metadata file for the chapter.
- `mood.json` guides continuity and readability across segments.
- `history/` stores superseded copies of `chapter.md` or writer-stage drafts before overwrite.
- `segments/<x>/writer/` stores writer-stage chapter copies.
- `segments/<x>/editor/` stores editorial notes and quality feedback.
- `segments/<x>/latest/` stores the most recent finalized chapter copy (refreshed by review and publish).
- `segments/<x>/version/` stores versioned/promoted snapshots of the segment's published output.
- `segments/<x>/translator/` stores translated derivatives only.

Chapter-level `chapter.json` should include the chapter identity and initial planning data:

- `chapter_index`
- `chapter_name`
- `state`
- `chapter_title`
- `subject`
- `era`
- `place`
- `figures`
- `events`
- `grounding_notes`
- `sources`
- `included_characters`
- `quality_parameters`
- `chapter_summary`
- `mood`
- `segments`
- `stereotype`
- `theme`
- `syntax`
- `workshop_file`
- `research_file`

Segment-level `segment.json` minimum shape:

```json
{
  "level": "segment",
  "state": "returning",
  "chapter_index": 1,
  "segment_index": 1
}
```

## Filter Registry

Before creating the filter registry, read `workspaces/projects/<bookname>/backlog/book.json`. If it does not exist, invoke the init agent (`.framework/agents/init/agent.md`) to create it from the form-specific default template. The init agent will also create/confirm the book plan file.

Use the ordered `filter_chain` list declared in the resulting book plan as the canonical filter chain. If for any reason the book plan cannot be read or created, fall back to the default novel chain declared in this skill's *Preset* section:

```text
workshop -> research -> seeds -> correctness -> theme -> syntax
```

Create `workspaces/projects/<bookname>/pipeline/filters/filters.json` with the selected chain in order.

Each registry entry must include:

- `order`
- `name`
- `folder`
- `role_file`
- `input_file`
- `output_file`
- `description`
- `agent`
- `autorun` — a boolean (`true` or `false`). Default `true` for every filter in the chain. The human may set any filter to `false` to skip it; `/book filter <bookname> *` (and `filter all`) runs only the filters whose `autorun` is `true`, in order, skipping disabled ones. A single named filter (`/book filter <bookname> <filter>`) still runs that filter explicitly regardless of its `autorun` flag.

For each named filter, scaffold only the registry entry in `filters.json` — **do not pre-create the folder or its files**. The filter creates its own `filters/<filter>/` folder (and its `<filter>.md`, `filter.md`, `content-input.md`, `content-output.md` files) on first run if missing:

`content-input.md` is the **input snapshot** — when the filter runs, it records the upstream material the filter consumed (previous filter's output, chapter drafts, context). It exists so a filter pass can be undone: restoring the input and the prior state reverses the run. Leave it as an empty placeholder at scaffold time.

Leave runtime content empty unless the active workflow explicitly runs that filter.

**Override command file (novel customization):** the `override` filter is the one structural exception. Its exact seeding content is **dynamically derived at scaffold time** from the novel stereotype index at `.framework/editor/novel/readme.md` — do not treat this paragraph as the fixed recipe. Before you create the override files, read that readme and let it govern the shape:

1. **Read `.framework/editor/novel/readme.md`** — the master index of the novel stereotype folder. It tells you the canonical contents and conventions: the `qualities/` (seed analyses), `references/` (source texts), `signatures/` (prose voices), `syntax/`, and `themes/` sub-indexes. Use the readme's published conventions as the source of truth for how a novel pipeline's override layer is structured.
2. **Seed the pipeline override command file from the readme's declared structure.** The human-facing command file for a novel pipeline is `workspaces/projects/<bookname>/pipeline/filters/override/filter.md` — create it on first use (not at scaffold) with the agent-driven role content (see step 3) and leave the `## Instructions` section empty for the human below the `---` line.
3. **Derive the role content from `.framework/editor/novel/filters/override/SKILL.md`**, customized to the novel form per the readme conventions: identity "novel pipeline", applies to every chapter, command file at `workspaces/projects/<bookname>/pipeline/filters/override/filter.md`, model updates on `workspaces/projects/<bookname>/pipeline/chapters/<n>/chapter.json`, instruction scope "every chapter" (`Introduction`, `1..N`, `Conclusion`).
4. **Align with whatever the readme's sub-indexes declare** (the prose voice/signature set, reference texts, syntax samples, and theme sets under `signatures/`, `references/`, `syntax/`, `themes/`) — the override layer must not contradict the stereotype set the pipeline will use.
5. Leave the trailing `## Instructions` section empty below the `---` line and never overwrite existing human instructions there.

**Important:** Only create registry entries in `filters/filters.json` for filters named in the selected book plan's `filter_chain`. Do not create filter folders at scaffold (folders are created lazily on first run), and do not add registry entries for default filters that the book plan omits. The order must match the book plan exactly.

## Source Destination

Create:

```text
workspaces/projects/<bookname>/published/chapters/
```

Do not write finished chapters or `book.md` during layout.

## Verification

Before reporting completion, verify:

- Root files exist: `book.json`, `characters.json`, `masterprompt.md`, `workshop_metadata.md`, `progress.json`.
- `filters/filters.json` exists and names the filters selected from `book.json`'s `filter_chain` (or the default novel preset chain if no book plan exists) in the exact order declared. No per-filter folders are created at scaffold; each filter creates its folder on first run.
- Every chapter in `Introduction -> 1..N -> Conclusion` has `model.json`, `mood.json`, `chapter.md`, a `history/` folder, and `segments/1/segment.json`.
- Every `segments/1/` has `writer/`, `editor/`, `latest/`, `version/`, and `translator/` folders.
- No chapter or segment folders were created outside the canonical paths.
- `workspaces/projects/<bookname>/published/chapters/` exists and contains no unfinished generated prose unless a later workflow created it.
