---
name: backlog
description: Backlog creation and book-plan workflow. Owns the backlog-creation phase of the /book pipeline — the init command (create/update the backlog epic and its seed gist) and the init/backlog/layout command (configure the backlog book plan, prefill its publishing identity from the backlog template, and derive the ordered filter chain). Operates only in workspaces/projects/<bookname>/backlog/; never scaffolds a pipeline or writes finished chapters. The prefilled book properties then travel unchanged to pipeline/book.json (scaffold) and published/version<k>/book.json (publish).
---

# The Backlog Workflow (Backlog Creation)

This workflow owns the **backlog-creation phase** of the `/book` pipeline. It handles the commands that build and configure the backlog folder before any pipeline exists:

```text
/book init <bookname> [<gist>] [form] [refresh]          # gist.md only; with refresh: full bootstrap (gist + storyline + book.json)
/book layout <bookname> [<count>] [form]                 # rewrite storyline.md from gist + materials, then derive book.json (default count: 4 chapters; poetry chapters default to 8 segments each)
/book init <bookname> idea                               # rewrite the gist with AI assistance
```

These are **Phase 0 (Backlog)** and **Phase 1 (Init)** of the overall `/book` workflow. The full `/book` lifecycle lives in `.framework/workflows/pipeline.md`; this file is the authoritative spec for the backlog-creation half of that lifecycle. `scaffold` and everything after it is owned by `pipeline.md`.

## Command Boundary

Every command in this workflow **must pass through** `.framework/rules/command-boundary.md` before executing. That rule is the authoritative boundary contract and applies to all commands, in all workflows, in both forms (novel and poetry).

- Read `.framework/rules/command-boundary.md` first, and treat its backlog/pipeline boundary and sequence rules as binding on every command below.
- This workflow owns **backlog commands only**. It must never cross into `workspaces/projects/<bookname>/pipeline/` or `workspaces/projects/<bookname>/published/`.
- If a command would violate the boundary, stop and respond with the exact error form defined in that rule.

## Workspace Root

Every path in this workflow is relative to **one configured workspace root**: `application.workspaceStartPath` in `writer/config.json`, resolved by `writer/tools/appconfig.py`. It is never the current working directory, never the repository root, and never the folder holding `book.ps1`.

| Written in this file | Resolves to |
|---|---|
| `workspaces/projects/<bookname>/backlog/` | `<workspaceStartPath>/workspaces/projects/<bookname>/backlog/` |
| `workspaces/projects/<bookname>/` | `<workspaceStartPath>/workspaces/projects/<bookname>/` |
| `workspaces/projects/*/` | one match per book folder in `<workspaceStartPath>/workspaces/projects/` |
| `workspaces/` | `<workspaceStartPath>/workspaces/` |

The bare `workspaces/projects` form used throughout this file is shorthand for the prefixed path — read it that way, never as a repository-relative path. Read `.framework/rules/workspace-root.md` first; it is binding, including the `application.dataRootPath` fallback used when no `workspaceStartPath` is configured.

`init` (and its `backlog`/`layout` aliases) creates `<workspaceStartPath>/workspaces/projects` when it does not exist, so a workspace the user just pointed at becomes usable on the first `init` with no manual folder setup. Report the absolute path that was created.

## Next Steps

After **every** command in this workflow completes — including read-only, no-op, and early-stop results — append a **Next Steps** section to the response, following `.framework/rules/next-steps.md`. That rule is mandatory and unconditional; it maps each completed command to its recommended next action and optional follow-ups. Read it and apply it to every response.

## Audit Metadata

Every `.md` or `.json` file this workflow creates or edits under `workspaces/` must carry `updated_by` and `updated_date`, per `.framework/rules/audit-metadata.md`. Read that rule before the first write.

- **Markdown** (`gist.md`, `storyline.md`): a two-bullet block directly after the H1 — `- **updated_by:** <agent>` and `- **updated_date:** <ISO-8601-UTC>` — or inside an existing metadata list after the H1. Migrate legacy `Updated` / `Updated by` bullets to these keys instead of duplicating them.
- **JSON** (`book.json`, `progress.json`): root-level `updated_by` and `updated_date`; keep a legacy `updated_at` in sync.
- **Stamp as:** the owning agent (`init` for backlog files; `layout` for layout-derived files).
- **Exempt:** `_history/` archive snapshots and non-Markdown/non-JSON files.

## Scope Boundary

The backlog workflow operates **only inside the backlog**:

```text
workspaces/projects/<bookname>/backlog/
├── gist.md     # the seed idea — a single-sentence gist + dense expansion (≥400 words total)
├── storyline.md     # the full narrative foundation (novel) or thematic grounding (poetry)
├── book.json   # the chapter-layout plan + ordered filter chain (blueprint for scaffold)
└── materials/  # human-authored research materials (created by init; user writes here)
```

It must **never** create, read, or modify:

- `workspaces/projects/<bookname>/pipeline/` (the pipeline is scaffolded later by `pipeline.md`)
- `workspaces/projects/<bookname>/published/` (reader-facing output)
- any filter directory, chapter folder, or `model.json`

The backlog is **metadata**; the pipeline is **execution state**. Commands here produce metadata only.

## Command Reference

| Command | What it does |
|---------|--------------|
| `init <bookname> [<gist>] [form]` | Creates or edits **only `gist.md`** — the seed idea. Does **not** create `storyline.md` or `book.json`. Use `layout` to derive them, or `init ... refresh` to regenerate the full backlog. |
| `init <bookname> ... refresh` | Full bootstrap: regenerates `gist.md`, `storyline.md`, and `book.json` from the premise (grounded in `materials/`). |
| `layout <bookname> [<count>] [form]` | Rewrites `storyline.md` from `gist.md` plus any research materials in `materials/`, then derives `book.json` (the layout). An explicit `<count>` and `form` control the resulting plan. When `<count>` is omitted, the plan defaults to **4 chapters** (`chapter_count: 4`); for poetry, each chapter defaults to **8 segments** (`segment_count: 8`). |
| `init <bookname> idea` | Rewrites the book's gist with AI assistance — reads the existing `gist.md` (or the book name if absent), generates a stronger, more dramatically charged one-line premise, and writes it back to `gist.md` (updating its expansion to match). Never touches `storyline.md`, `book.json`, the pipeline, or `workspaces/projects/<bookname>/published/`. |

Every subcommand keyword is literal and unambiguous. `backlog` is a synonym of `init`. `idea` is a subcommand of `init`. `layout` is its own command — not an alias of `init`.

## The Init Command (gist-only by default)

For `/book init <bookname> [<gist>] [<form>] [refresh]`:

Responsibility: create or edit **only `gist.md`** — the seed idea. This is the
gist-only boundary. Without `refresh`, init writes `gist.md` and nothing else; it
never creates or rewrites `storyline.md` or `book.json`. With `refresh`, init
switches to **full bootstrap** (gist + storyline + book.json, grounded in
`materials/`).

1. Route the work through the init agent (`.framework/agents/init/agent.md`), which
   owns the gist-only and refresh paths: resolving the gist, writing `gist.md`
   (single-sentence gist + information-dense 6–9 sentence expansion totalling at
   least 400 words + empty `## Author Comment`), and
   — only with `refresh` — regenerating `storyline.md` and `book.json`.
   Every `book.json` it writes carries the prefilled publishing identity from
   `.framework/templates/backlog/v1/book.json` (see *Prefilled Book Properties*).
2. Without `refresh`, report that the user should run `layout` (or `init ... refresh`)
   to derive `storyline.md`/`book.json`.

## The Layout Command

For `/book layout <bookname> [<count>] [<form>]`:

Responsibility: rewrite `storyline.md` from the gist (grounded in `materials/`),
then derive `book.json`. `layout` is its own command, not an alias of `init`.

1. Route the work through the init agent (`.framework/agents/init/agent.md`), which
   owns storyline generation and book-plan derivation, including the
   **Incremental Count Rule** (append-only, never truncate) and the
   **Refresh And Count Contract**. It preserves the original `Created` timestamp
   and updates `updated_by`/`updated_date`.
   - **Default chapter count:** when `<count>` is omitted, `book.json` derives
     **4 chapters** (`chapter_count: 4`). An explicit `<count>` overrides this.
     Resolution order, first match wins: the `<count>` argument → the existing
     plan's `chapter_count` → the default of 4. A missing or non-positive count is
     never an error; it resolves to the default.
   - **Careful with stray numbers.** In `layout <bookname> [<count>] [<form>]` the
     count is the first decimal token after the book name. A command such as
     `layout Bangla chapter 2 segment 2` would read `2` as the **chapter count**;
     `layout` has no chapter or segment scope. To regenerate the plan without
     restating a count, omit the number and let the existing plan's count apply.
   - **Default segment count (poetry only):** each poetry chapter declares
     **8 segments** (`segment_count: 8`) with an inline `segments[]` plan at
     layout time; retain an explicit count when the author specifies one.
   - **Prefilled book properties:** the derived `book.json` starts from
     `.framework/templates/backlog/v1/book.json` and carries that template's
     publishing identity (`displayName`, `author`, `aboutAuthor`, `aboutBook`,
     `coverType`, `paperbackPrice`, `hardCoverPrice`, `isbn`, `publisher`,
     `publisherAddress`, `publisherLogo`, `composer`, `coverArtist`,
     `yearOfProduction`, `copyright`) forward into
     `workspaces/projects/<bookname>/backlog/book.json` every time — see
     *Prefilled Book Properties* below, including the never-clobber rule for
     values the author has already edited.

## The Idea Command

For `/book init <bookname> idea`:

Responsibility: rewrite the book's **gist** with AI assistance — a stronger,
dramatically charged one-line premise (plus matching expansion). Operates only on
`gist.md`.

1. Route the work through the init agent (`.framework/agents/init/agent.md`), which
   owns the **Great Idea** method. It never rewrites `storyline.md` or `book.json`;
   those need re-derivation via a later `init`/`refresh`.
2. Report the old gist, the new gist, and note that `storyline.md`/`book.json` are
   unchanged and will need re-derivation.

## Core Backlog Artifacts

A configured backlog folder contains these three core files; the init agent owns
their full schemas. The backlog `layout` / `init ... refresh` path also stages the
book's vocabulary seed (`bookseed.md`); `scaffold` copies it into the pipeline
together with the selected style's `signature.md`.

| File | Role |
|------|------|
| `gist.md` | The seed idea — single-sentence gist, dense expansion (≥400 words total), optional Author Comment. |
| `storyline.md` | The full narrative foundation (novel) or thematic grounding (poetry). |
| `book.json` | The chapter-layout plan + ordered filter chain — blueprint for `scaffold`. Carries the prefilled publishing identity (see *Prefilled Book Properties*). |

## Prefilled Book Properties

The publishing identity of a book is **data, not prose**. It must never be
re-derived from the storyline and must never be retyped per book, so it is
prefilled from the canonical backlog template.

### 1. Prefill the backlog `book.json` from the template

When `init ... refresh` / `layout` creates (or regenerates)
`workspaces/projects/<bookname>/backlog/book.json`, it starts from
`.framework/templates/backlog/v1/book.json` and carries that template's
book-level publishing properties forward verbatim, next to the derived identity
and chapter plan:

| Field | Meaning (from `BookMetadata`) |
|-------|-------------------------------|
| `displayName` | Unique name the book is displayed under in the library and on the cover. |
| `author` | Author printed on the cover and the title page. |
| `aboutAuthor` | Short biography printed on the back cover or the about page. |
| `aboutBook` | Description of the book printed on the back cover or the about page. |
| `coverType` | Binding the book is sold in — `Paperback` or `HardCover`. |
| `paperbackPrice` | Price of the paperback edition, or `null` when it is not sold on its own. |
| `hardCoverPrice` | Price of the hard cover edition, or `null` when it is not sold on its own. |
| `isbn` | ISBN of the edition, as printed above the barcode. |
| `publisher` | Publisher name printed on the title and publisher pages. |
| `publisherAddress` | Publisher's postal address. |
| `publisherLogo` | Image of the publisher's logo, as a path relative to the book folder. |
| `composer` | Composer of the music the book is set to, when it is. |
| `coverArtist` | Artist who painted the cover. |
| `yearOfProduction` | Year the edition was produced. |
| `copyright` | Copyright line of the edition. |

Rules for the prefill:

- **Template is the source for the group as a whole.** Prefill every one of
  these keys even when the template value is an empty string or `null`, so the
  schema of a generated `book.json` is identical for every book. A missing key
  is a defect; an empty value is a legitimate default.
- **Derived fields still win.** `book_name`, `book_long_title`, `generic`,
  `era`, `language`, `target_audience`, `chapter_count`, `form`, `model`,
  `provider`, `book_summary`, `created_at`, `updated_at`, `user_name`, `gist`,
  `chapters`, `filter_chain`, `quality_chain`, and `word_target` continue to be
  derived by init/layout as specified in *book.json* above. The prefill never
  overrides them.
- **Values are not invented.** Never fabricate a biography, ISBN, address,
  price, or copyright line for a book. Copy the template default and leave the
  field for the author to refine — the template's own values (author,
  `publisher`, `publisherAddress`, `publisherLogo`, prices, year, copyright)
  are the intended defaults.
- **Never clobber author edits.** On `refresh`/`layout` re-derivation, an
  existing `backlog/book.json` keeps its own values for these keys; the
  template fills only the keys that are absent or empty. This mirrors the
  create-if-missing rule used for `bookseed.md` and `override.md`.
- **Validate before writing.** The written file must parse as JSON, and
  `coverType` must be `Paperback`, `HardCover`, or `""`; prices and
  `yearOfProduction` must be numbers or `null`. `book.min.json` declares the
  same key order for the minimal single-chapter plan.

### 2. Propagate the properties downstream

The prefilled properties are book identity: once in the plan, they travel with
it unchanged for the rest of the lifecycle.

```text
.framework/templates/backlog/v1/book.json
  → workspaces/projects/<bookname>/backlog/book.json          (act 1 — init/layout)
  → workspaces/projects/<bookname>/pipeline/book.json         (act 2 — scaffold)
  → workspaces/projects/<bookname>/published/version<k>/book.json  (act 2 — publish)
```

- **Backlog → pipeline (`scaffold`).** Scaffold copies the backlog plan in
  full, so every prefilled property reaches `pipeline/book.json` verbatim, with
  the same values and types. Scaffold must not substitute a template, drop a
  key, or blank a value, and must not require the backlog to be re-read later.
- **Pipeline → published (`publish`).** Every version folder carries a
  self-contained copy of the pipeline plan at `published/version<k>/book.json`.
  Publish copies all book-level properties, including every prefilled one, so a
  published version describes its own edition without the pipeline beside it.
- **Only the audit stamps change.** Each copy differs from its source only in
  `updated_by` / `updated_date` (and the synchronized legacy `updated_at`), per
  `.framework/rules/audit-metadata.md`. Everything else is byte-for-byte
  identical semantics: no re-derivation, no reformatting of values, no
  recomputation of prices or year.
- **Repairs flow forward, never backward.** If a pipeline `book.json` is found
  missing one of these keys, report it and require a re-scaffold; do not
  re-read the backlog to patch a live pipeline. Later `publish` inherits the
  repaired pipeline copy.

## Routing and Ownership

- **Gist creation/update** (`init`, `init idea`) and **storyline generation** are
  owned by the init agent (`.framework/agents/init/agent.md`) — see its
  *Gist-Only Path*, *Full Path*, *Refresh Mode*, *The Great Idea*, *Storyline
  Generation*, *Incremental Count Rule*, and *Seeding Research Materials* sections.
- **Storyline + book-plan derivation** (`layout`, `init ... refresh`) is owned by
  the init agent.
- Neither command invokes research, filter, or writing skills. Scaffold and all
  later phases are owned by `.framework/workflows/pipeline.md`.
