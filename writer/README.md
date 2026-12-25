# Writer

A multi-agent literary engine for writing **poetry** and **novels** in a configured authorial voice, grounded in a reference work and a stereotype (signature, reference, theme set, syntax sample). The whole system is driven by a single slash command:

```text
/book <verb> <bookname> ...
```

The system is split into two layers:

- **`.framework/`** — the agents (workflows, role agents, skills) that do the work.
- **`workspaces/projects/`** — the data: each book contains backlog, pipeline, published, printer, and promotion folders.

---

## Architecture

```
writer/
├── .framework/              # the engine
│   ├── workflows/           # book.md + backlog.md + pipeline.md — the /book specs
│   ├── agents/              # role agents (scaffold, research, theme, enrich, write, publish, …)
│   ├── skills/              # form-specific skills (layout-poetry, layout-novel, workshop-*, …)
│   ├── rules/               # shared rules
│   └── templates/           # stereotypes (novel/, poetry/), moods/, subjects/, preset/
├── workspaces/projects/<book>/  # one isolated project per book
│   ├── backlog/                 # gist.md, storyline.md, book.json
│   ├── pipeline/                # model.json, progress.json, filters/, chapters/
│   ├── published/               # finished, versioned output
│   ├── printer/                 # print profile and printer assets
│   └── promotion/               # promotion staging
├── AGENTS.md                # runtime steering for autonomous coding agents
├── LICENSE
└── README.md
```

---

## The `/book` Command

`/book` is the primary command surface. It is interpreted left-to-right, and its full specification lives in `.framework/workflows/pipeline.md`. The command families are:

```text
/book init <bookname> [<gist>] [form] [refresh]                    # create/update the backlog epic
/book backlog <bookname> [<gist>] [form] [refresh]                 # alias of init
/book layout <bookname> [<count>] [form]                           # derive storyline.md + book.json
/book init <bookname> idea                                         # rewrite the gist with AI assistance
/book scaffold <bookname> <gist> count|chapter-count <n> [--form]  # build the pipeline structure
/book <agentname> <bookname> <chapter>|<n>|all|continue            # run an agent on chapters
/book filter <bookname> <filter> *|all|<n>                         # run a filter on a scope
/book enrich <bookname> <count>|range|*                            # fuse active filters into one pass
/book eval <bookname> all|*|<n>|<range>|continue                   # evaluate pipeline completeness (read-only)
/book review <bookname> *|all|<n>                                  # quality gate before publish
/book humanize <bookname> *|all|<n>                                # target-language-only polish
/book write <bookname> <n>|all|continue [<style>]                  # write finished chapters
/book chapter <bookname> <n>|all|continue [<style>]                # alias of write
/book story <bookname> <n>|all|continue [<style>]                  # alias of write
/book style <bookname> [<style>]                                   # transform writer-stage chapters
/book translate <bookname> <n>|all|continue <language>             # translate writer-stage chapters
/book poet|poetry|poem <bookname>                                  # produce a single finished poem
/book lyrics <bookname> <n>|<chapter> [<target_syllables>] [replace]   # modern Bengali song lyrics
/book limerick|limeric <bookname> <n>|<chapter> [replace]          # 5-line AABBA limerick
/book haiku <bookname> <n>|<chapter> [replace]                     # 5-7-5 akshar haiku
/book line <bookname> <chapter> sonnet [replace]                   # sonnet calibration (line agent)
/book rhyme <bookname> <chapter> sonnet [<scheme>] [replace]       # sonnet composition (rhyme agent)
/book publish <bookname>                                            # promote segments to workspaces/projects/<bookname>/published
/book preview <bookname> [<language>]                              # draft preview (skips quality gate)
/book form <bookname> <formname>                                   # set/change the book's form
/book config <bookname> book|chapter <attr>=<value> ...            # get/set book config
/book add <bookname> <chapter-count> filter <filter>               # append chapters and run a filter
/book -o | --options | list                                        # list books and chapters
/book -h | --help                                                  # show usage
/book eval-judge [--completeness] [--effectiveness] [--book <n>] [--all]  # framework self-judge
```

### The lifecycle

```text
/book init <bookname> <gist>   →  backlog epic (gist.md, storyline.md)
/book layout <bookname>      →  book.json (chapter plan + filter chain)
/book scaffold <bookname>    →  workspaces/projects/<bookname>/pipeline/ (structure)
/book filter <bookname> *    →  run the filter chain (or enrich)
/book write <bookname>       →  workspaces/projects/<bookname>/published/<version>/
/book publish <bookname>     →  workspaces/projects/<bookname>/published/version<k>/
```

---

## Forms

A book is either **poetry** (verse) or **novel** (prose), declared in the pipeline's `form` field.

| Signal | Poetry | Novel |
|--------|--------|-------|
| Source of truth | `model.json` (`chapters[]` holds topics) | `storyline.md` |
| Chapter structure | flat, continuous poetic prose | flat, continuous prose |
| Segments per chapter | exactly one (`segments/1`) | many |
| Word target | 500–800 | 5,500+ |
| Stereotype templates | `.framework/editor/poetry/` | `.framework/editor/novel/` |

---

## The Filter Chain

Filters run in a fixed order inside the pipeline. The chain is declared in `book.json`'s `filter_chain` and materialized as `workspaces/projects/<bookname>/pipeline/filters/filters.json`.

**Poetry:** `workshop → research → genre → history → spatality → movement → correctness → override → quality`

**Novel:** `workshop → research → seeds → genre → history → spatality → movement → correctness → override → quality`

If a book's `filter_chain` does not match its declared `form` — for example a poetry book laid out with the novel option, which inherits the novel chain — `scaffold` reconciles it to the form's canonical ordered chain and rewrites the backlog `book.json` accordingly, rather than failing. Extra filters are preserved when the required steps are already in order.

Each filter is a skill under `.framework/editor/<form>/filters/<filter>/SKILL.md`, reached through the filter agent (`.framework/agents/filter/agent.md`). The `enrich` command fuses the active (`autorun: true`) filters into a single combined agent and runs them in one pass.

---

## Role Agents (`.framework/agents/`)

| Agent | Role |
|-------|------|
| `init` | Configure the backlog book plan (`book.json`). |
| `scaffold` | Build the pipeline structure (dispatches to layout skills). |
| `layout` | Pre/post-scaffold preparation and master-prompt seeding. |
| `filter` | Run a named filter skill (`.framework/editor/<form>/filters/<filter>/SKILL.md`). |
| `enrich` | Fuse active filters into one combined pass. |
| `write` | Write finished reader-facing chapters (→ poetry/novel skill). |
| `review` | Quality gate — audit chapters against quality parameters. |
| `humanize` | Target-language-only polish (Bengali), post-review. |
| `eval` | Read-only pipeline-completeness evaluator. |
| `style` | Transform writer-stage chapters through a style template. |
| `line` | Calibrate Bengali lines to a fixed akshar count (sonnet calibration; MCP). |
| `rhyme` | Compose rhymed Bengali sonnets (rhyme bank + akshar via MCP). |
| `lyrics` | Dispatch the modern Bengali song lyrics to `skills/lyrics`. |
| `limerick` | Dispatch the 5-line AABBA Bengali limerick to `skills/limerick`. |
| `haiku` | Dispatch the 5-7-5 akshar Bengali haiku to `skills/haiku`. |
| `translate` | Translate writer-stage chapters. |
| `publish` | Promote segments to `workspaces/projects/<bookname>/published/` and assemble the book. |
| `add` | Append one fully-detailed chapter (`add <chapter-title> <chapter-summary-seed>`). |

Filter skills (`.framework/editor/<form>/filters/`): `workshop`, `research`, `seeds`, `genre`, `history`, `spatality`, `movement`, `correctness`, `override`, `quality`.

---

## Skills (`.framework/skills/`)

Skills are invoked **only through an agent** — never directly. Form-specific skills include:

- `layout-poetry`, `layout-novel` — pipeline scaffold skeletons.
- `workshop-poetry`, `workshop-novel` — chapter-frame creation.
- `poetry`, `novel` — form-specific chapter writing.
- `quality-poetry`, `quality-novel` — quality audit per form.
- `theme-poetry`, `theme-novel` — thematic lens per form.
- `enrich-poetry`, `enrich-novel` — fused enrichment per form.
- `sonnet`, `limerick`, `haiku` — fixed-form Bengali poems (akshar-count via MCP).
- `lyrics` — modern Bengali song lyrics (syllable-count via MCP; akshar does not apply).

Reference libraries live under `.framework/editor/<form>/references/` (`narrative`, `dialogue`, `pacing`, `geography`, `history`, `indian`, `mythology`, `contemporary`, `revision`, `translation`).

---

## Stereotypes & Styles

- **Stereotypes** (`.framework/editor/<form>/`) — `signatures/`, `references/`, `themes/`, `syntax/`, `genre/`, `styles/`. Each chapter selects a signature (voice), reference (source text), theme set (philosophical lens), and syntax sample.
- **Styles** (`.framework/editor/poetry/styles/<style>/`) — transformer styles (e.g. `pijush`) applied by the `style` command.

---

## Data Layout

| Path | Role |
|------|------|
| `workspaces/projects/<book>/backlog/` | `gist.md`, `storyline.md`, `book.json` (the book plan) |
| `workspaces/projects/<book>/pipeline/` | `model.json`, `progress.json`, `filters/`, `chapters/` |
| `workspaces/projects/<book>/pipeline/chapters/<n>/` | `chapter.md` (live draft), `model.json`, `history/`, `segments/1/{writer,editor,latest,translator}/` |
| `workspaces/projects/<book>/published/<version>/` | finished, versioned reader-facing output |
| `workspaces/projects/<book>/printer/` | print profile and printer assets |
| `workspaces/projects/<book>/promotion/` | promotion staging |

---

## Environment (.env)

Every Python entry point loads **one** file: `.env` at the workspace root
(`writer/.env`). `writer/tools/env.py` resolves it relative to its own location, so a
tool behaves identically whether you run it from `writer/`, from `writer/tools/`, or
from an MCP client that launches it with an arbitrary working directory.

```text
python writer/tools/env.py            # show the file, and which keys are set
```

Rules:

- **Put every credential and setting in `.env`.** Never in an MCP config, a
  script, or a command line.
- Real environment variables win over `.env` (pass `override=True` to
  `load_env()` to flip that for a deliberate case).
- `.env` is git-ignored; copy `.env.example` to create one.
- Loading it also switches stdout/stderr to UTF-8, so Bengali prints correctly
  on a Windows code page console without setting `PYTHONIOENCODING`.
- The only exception is a **remote HTTP** MCP server, which runs outside this
  process and cannot read the file — see the `stitch` entry in
  [.vscode/mcp.json](../.vscode/mcp.json) at the repository root.

## MCP Servers

**[.vscode/mcp.json](../.vscode/mcp.json)** at the repository root **is the single
source of truth** for MCP server definitions.
VS Code reads it directly. The Copilot CLI cannot (it needs `mcpServers` in
`.mcp.json`), so those files are *generated* — never hand-edited:

```text
python writer/tools/mcp_sync.py           # what is canonical, and is anything drifted?
python writer/tools/mcp_sync.py sync      # regenerate .mcp.json + ~/.copilot/mcp-config.json
python writer/tools/mcp_sync.py check     # exit 1 on drift (CI / pre-commit)
```

To add, change, or remove a server: edit `.vscode/mcp.json`, then `sync`.
Secrets stay out of every config file — use `${input:...}` prompts (VS Code
prompts once and stores them securely) or `.env` (git-ignored) for the
server process itself.

---

## Quick Start

```text
/book init behula "Bengali mythology of Behula..."    # create the backlog epic
/book layout behula poetry                             # configure the book plan
/book scaffold behula                                  # build the pipeline
/book enrich behula                                    # fuse active filters into one pass
/book write behula                                     # write finished chapters
/book translate behula bengali                         # translate to Bengali
/book publish behula                                   # promote to workspaces/projects/<bookname>/published
```

See `AGENTS.md` for the runtime steering contract, `.framework/workflows/book.md` for the command registry, and `.framework/workflows/pipeline.md` for the full pipeline specification — including *The Write Command*, which owns the four-task compose sequence (enrich → draft → transform → compose).

