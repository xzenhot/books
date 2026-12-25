# books

A monorepo for generating complete Bengali **books** — poetry collections and novels — with a
multi-agent literary engine. Books are planned, scaffolded, enriched, written, reviewed,
translated and published from a single command surface:

```text
/book <verb> <bookname> [args...]
```

The repository separates **the engine** (`writer/`) from **the data it works on**
(`workspaces/`), and keeps exported snapshots of finished books in `storage/`.

---

## Repository layout

| Path | Role |
|------|------|
| [book.ps1](book.ps1) | PowerShell entry point at the repository root — routes the `/book` command shape to [writer/tools/](writer/tools/). |
| [rewrite.ps1](rewrite.ps1) | Earlier, superseded variant of the wrapper, kept for reference. Use `book.ps1`. |
| [.github/prompts/](.github/prompts/) | VS Code prompt files for `/book`, `backlog` and `pipeline` — the agent-facing entry points that route to the writer specs. |
| [writer/](writer/) | The engine: agent framework, Python tools, MCP servers. See [writer/README.md](writer/README.md). |
| [writer/.framework/](writer/.framework/) | The engine proper — workflows, agents, skills, rules, editor context, templates. |
| [writer/tools/](writer/tools/) | Python tooling: the `book.py` CLI, enrich/write/publish engines, MCP servers, search layer. |
| [workspaces/](workspaces/) | Live data: `projects/` (one folder per book), `discovery/` (raw source material). |
| [storage/](storage/) | Exported snapshots of finished books, keyed by book name (`book.md`, `manifest.json`, `chapters/`). |
| [dotnet/BookBinder/](dotnet/BookBinder/) | .NET desktop tooling — `LocalBookBinder` (runs `book.ps1`), `WriterWorker` (parsers), `XZen.AI.Client`. |
| [.pkbook/](.pkbook/) | Legacy .NET BookWriter run state (`.pkbook/workspaces/<book>/`). |

---

## The two layers

The system separates **what does the work** from **the data it works on**:

- **`writer/.framework/`** — workflows (`backlog.md`, `pipeline.md`, `book.md`, `eval-judge.md`),
  25 role agents, 19 skills, 12 shared rules, and the editor context
  (`editor/<form>/{signatures,references,themes,syntax,styles,filters}`).
- **`workspaces/projects/<book>/`** — one isolated project per book, holding its `backlog/`,
  `pipeline/`, `published/`, `printer/` and `promotion/` stages.

An agent host (Claude Code, GitHub Copilot CLI, VS Code, Codex, Kiro) resolves `/book` through
[writer/.framework/workflows/book.md](writer/.framework/workflows/book.md) — the command registry —
reached from the prompts in [.github/prompts/](.github/prompts/). It delegates to the two
start-point specs: `backlog.md` for Phase 0–1 and `pipeline.md` for everything after.

---

## Lifecycle

```text
/book init <book> [gist] [form]  →  backlog epic      (backlog/gist.md, storyline.md)
/book layout <book> [count]      →  book plan         (backlog/book.json: chapters + filter_chain)
/book scaffold <book>            →  pipeline tree     (pipeline/book.json, progress.json)
/book enrich <book>              →  fuse active filters into one guidance pass
/book write <book>               →  finished chapters (enrich → draft → transform → compose)
/book review <book>              →  quality gate
/book humanize <book>            →  target-language polish
/book translate <book> <lang>    →  translator stage
/book publish <book>             →  published/version<N>/
```

`write` (aliases `chapter`, `story`) owns the whole composition path; there is no separate
transform or compose command. Fixed forms are produced by dedicated commands: `poet`, `poyar`,
`amitra`, `lyrics`, `limerick`, `haiku`, `line`/`rhyme` (sonnet).

### Forms

A book is either **poetry** or **novel**, declared in its plan's `form` field.

| Signal | Poetry | Novel |
|--------|--------|-------|
| Source of truth | `book.json` `chapters[]` (topics) | `storyline.md` |
| Segments per chapter | one or more (`segments/<m>`) | many |
| Word target | short verse pieces (~500–800 words, split across segments) | long prose chapters (4,500–5,500 words) |
| Context root | `writer/.framework/editor/poetry/` | `writer/.framework/editor/novel/` |

### Filter chain

Filters run in a fixed order inside the pipeline; the chain is declared in `book.json`'s
`filter_chain` and materialized as `pipeline/filters/filters.json`.

- **Poetry:** `workshop → research → genre → history → spatality → movement → correctness → override → quality`
- **Novel:** `workshop → research → seeds → genre → history → spatality → movement → correctness → override → quality`

If a book's chain does not match its form, `scaffold` reconciles it to the form's canonical chain
and rewrites the backlog `book.json` instead of failing. `enrich` fuses the active
(`autorun: true`) filters into one combined pass.

### Voice and grounding

Every chapter selects a **signature** (authorial voice), a **reference** (source text), a **theme
set**, and a **syntax sample** from `writer/.framework/editor/<form>/`. Poetry ships 39 signature
folders (Rabindranath, Jibanananda, Nazrul, Shakti, Sukanta, Rilke, Gibran, Hafez, Whitman, …);
novels ship 22 (Bankim, Bibhutibhushan, Sarat, Manik, Tarashankar, Mahasweta, Dostoevsky, Tolstoy,
Kafka, Marquez, Woolf, …). Transformer **styles** live under `editor/poetry/styles/` (`pijush`,
`pijushbangali`, `poyar`, `srijato`, `desh`, `mughal`, `amitra`).

---

## Workspace data model

```text
workspaces/
├── projects/<book>/             one isolated project per book
│   ├── backlog/                 gist.md · storyline.md · book.json · progress.json · override.md
│   ├── pipeline/                book.json · progress.json · filters/ · qualities/ · style.md · chapters/
│   │   └── chapters/<n>/        chapter.md · chapter.json · context.md · history/ · segments/<m>/
│   ├── published/<version>/     book.md · manifest.json · chapters/<n>/
│   ├── printer/                 print profile and printer assets
│   └── promotion/               promotion staging
└── discovery/<book>/            raw source material fed to research/workshop
```

`manifest.json` records each published chapter's SHA-256 and the publish timestamp. Published
versions are immutable: the next publish writes `version<N+1>` where `N` is the highest existing
number.

---

## Entry points

| Entry point | Purpose |
|-------------|---------|
| `/book …` | The agent command surface (spec: [writer/.framework/workflows/book.md](writer/.framework/workflows/book.md); VS Code prompts in [.github/prompts/](.github/prompts/)). |
| `.\book.ps1 <verb> <bookname> [args...]` | PowerShell wrapper at the repository root — routes the same command shape to the Python tools; defines no behavior of its own. |
| `python writer/tools/book.py <verb> <bookname>` | Unified CLI: `init`, `backlog`, `layout`, `build`, `scaffold`, `enrich`, `filter`, `write` (`chapter`, `story`), `review`, `humanize`, `style`, `translate`, `publish`, `preview`, `print`, `cleanup`, `status`, `form`, `config`, `add`, `poet`, `poyar`, `amitra`, `lyrics`, `limerick`, `haiku`, `line`, `rhyme`, `eval`. |
| `python writer/tools/verify_pipeline.py <book>` | Verifies a scaffolded pipeline against its backlog plan; exits non-zero on contract errors. |
| `python writer/tools/status.py <book>` | Read-only status snapshot for one book. |

### Execution modes

Each book plan carries a `factory` switch that overrides every other instruction:

- `online` (default) — the work is done **agentically by the agents/skills**; no Python is invoked.
- `offline` — the agent resolves the exact command from
  [writer/.framework/offline_registry.md](writer/.framework/offline_registry.md), displays it, and waits for
  the user's confirmation before running it.

---

## Setup

Requires Python 3.10+ (developed against 3.12). The `/book` engine itself uses only the standard
library; the optional packages in [writer/requirements.txt](writer/requirements.txt) cover the
search layer, the FastAPI publish service, the MCP servers and the `.env` loader:

```powershell
cd writer
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
Copy-Item .env.example .env      # then fill in provider keys
```

`.env` is the single credential location (git-ignored at `writer/.env`); every Python entry point
loads it through [writer/tools/env.py](writer/tools/env.py), and real environment variables win over
the file. `python writer/tools/env.py` shows what was resolved.

### MCP servers

[.vscode/mcp.json](.vscode/mcp.json) at the repository root is the single source of truth. VS Code
reads it directly; CLI clients need generated files instead, so never hand-edit those:

```powershell
python writer/tools/mcp_sync.py          # report canonical source, targets, and drift
python writer/tools/mcp_sync.py sync     # regenerate .mcp.json + ~/.copilot/mcp-config.json
python writer/tools/mcp_sync.py check    # exit 1 on drift (for CI or a pre-commit hook)
```

Configured servers: `novelist-search` (SearXNG/Brave/Tavily adapter), `novelist-book` (book HTTP
API client), `novelist-facebook` (Pages publishing), `stitch` (remote HTTP), plus the host's
built-in GitHub server.

---

## Native components

Part of the toolchain is .NET, shipped prebuilt:

- **[writer/tools/mcp/](writer/tools/mcp/)** — a prebuilt .NET deployment (`Book.Backend.exe`) for
  Bengali word processing: akshar (consonant) and syllable counting, rhythmic measurement, and
  OpenXML/MagNET/Lipika document output. Its tools are reached over MCP — over HTTP
  (`POST /mcp/call/{tool}`) by `mcphttpclient.py`, or over stdio through a `kobi.exe` server
  configured in `writer/config.json` (git-ignored; the executable must be supplied locally).
  Every metrical decision in the fixed-form tools (`sonnet_utils.py`, `verse.py`,
  `_sonnet_measure.py`) goes through it.
- **[dotnet/BookBinder/](dotnet/BookBinder/)** — the desktop binder. `LocalBookBinder` locates and
  runs `book.ps1` for a book folder (`WriterCommandRunner` / `WriterCommandJob`), so the GUI never
  reimplements a workflow step; `WriterWorker` holds the backlog/pipeline/published parsers. The
  workspace it opens on startup is the `application.workspaceStartPath` of `writer/config.json`, and
  opening another folder writes that node back, so the configuration stays the single record of
  where the workspace starts.
- **[.pkbook/](.pkbook/)** — state written by the legacy .NET `BookWriter` engine
  (`.pkbook/workspaces/<book>/`), retained for reference. The current engine keeps its state under
  `workspaces/projects/` instead.

---

## Example: `behula`

The flagship book is an 81-poem Bengali collection (`form: poetry`, `language: বাংলা`, eight
segments per chapter, `word_target: 500` per chapter) built through the full chain. Its live output
is [workspaces/projects/behula/published/](workspaces/projects/behula/published/) (`version1`,
`version2`, each with an assembled `book.md`, `manifest.json` and 81 chapters), and the exported
snapshot — `book.md`, `manifest.json`, all 81 chapters — is [storage/Behula/](storage/Behula/).

---

## License

MIT — see [writer/LICENSE](writer/LICENSE). Copyright (c) 2026 Pijush Biswas.