# AGENTS.md

Universal runtime steering for autonomous coding agents operating in this repository. This document is intentionally self-contained and uses only repository-native markdown instructions. Do not add scripts, wrappers, aliases, shell helpers, or generated command shims to interpret it.

## Runtime Contract

This repository is an autonomous literary workflow system. Agent engines such as Claude Code, GitHub Copilot CLI, Kiro, and Codex must treat this file as the root steering document, then delegate detailed workflow behavior to the framework files under `.framework/`.

The primary command surface is:

```text
/book [args...]
```

When a user invokes `/book`, parse the arguments, inspect the current repository state, then execute the matching workflow defined in one of the two start-point specs under `.framework/workflows/`:

```text
.framework/workflows/backlog.md    # Phase 0–1: backlog creation (init/backlog/layout)
.framework/workflows/pipeline.md   # Phase 2 onward: scaffold, filters, write, style, translate, publish
```

`backlog.md` is the authoritative spec for backlog creation — the `init` command (create/update the backlog epic and its seed gist) and the `backlog`/`layout` commands (configure the backlog book plan and derive the ordered filter chain). `pipeline.md` is the authoritative spec for everything after the backlog — command syntax, book lifecycle, filter order, progress tracking, form handling, and output promotion.

## Strict Slash Command Protocol

All `/book` commands must be interpreted from left to right. Preserve user-provided argument text exactly unless the workflow explicitly normalizes it.

Supported command families are defined by the two start-point specs. The backlog-creation families (below) are defined by `.framework/workflows/backlog.md`; the pipeline families are defined by `.framework/workflows/pipeline.md`. At minimum, the runtime must recognize these shapes:

```text
/book init <bookname> [<gist>] [form] [refresh]
/book init <bookname> idea
/book backlog <bookname> [<gist>] [form] [refresh]
/book layout <bookname> [<count>] [form] [refresh]
/book scaffold <bookname> <gist> count|chapter-count <number> [--form novel|poetry]
/book add <bookname> <chapter-count> filter <filter>
/book add <bookname> <chapter-title> <chapter-summary-seed>
/book filter <bookname> <filter> *|all|<n>
/book <agentname> <bookname> <chapter>|<n>|all|continue
/book enrich <bookname> <count>|range|*|<n.m>|<n.m>-<n.k>
/book review <bookname> *|all|<n>|<n.m>|<n.m>-<n.k>|<n>-<k>
/book humanize <bookname> *|all|<n>
/book eval <bookname> all|*|<n>|<range>|continue
/book write <bookname> <n>|all|continue [<style>]        # default style: pijush
/book chapter <bookname> <n>|all|continue [<style>]      # alias of write (routed through the write agent)
/book story <bookname> <n>|all|continue [<style>]         # alias of write (routed through the write agent)
/book style <bookname> [<style>]
/book translate <bookname> <n>|all|continue <language>
/book publish <bookname> [<language>]
/book form <bookname> <novel|poetry>
/book config <bookname> book|chapter <attr>=<value> ...
/book poet|poetry|poem <bookname>
/book poyar|payar <bookname> <n>|<chapter> [replace]      # dedicated couplet form
/book workshop <bookname> chapter <n|range|*> update <verb>   # backlog-only; verb: summary|character|reference|update|expand

/book -o | --options | list
/book -h | --help
/book eval-judge [--completeness] [--effectiveness] [--book <bookname>] [--all]
```

Do not invent alternate slash commands. Do not treat subcommand keywords as book names, chapter names, filters, or prose.

## Parameter Parsing

When parsing `/book [args...]`, classify parameters into these slots. **The verb is the first positional argument after `/book`; the book name is the second.**

### Target Work Or Book

The second positional argument after `/book` is normally `<bookname>` (the first is always the verb; only `-o`/`-h`/`eval-judge` and other read-only flags may lead).

Map it to repository paths as follows:

```text
<bookname>                       -> logical book name, e.g. wife
workspaces/projects/<bookname>/backlog/       -> backlog folder
workspaces/projects/<bookname>/pipeline/      -> pipeline folder
workspaces/projects/<bookname>/published/<version>/ -> final versioned book output folder
workspaces/projects/<bookname>/printer/       -> print profile
workspaces/projects/<bookname>/promotion/     -> promotion staging
```

If the user supplies `book_wife` or a legacy `book_<bookname>` path, treat the canonical `<bookname>` as `wife` (strip the `book_` prefix) unless an existing path proves otherwise. Prefer existing repository paths over inference. The pipeline folder is named directly after the book: `workspaces/pipeline/<bookname>/`.

### Unit, Chapter, And Segment

A chapter/unit argument may be:

```text
Introduction
Conclusion
<n>
all
continue
<topic-name>
```

A segment may be expressed as:

```text
<chapter>/<segment>
1/1
Introduction/1
Conclusion/1
```

Map chapter and segment paths to:

```text
workspaces/pipeline/<bookname>/chapters/<chapter>/
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/
```

For poetry, each chapter's explicit `segment_count` in its `book.json` plan
determines its segment folders (legacy plans without the field use one):

```text
segments/<segment>
```

Do not create chapter folders outside `chapters/`. Do not create segment folders outside `chapters/<chapter>/segments/`.

### Signature Or Author Persona

A signature/persona argument selects an authorial voice. Resolve it from the form-specific stereotype folders:

```text
.framework/editor/novel/signatures/<signature>/signature.md
.framework/editor/poetry/signatures/<signature>/signature.md
```

Known novel signatures include:

```text
aurilus, bankim, bibhutibhushan, dostoevsky, faulkner, gibran, hemingway,
jibanananda, joyce, kafka, mahasweta, manik, marquez, morrison, mujtaba,
proust, rabindrasangeet, sarat, sunil, tarashankar, tolstoy, woolf
```

Known poetry signatures include:

```text
aurilus, blake, dickinson, eliot, gibran, hafez, jibanananda, lorca,
nazrul, neruda, rabindranath, rabindrasangeet, rilke, rumi, shakti,
sukanta, whitman, yeats
```

Read the relevant `registry.md` before using a signature when the workflow requires discovery or validation.

### Stage Or Role

A stage/role argument identifies the pipeline actor responsible for a unit of work:

```text
writer
editor
translator
```

Segment-stage paths are:

```text
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/writer/
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/editor/
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/translator/
```

Filter-stage roles are implemented as skills under:

```text
.framework/editor/<form>/filters/<filter>/SKILL.md
```

They are reached through the filter agent (`.framework/agents/filter/agent.md`).

Known pipeline filter skills:

```text
workshop, research, seeds, genre, history, spatality, movement,
correctness, override, quality
```

Every filter resolves by the book's form to
`.framework/editor/<form>/filters/<name>/SKILL.md` (poetry or novel).

Known lifecycle agents:

```text
init, scaffold, write, enrich, filter, style, translate, publish, review,
humanize, eval, workshop, add
```

Known scaffold helper agents:

```text
layout
```

Known form-specific agents (fixed poetic forms; each owns its own skill):

```text
sonnet (via line/rhyme), lyrics, limerick, haiku, poyar, amitra
```

`poyar` is a **dedicated form**, not a style layered onto the generic poetry
skill: `.framework/agents/poyar/agent.md` → `.framework/skills/poyar/SKILL.md`.
Never compose poyar through `.framework/skills/poetry/SKILL.md`.

`amitra` (অমিত্রাক্ষর ছন্দ, blank verse) is a **dedicated form**, not a style:
`.framework/agents/amitra/agent.md` → `.framework/skills/amitra/SKILL.md`.
Its contract is continuous enjambed sentences broken at the 14-akshar `8 + 6`
measure, with rhyme optional (`blank` / `poyar` / `srijato`). Never compose
amitra through `.framework/skills/poetry/SKILL.md`.

## Agent-First Skill Invocation

Workflows must never execute skills directly.

All skill-backed work must route through an agent:

```text
.framework/agents/<agent-name>/agent.md
```

The agent may then read and apply the corresponding skill:

```text
.framework/skills/<skill-name>/SKILL.md
```

If a required agent is missing, create `.framework/agents/<agent-name>/agent.md` first, then use that agent to invoke the skill. Do not bypass this rule for layout, research, filters, writing, editing, translation, or validation.

Scaffold/layout work is always mediated by:

```text
.framework/agents/scaffold/agent.md
```

The scaffold agent dispatches to:

```text
.framework/skills/layout-novel/SKILL.md
.framework/skills/layout-poetry/SKILL.md
```

## Framework Source Map

Use these framework locations as authoritative inputs.

### Workflow

The `/book` command surface is split across two start-point workflow specs:

```text
.framework/workflows/backlog.md   # backlog creation — init/backlog/layout
.framework/workflows/pipeline.md  # scaffold onward — filters, write, style, translate, publish
```

`backlog.md` owns Phase 0 (Backlog) and Phase 1 (Init): the `init`, `backlog`, and `layout` commands, operating only inside `workspaces/backlog/<bookname>/`. `pipeline.md` owns Phase 2 onward: scaffold, the filter chain, write, style, translate, enrich, form, config, add, and publish, operating only inside `workspaces/pipeline/<bookname>/` and `workspaces/published/`.

### Agents

```text
.framework/agents/init/agent.md
.framework/agents/scaffold/agent.md
.framework/agents/layout/agent.md
.framework/agents/humanize/agent.md
.framework/agents/eval/agent.md
.framework/agents/review/agent.md
.framework/agents/write/agent.md
.framework/agents/enrich/agent.md
.framework/agents/filter/agent.md
.framework/agents/style/agent.md
.framework/agents/translate/agent.md
.framework/agents/publish/agent.md
.framework/agents/print/agent.md
.framework/agents/add/agent.md
.framework/agents/config/agent.md

# Form-specific agents (fixed poetic forms)
.framework/agents/poyar/agent.md
.framework/agents/amitra/agent.md
.framework/agents/limerick/agent.md
.framework/agents/haiku/agent.md
.framework/agents/lyrics/agent.md
.framework/agents/line/agent.md
.framework/agents/rhyme/agent.md
.framework/agents/rhymereview/agent.md

# Filter skills — every filter lives per form under .framework/editor/<form>/filters/
.framework/editor/poetry/filters/{workshop,research,seeds,genre,history,spatality,movement,correctness,override,quality}/SKILL.md
.framework/editor/novel/filters/{workshop,research,seeds,genre,history,spatality,movement,correctness,override,quality}/SKILL.md
```

Agents are the only valid runtime entry points for skill-backed behavior.

### Skills

```text
.framework/skills/layout-novel/SKILL.md
.framework/skills/layout-poetry/SKILL.md
.framework/skills/poetry/SKILL.md
.framework/skills/novel/SKILL.md
.framework/skills/workshop-poetry/SKILL.md
.framework/skills/workshop-novel/SKILL.md
.framework/skills/quality-poetry/SKILL.md
.framework/skills/quality-novel/SKILL.md
.framework/skills/theme-poetry/SKILL.md
.framework/skills/theme-novel/SKILL.md
.framework/skills/enrich-poetry/SKILL.md
.framework/skills/enrich-novel/SKILL.md

# Form-specific skills (fixed poetic forms)
.framework/skills/poyar/SKILL.md
.framework/skills/amitra/SKILL.md
.framework/skills/sonnet/SKILL.md
.framework/skills/limerick/SKILL.md
.framework/skills/haiku/SKILL.md
.framework/skills/lyrics/SKILL.md
```

Read skill files only from inside the responsible agent flow.

### Rules And Templates

```text
.framework/rules/
.framework/templates/moods/
.framework/editor/novel/
.framework/editor/poetry/
.framework/editor/subjects/
```

Use templates as source material; do not copy whole template trees into pipelines unless a scaffold agent explicitly requires it.

## Data And Output Path Map

### Backlog Source

Novel backlog epics live at:

```text
workspaces/backlog/<bookname>/storyline.md
```

For novels, `storyline.md` is the story source of truth. Do not invent story content beyond it.
Before scaffold, the backlog `layout`/`refresh` path stages the vocabulary seed at
`workspaces/backlog/<bookname>/bookseed.md`. Scaffold then copies both
`bookseed.md` and the selected style's `signature.md` (read from
`.framework/editor/<form>/styles/<style>/`) into the pipeline root. Scaffold never
stages anything in the backlog.

### Pipeline Working State

Book pipelines live at:

```text
workspaces/pipeline/<bookname>/
```

Common pipeline files:

```text
workspaces/pipeline/<bookname>/book.json          # the book plan (cloned from the backlog)
workspaces/pipeline/<bookname>/README.md          # scaffold-generated map of this pipeline's files and folders
workspaces/pipeline/<bookname>/signature.md       # the selected style's copied signature (when available)
workspaces/pipeline/<bookname>/bookseed.md       # the book's copied vocabulary seed; enrich appends a derived lexicon block
workspaces/pipeline/<bookname>/characters.json
workspaces/pipeline/<bookname>/progress.json
workspaces/pipeline/<bookname>/filters/
workspaces/pipeline/<bookname>/qualities/          # quality-dimension registry + folders (qualities.json)
workspaces/pipeline/<bookname>/chapters/
```

Novel pipelines use `storyline.md`, `book.json`, `characters.json`, chapter folders, moods, segments, and filters.

Poetry pipelines use `book.json` (its `chapters[]` array) as source of truth;
each chapter entry declares its `segment_count` (default 8 for new poetry plans)
and its inline `segments[]` plan (titles and summaries), authored by layout.
Scaffold clones that plan into `chapter.json` and each `segment.json`; enrichment
only layers poetic parameters on top (and fills the plan when a legacy chapter
still has an empty list). Poetry has no `mood.json` unless explicitly configured
as a hybrid.

### Segment Drafts

Intermediate segment work stays inside `workspaces/pipeline/`. A segment poem
moves through stages: `writer/` (raw draft) → `editor/` (reviewed, finalized).

```text
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/writer/
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/editor/
workspaces/pipeline/<bookname>/chapters/<chapter>/segments/<segment>/translator/
```

**Review writes only to `editor/`** (never the writer stage); **publish reads
`latest/` first and falls back to `editor/`** for per-segment chapters. Do not write unfinished drafts directly
to `workspaces/published/`.

### Chapter Draft Ownership

`chapters/<n>/chapter.md` is the live draft. The write/chapter/poet path may create or revise it under the version-before-overwrite contract. All filters and the enrich fusion agent must not read or write `chapter.md`; they operate on the chapter's `model.json` and their own `filters/<filter>/` outputs. Before a filter modifies a chapter's model, snapshot the prior `model.json` into `chapters/<chapter>/history/` with a timestamped filename. The default transformer style for the write command is `pijush` unless a `<style>` argument is supplied (for poetry; the novel default is `dialogue`).

### Filter Outputs

Filters write only inside the pipeline filter folders resolved by:

```text
workspaces/pipeline/<bookname>/filters/filters.json
```

If a registry exists, use it to resolve each filter's `agent` path and `autorun` flag. Each registry entry carries only:

```text
order
name
agent
autorun
```

If no registry exists, follow `.framework/workflows/pipeline.md` and the current pipeline layout.

### Quality Dimensions

Quality dimensions write only inside the pipeline quality folders resolved by:

```text
workspaces/pipeline/<bookname>/qualities/qualities.json
```

The quality registry is the qualities counterpart of `filters/filters.json`: it names the book's quality dimensions by form — **poetry**: `subject → genre → theme → syntax → signature`; **novel**: `genre → theme → syntax → signature` — each with `order`, `name`, and `autorun`. Scaffold creates only the registry JSON; each dimension owns its `qualities/<dimension>/` folder on first use.

### Final Output

Verified, finalized text is promoted to:

```text
workspaces/published/<bookname>/<version>/chapters/
workspaces/published/<bookname>/<version>/book.md
```

Only promote text after the required validation filters have passed.

## Audit Metadata

Every Markdown (`.md`) and JSON (`.json`) file an agent creates or edits under `workspaces/` must carry two audit fields, per `.framework/rules/audit-metadata.md`:

```text
updated_by    # the acting agent name, e.g. init, scaffold, filter:research, write, publish
updated_date  # ISO 8601 UTC timestamp, YYYY-MM-DDTHH:MM:SSZ
```

- **Markdown:** a two-bullet block directly after the H1 (or at the top when no H1; inside an existing metadata list when one is already there):
  `- **updated_by:** <agent>` and `- **updated_date:** <timestamp>`.
- **JSON:** root-level `updated_by` and `updated_date` keys; keep any legacy `updated_at` in sync.
- **Exempt:** `workspaces/pipeline/<bookname>/chapters/**` and every `_history/`, `history/`, or `version/` archive snapshot. Never stamp immutable copies.
- **Preserve:** merge the fields; never drop existing fields or backdate `created_at`/`Created`.
- **Clone rule:** when a file is copied to a new location, copy the bytes first, then stamp the copy; equality checks ignore the audit fields.

## Meter Tolerance

Every metre-based form (`poyar`, `sonnet`, `haiku`, `limerick`, `srijato`, `lyrics`, `amitra`) accepts **±10 %** drift around its line target — a 14-akshar target accepts **12–16**. The rule lives in `.framework/rules/meter-tolerance.md`.

- A line inside its band **passes**; never rewrite it merely to hit the exact number. Only an out-of-band line is repaired.
- The band relaxes **line count only**. Caesura placement (akshar 8 for poyar/sonnet), rhyme strength, distinct ends, stanza shape, and the form's ruler all still bind.
- **Python never writes verse.** The loop is *write → review → repair*: the agent authors every line and every repair, while `python tools/mcpbangla/verse.py review <file> --form <form>` measures and reports **per line, per word**. Repeat until `review` prints `=== PASS ===` and `audit` prints `=== PASS ===`.

## Validation And Promotion Rules

Language for every composed unit resolves from `book.json` → `language`, or a
chapter-level `chapter.json` override for that unit only. `override.md`,
`style.md`, `signature.md`, and `bookseed.md` never determine it — see
`.framework/rules/language-authority.md`.

Before writing to `workspaces/published/`, apply the pipeline filters in the order specified by `.framework/workflows/pipeline.md`.

For novels, the full validation chain is:

```text
research -> seeds -> correctness -> theme -> syntax -> override -> quality
```

For poetry, the full validation chain is:

```text
research -> correctness -> theme -> syntax -> override -> quality
```

`quality` is the final gate. Do not mark a chapter complete or promote it to final output until quality has passed or the workflow explicitly records an accepted human override.

`workshop` is **not** part of the pipeline validation chain. It is a backlog-only
filter that enriches `workspaces/backlog/<bookname>/book.json` before scaffold; it
never reads or writes the pipeline.

## Safety And Structure Constraints

- Never alter the repository directory structure unless the active workflow explicitly requires it.
- Never create root-level chapter folders under `workspaces/pipeline/<bookname>/`.
- Never create segment folders outside `chapters/<chapter>/segments/<segment>/`.
- Never move, rename, delete, or overwrite user-authored content without first reading it and confirming the workflow requires the change.
- Never re-scaffold an existing pipeline from scratch unless the user explicitly asks.
- Preserve existing pipeline state and resume from it.
- Maintain the configured authorial tone, signature, language, register, syntax sample, reference, and theme set.
- Prefer existing framework agents, skills, templates, and rules over new abstractions.
- **Pipeline is the operative home.** Agents and skills (including layout, write, and enrich) operate directly within `workspaces/pipeline/<bookname>/` once the pipeline is scaffolded. They use the pipeline's `book.json` and chapter models as the active state.
- Keep finished, reader-facing text in versioned folders under `workspaces/published/<bookname>/<version>/` only.
- **MCP configuration has exactly one home: `.vscode/mcp.json`.** Never create or edit MCP server definitions in `.mcp.json`, `.github/mcp.json`, `~/.copilot/mcp-config.json`, or the `chat.mcp.servers` user setting. Edit `.vscode/mcp.json`, then run `python tools/mcp_sync.py sync` to regenerate the client-specific files; `python tools/mcp_sync.py check` fails on drift. Never put a credential in any MCP config file — use `${input:...}` prompts or `.env`.
- **Environment has exactly one home: `.env` at the workspace root.** Every Python entry point must load it via `tools/env.py` (`from env import bootstrap; bootstrap()`), never with its own `load_dotenv` call and never from a `tools/.env` path. Never export secrets inline on a command line or hardcode them in a script. `tools/env.py` also forces UTF-8 on stdout/stderr, so Bengali prints correctly on Windows.

## Operating Procedure

For every `/book` request:

1. Read this `AGENTS.md` file.
2. Read the matching start-point spec — `.framework/workflows/backlog.md` for backlog creation (init/backlog/layout), `.framework/workflows/pipeline.md` for scaffold onward.
3. Parse the target book, unit/chapter/segment, signature/persona, and stage/role from the user arguments.
4. Inspect the relevant `workspaces/backlog/`, `workspaces/pipeline/`, and `workspaces/published/` paths before writing.
5. Select the responsible agent from `.framework/agents/`.
6. Let that agent invoke any required skill.
7. Write intermediate outputs only to the pipeline; never write `chapter.md` from a filter or the enrich agent. Workshop is backlog-only and never touches the pipeline.
8. Stamp every written `.md`/`.json` file with `updated_by` and `updated_date` per `.framework/rules/audit-metadata.md`, except the chapter tree and history/archive snapshots.
9. Run the required filters and validations.
10. Promote final text to `workspaces/published/` only after validation passes.
11. Report what changed, what was validated, and what remains pending.

### After structural changes to the framework

After any change that moves, renames, retires, or adds framework files (workflows,
agents, skills, rules, templates, or filters), run the read-only judge to confirm
the framework is still complete and effective:

```text
/book eval-judge --all
```

The judge delegates structural audit to `.framework/rules/self-eval.md` and applies
the routing/boundary/lifecycle checks in `.framework/workflows/eval-judge.md`. It
never mutates files.



