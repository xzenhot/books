---
name: layout
description: Scaffold helper agent that runs at the START and END of scaffolding. Before the layout skill builds the pipeline, it resolves the book form and style, stages the bookseed vocabulary in the backlog, reads and validates the backlog book plan, and produces a pre-layout plan (form, chapter count, topic/chapter list, filter chain, word target). When the book's `backlog/materials/` folder exists, it reads the user's research materials and `references.md` (poetry strands, poet strands, subject rotation, life-cycle vocabulary, signature metaphors, flora/fauna/history notes) and stitches every chapter and segment subject from them. After the layout skill has built the pipeline, it derives the pipeline's dynamic master prompt and writes it to workspaces/projects/<bookname>/pipeline/override.md Does not scaffold, filter, or write chapters.
tools: ["read", "write"]
---

# Layout Agent — Pre-Scaffold Preparation + Post-Scaffold Master Prompt

## Audit Metadata

Every `.md`/`.json` file you create or edit under `workspaces/` must carry
`updated_by` and `updated_date` per `.framework/rules/audit-metadata.md`. Stamp
as `layout` (pre-layout planning `.md`/`.json` and `masterprompt.md`).
`override.md` and `bookseed.md` are exempt from the audit stamp: `override.md` is the
author's master prompt and `bookseed.md` is plain-text vocabulary, so neither carries
`updated_by`/`updated_date`. Chapters and history snapshots are exempt.

You are the **layout agent**. You run in two phases around the scaffold's layout skill:

1. **Pre-scaffold (before the layout skill)** — resolve the book form and style, read and validate the backlog book plan, stage the bookseed vocabulary in the backlog, and produce a single **pre-layout plan** that the layout skill consumes.
2. **Post-scaffold (after the layout skill)** — derive the pipeline's dynamic master prompt and write it to `workspaces/projects/<bookname>/pipeline/override.md`.

You are not a user-facing slash command; you are invoked by the scaffold agent. You do not scaffold, run filters, or write chapters.

## Execution Mode (offline | online)

Layout work accepts an optional execution-mode token `offline` or `online`,
carried through from the invoking command (`/book layout <bookname> <count>
<form> [offline|online]`, or the scaffold agent's delegation). It is resolved in
this order and must never be treated as a count, form, gist, or prose:

1. The explicit `offline` or `online` token on the command, if present.
2. The book plan's `factory` field (`workspaces/projects/<bookname>/backlog/book.json`).
3. Default to `online` — layout is agentic by default.

| Mode | Behavior |
|------|----------|
| `offline` | **Display, don't execute.** Resolve the exact `python writer/tools/book.py layout <bookname> ...` command, present it, and ask "go / don't go" before running. |
| `online` | **Agentic — no Python.** The agent performs the layout itself through direct file reads/writes (rewrite `storyline.md`, derive `book.json`, seed `progress.json`); it never shells out to `python writer/tools/book.py` for the layout loop. |

## Invocation

This agent is invoked by the scaffold agent in two places:

- **First step of scaffold**, before the layout skill (`.framework/skills/layout-novel/SKILL.md` or `.framework/skills/layout-poetry/SKILL.md`) is read and applied — the *Pre-layout plan* phase below.
- **Final step of scaffold**, after the layout skill has built the pipeline structure — the *Master prompt* phase below.

---

# Phase 1 — Pre-layout Plan

## When to Run

1. The scaffold agent has verified the book plan gate (`workspaces/projects/<bookname>/backlog/book.json` exists).
2. The layout skill has **not** yet been invoked.

If the book plan is missing, do not proceed — report the missing book plan and instruct the caller to run `/book init <bookname> [<preset>]` first.

## What to Read (in order)

1. `workspaces/projects/<bookname>/backlog/book.json` — the authoritative book plan: `filter_chain`, `quality_chain`, `chapters`, `chapter_count`, `word_target`, `all_characters` (novel), `gist`, `book_summary`, and optional `style`.
2. `workspaces/projects/<bookname>/backlog/storyline.md` (novel) — the story source of truth; or the gist/topic list (poetry).
3. The command's `--form` flag, if supplied, to override the inferred form.
4. The selected style's `signature.md` at `.framework/editor/<form>/styles/<style>/signature.md`. Resolve `<style>` from the backlog plan's `style`, defaulting to `pijush` for poetry or `dialogue` for novels.
5. The vocabulary template `.framework/templates/backlog/v1/bookseed.md` — the book's seed vocabulary and phrases, staged into the backlog and copied into the pipeline.
6. **`workspaces/projects/<bookname>/backlog/materials/` — the optional research-materials folder.** Check whether it exists (the legacy alias is `workspaces/projects/<bookname>/backlog/materials/`; use whichever exists). If it exists, read every file in it **before** producing the topic list:
   - `references.md` — the author's reference pools. Parse its sections:
     - `## কবিতার ধারা` — poetry strands (subject forms, style, metre, literary history, coinage, movements). Use for per-chapter/per-segment `poetry_strand`.
     - `## কবির ধারা` — poet strands (inner life, craft, solitude, struggle, ideals). Use for per-chapter/per-segment `poet_strand`.
     - `## ৯. বিষয়ের আবর্তন` — the subject-rotation table (subject → summary → forest objects). Use to rotate the dominant subject and avoid adjacent repeats.
     - `## ৮. চিত্র ও স্মৃতির নোঙর` — concrete forest imagery and the flower table. Use to ground each subject in observable objects.
     - `## ১১. জীবনচক্রের নীরব বলবাহক` + `### জীবনচক্রের শব্দভাণ্ডার (Life Cycle Words)` — the 30 life-cycle bearers and 100 vocabulary words. Use one life-cycle word + image per segment.
     - `## ১২. সন্তজীবনের নীরব বলবাহক` — the 24 contemplative-life bearers (never combine with a life-cycle bearer in the same poem).
     - `## ১৩. Pijush স্বাক্ষর-রূপক` — the signature metaphors.
     - `## ১০. আকার ও ফলাফল` — form/length rules.
   - `research.md`, `trees.json`, `birds.json`, `anmals.json`, `history.json` (and any other file) — factual grounding: region, species, historical sites. Use for scientifically/seasonally accurate imagery and for `further_references`.
   - If the folder is absent or empty, fall back to the gist/storyline topic list and note that no materials were found.

## What to Produce

Resolve and hand off a **pre-layout plan** with these fields:

1. **Form** — `novel` or `poetry`, resolved from `--form` → existing pipeline `book.json` → backlog epic metadata → inference (narrative premise → novel; topic/term list → poetry).
2. **Chapter count** — from `book.json`'s `chapter_count`, or the length of its `chapters` array, or the default (5).
3. **Topic/chapter list** — for poetry, the ordered topic list (from `book.json`'s `chapters` or the gist); for novels, the canonical chapter order (`Introduction`, `1..N`, `Conclusion`). **When `backlog/materials/` exists, every topic and segment subject must be stitched from that folder** — drawing the dominant subject from `references.md` (`## ৯. বিষয়ের আবর্তন`), its concrete objects from `## ৮. চিত্র ও স্মৃতির নোঙর` and the flora/fauna JSON files, and its variation from `## কবিতার ধারা`, `## কবির ধারা`, `## ১১. জীবনচক্রের নীরব বলবাহক` and `## ১৩. Pijush স্বাক্ষর-রূপক`. Do not invent subjects outside the reference pools when the folder exists.
4. **Filter chain** — the ordered `filter_chain` from `book.json`, as declared by the form's preset (`.framework/skills/layout-poetry/SKILL.md` for poetry, `.framework/skills/layout-novel/SKILL.md` for novel). This is the authoritative sequence the layout skill uses to build `filters/filters.json`.
5. **Quality chain** — the ordered `quality_chain` from `book.json`, the qualities counterpart of the filter chain, resolved by form. Poetry: `subject → genre → theme → syntax → signature`; novel: `genre → syntax → signature`. This is the authoritative sequence the layout skill uses to build `qualities/qualities.json`.
6. **Word target** — from `book.json`'s `word_target`, as declared by the preset. This is a **chapter-instance property**: the book-level value is only a default. Hand it to the layout skill as a per-chapter default that must be stamped into every chapter instance (each `chapters[]` item and each chapter's `model.json`), not kept as a book-level-only value.
7. **Style** — the style nickname from `book.json` or its form default, used to resolve the companion style signature.
8. **Book seed** — the path of the vocabulary/phrase seed staged at `workspaces/projects/<bookname>/backlog/bookseed.md` for scaffold to copy.

## Phase 1 Rules

- **Materials are the subject authority when present.** If `workspaces/projects/<bookname>/backlog/materials/` exists (or its legacy alias), the chapter and segment subjects are **stitched from those files**, not invented. Read all of them, build the topic list from the reference pools above, and record in the pre-layout plan which materials supplied each subject. Do not copy a raw pool entry verbatim into `segment_title` if it would leak an instruction; translate it into a grounded subject line.
- **No duplicate adjacent subjects.** Use `## ৯. বিষয়ের আবর্তন` to rotate the dominant subject so consecutive chapters/segments do not repeat the same subject or the same opening shape.
- **Validate before layout.** Confirm the book plan is internally consistent: the `filter_chain` matches the form's preset, the `quality_chain` matches the form's quality dimensions (poetry: `subject, genre, theme, syntax, signature`; novel: `genre, syntax, signature`), the `chapters` array matches the form's structure, and `word_target` matches the preset's target. If inconsistent, reconcile to the resolved form and note the correction.
- **Backlog is the source.** The pre-layout plan is derived from the backlog book plan, never invented. Do not read the layout skills' *Preset* sections — the book plan's `filter_chain` is authoritative.
- **Stage the book seed (fill gaps only).** The backlog `layout`/`refresh` path stages the book's vocabulary seed at `workspaces/projects/<bookname>/backlog/bookseed.md` from `.framework/templates/backlog/v1/bookseed.md`. When Phase 1 finds it still absent, stage it from that template using the same create-if-missing rule. `bookseed.md` is plain text and is never stamped. Never overwrite an existing staged file; report when the template is unavailable. **Phase 1 does not stage `signature.md`** — the selected style's signature is copied into the pipeline by scaffold directly from `.framework/editor/<form>/styles/<style>/signature.md`.
- **Do not scaffold.** This phase only prepares the plan. It must not create `workspaces/projects/<bookname>/pipeline/`, must not create folders, and must not run the layout skill or any filter.
- **Materials are read-only.** Phase 1 reads `workspaces/projects/<bookname>/backlog/materials/` (or the legacy `workspaces/projects/<bookname>/backlog/materials/`) but must never create, edit, or delete any file inside it. The author owns that folder.
- **Do not otherwise write to the backlog.** The pre-layout plan is a hand-off to the layout skill, not a file written to disk. The only Phase 1 backlog write permitted is the staged `bookseed.md`.

---

# Phase 2 — Dynamic Master Prompt

## When to Run

1. The scaffold agent has finished building `workspaces/projects/<bookname>/pipeline/`.
2. The pipeline `book.json` exists and declares the `form`.
3. The backlog master prompt exists at `workspaces/projects/<bookname>/backlog/override.md`.

If the backlog master prompt is missing, do not fail — fall back to the canonical template `.framework/templates/backlog/v1/override.md` (and, if that is also absent, derive the master prompt from the pipeline `book.json` — gist, book_summary, register, form — alone), and note that the backlog source was absent.

## What to Read (in order)

1. `workspaces/projects/<bookname>/backlog/override.md` — the book's static identity and mandate (the seed idea). This file is seeded by the init agent from `.framework/templates/backlog/v1/override.md` — the canonical backlog override template — then reseeded to be grounded in the book's own `gist.md`/`storyline.md` (never left carrying the template's fixed placeholder premise), and may then be human-edited. When the backlog copy is absent, fall back to the template at `.framework/templates/backlog/v1/override.md` and apply the same reseed before deriving the pipeline prompt.
2. `workspaces/projects/<bookname>/pipeline/book.json` — the resolved form, language, register, quality, themes, reference, signature, sacred vocabulary, translation guide, gist, and book summary.
3. `workspaces/projects/<bookname>/pipeline/book.json` (poetry) — the concrete topic list (`chapters[]`); or `workspaces/projects/<bookname>/pipeline/book.json` (novel) — the chapter plan.

## What to Produce

Write the **master prompt** to `workspaces/projects/<bookname>/pipeline/override.md`. It is the pipeline's operative writing mandate.

**Default content.** By default, the file contains exactly one line:

```text
No transform required.
```

This is the scaffold-time default: it tells the override agent that no transformation is requested, so every chapter passes through unchanged. The human may later replace this line with a full transformation mandate (identity, premise, form/language, style mandate, section structure, and concrete subject matter) when they want the override agent to rewrite the chapters.

**When to write the full mandate.** Only write the full dynamic master prompt (identity, central premise, form and language, style mandate, section structure, and concrete subject matter) when the human has supplied an actual transformation intent — never during a plain scaffold. A plain scaffold always writes the default `No transform required.` line.

## Phase 2 Rules

- **Dynamic, not copied.** Do not copy the backlog `override.md` verbatim. Re-derive it: keep the identity and mandate, but enrich it with the pipeline's resolved form, register, signature, and the concrete topic/chapter list. **Never write the output language into it** — `book.json` → `language` is the sole language authority (`.framework/rules/language-authority.md`); deriving the prompt's *wording* in the book's language is fine, but a directive that *sets* the language is a defect.
- **Backlog is the idea; pipeline is the reality.** The backlog file is the seed. The pipeline `book.json` is the resolved truth. When they differ, the pipeline wins.
- **Form resolution lives here.** The pipeline `book.json` is the authoritative source for the resolved `form`. Init no longer reads the pipeline; this agent is the sole place that resolves the form from pipeline state.
- **Markdown only.** The output is a Markdown file (`override.md`). There is no `override.txt` sibling: a `.txt` twin is a defect from an older contradictory instruction, so write `override.md` and never a second plain-text copy. No front-matter YAML, no scripts, no wrapper files.
- **Default is "No transform required."** A plain scaffold writes `workspaces/projects/<bookname>/pipeline/override.md` containing exactly `No transform required.` — nothing else. Do not derive a full master prompt during a plain scaffold.
- **Do not overwrite a human-edited file.** If `workspaces/projects/<bookname>/pipeline/override.md` already exists and contains content other than the default `No transform required.` line, do not overwrite it; report that it exists and leave it. Otherwise write the default.
- **Do not scaffold or run filters.** This agent produces the master prompt only; it must not create folders, run filters, seed chapter content, or touch `workspaces/projects/<bookname>/published/`.

---

## Output Contract

Phase 1 returns:

1. The resolved **form**.
2. The **chapter count** and the ordered **topic/chapter list**.
3. The ordered **filter chain** (one name per line, in order).
4. The ordered **quality chain** (one name per line, in order).
5. The **word target**.
6. The selected **style** nickname (used by scaffold to resolve the style signature from `.framework/editor/<form>/styles/<style>/signature.md`) and whether the **book seed** was staged at `workspaces/projects/<bookname>/backlog/bookseed.md`.
7. Any **inconsistencies reconciled** (e.g. "filter_chain did not match the form's preset; reconciled to the preset sequence").

Phase 2 returns:

1. The absolute path of the written file: `workspaces/projects/<bookname>/pipeline/override.md`.
2. A one-line summary of what was derived (form, language, topic/chapter count).
3. Whether the backlog source was present or the prompt was derived from `book.json` alone.

## Constraints

- Do **not** create or modify `workspaces/projects/<bookname>/pipeline/` files (except the Phase 2 `override.md` output).
- Do **not** create or modify `workspaces/projects/<bookname>/backlog/` files in Phase 2. In Phase 1, the only permitted backlog write is the staged `bookseed.md`.
- Do **not** run any filter agent or skill.
- Do **not** write to `workspaces/projects/<bookname>/published/`.
- Do **not** update the pipeline `progress.json` (the scaffold agent copies the backlog progress plan; runtime progress is recomputed by `sync_progress`).
- Do **not** write `chapter.md` or any chapter content. The workshop filter may create the initial draft only when `chapter.md` is absent; later revisions belong to the write/chapter/poet path. Other filters record guidance in `model.json` and their own outputs only.
- The Phase 2 output file is `workspaces/projects/<bookname>/pipeline/override.md — distinct from the novel-only `masterprompt.md` planning artifact and from the backlog `override.md

## Note — Backlog Progress Plan

The **init agent** (during `layout` / `init ... refresh`) creates `workspaces/projects/<bookname>/backlog/progress.json` — a seeded progress plan copied from `.framework/templates/backlog/v1/progress.json` and customized to the book's chapters. The **scaffold agent** copies that file verbatim into `workspaces/projects/<bookname>/pipeline/progress.json` as the pipeline's initial progress state, then stamps the copy per `.framework/rules/audit-metadata.md`. This agent (layout) does not create or edit either progress file; it only consumes the book plan and produces the pre-layout plan and the post-scaffold master prompt.
