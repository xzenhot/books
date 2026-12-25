# Offline Command Registry

The authoritative index of the repository's offline (Python CLI) commands. This
is the reference an agent consults in `offline` mode to resolve the **exact**
command to display to the user before asking for confirmation to run it.

All commands run from the repository root (`d:\lab\github\books`).

---

## Primary CLI — `writer/tools/book.py`

The unified entrypoint. Most structural commands route through it.

```text
python writer/tools/book.py <verb> <bookname> [options...]
```

| Verb | Purpose | Command shape |
|------|---------|---------------|
| `init` | Create backlog artifacts (gist.md, storyline.md, book.json), then layout via Ollama | `python writer/tools/book.py init <bookname> ["seed text"] [novel\|poetry]` |
| `init idea` | Rewrite the gist with AI | `python writer/tools/book.py init <bookname> idea` |
| `build` | Alias for `init` with an optional leading chapter count | `python writer/tools/book.py build <bookname> 20 novel` |
| `layout` | Regenerate book.json from storyline.md (does not touch gist/storyline) | `python writer/tools/book.py layout <bookname> [novel\|poetry]` |
| `scaffold` | Build pipeline folder structure, stage the style signature and bookseed vocabulary, write the pipeline `README.md` map, and copy them into the pipeline | `python writer/tools/book.py scaffold <bookname> [count] [novel\|poetry]` |
| `enrich` | Run enrich engine on selected chapters | `python writer/tools/book.py enrich <bookname> [all\|1\|1-5\|3.2\|3.2-3.5\|list]` |
| `write` | Run chapter writer on selected chapters; enforce the pipeline gist as story authority and stop if it is missing or empty | `python writer/tools/book.py write <bookname> [all\|1\|1-5\|3.2\|3.2-3.5\|chapter 3 segment 2-5\|list\|continue]` |
| `publish` | Promote latest-stage segments (latest/, else editor/) to workspaces/projects/<bookname>/published/ (with pipeline `latest/` mirrors) | `python writer/tools/book.py publish <bookname>` |
| `print` | Build the canonical printer setup (`printer/profile.json` + `printer/pages/`) for the selected or latest published version (requires a published book) | `python writer/tools/book.py print <bookname> [<version>\|--version <version>]` |
| `preview` | Same as publish but skips quality gate/review (publish --draft) | `python writer/tools/book.py preview <bookname>` |
| `cleanup` | Remove write/review output and history; preserve enrichment by default; optionally remove enrichment | `python writer/tools/book.py cleanup <bookname> [all\|1\|1-5\|continue] [--enrich]` |
| `status` | Report a complete read-only status of the book pipeline | `python writer/tools/book.py status <bookname>` |

Common flags: `-t/--type poetry|novel` (form override, default poetry),
`-r/--refresh` (overwrite gist.md on init), `--gist "text"` (explicit seed text),
`--layout`, `--draft`.

Every invocation is a new writer session: `book.py` clears the writer's
conversation history and cached prompt templates before dispatching, so the
system prompt is rebuilt from the current `style.md`, `override.md`, `gist.md`,
and `storyline.md` rather than carried over from an earlier command.

---

## Dedicated engine tools

Each is runnable standalone (the `book.py` dispatcher wraps several of these).

| Tool | Purpose | Command shape |
|------|---------|---------------|
| `writer/tools/scaffold.py` | Create/resume/extend a **poetry** pipeline (append-only, no overwrite); reconciles a novel-preset `filter_chain` and stages/copies the style signature and `bookseed.md` | `python writer/tools/scaffold.py scaffold <bookname>` |
| `writer/tools/enrich.py` | Enrich chapter models with variety-driven planning tags | `python writer/tools/enrich.py enrich <bookname> <n\|n.m\|n.m-n.k\|n-k\|list\|all\|*>` |
| `writer/tools/write.py` | Write chapter drafts via Ollama from flattened context | `python writer/tools/write.py write <bookname> <n\|n.m\|n.m-n.k\|n-k\|list\|all\|"*"\|continue>` |
| `writer/tools/workplan.py` | Shared plan-of-works banner for enrich/write (model, book, count, range, ETA) | imported by `enrich.py` / `write.py`; not run directly |
| `writer/tools/publish.py` | Publish validated latest-stage segments (latest/, else editor/; plus legacy chapter-root drafts), refreshing the pipeline segment `latest/` | `python writer/tools/publish.py publish <bookname>` |
| `writer/tools/config_report.py` | Regenerate the pipeline `config.json` report from book/chapter/segment models and progress (runs automatically after enrich and write) | `python writer/tools/config_report.py <bookname>` |
| `writer/tools/review.py` | Quality review engine (audits against seed quality parameters) | `python writer/tools/review.py review <bookname> [all\|*\|<n>\|<n.m>\|<n.m>-<n.k>\|<n>-<k>\|list\|continue]` |
| `writer/tools/humanize.py` | Polish chapter drafts to target language only | `python writer/tools/humanize.py humanize <bookname> [all\|*\|<n>\|<range>\|continue]` |
| `writer/tools/syntax_filter.py` | Apply the syntax filter (records syntax sample into chapter models) | `python writer/tools/syntax_filter.py syntax <bookname> [all\|1\|1-5\|continue]` |
| `writer/tools/flatten.py` | Flatten a chapter model.json into context.md | `python writer/tools/flatten.py flatten <bookname> <n>` |
| `writer/tools/add_chapters.py` | Append new chapters to a poetry book (inline NEW_CHAPTERS list) | `python writer/tools/add_chapters.py add <bookname>` |
| `writer/tools/verify_pipeline.py` | Verify scaffolded pipeline against its backlog book plan | `python writer/tools/verify_pipeline.py eval <bookname>` |
| `writer/tools/layout.py` | Scaffold a **novel** pipeline from the v1 segment template (PowerShell-free) | `python writer/tools/layout.py layout <bookname> [--chapter-count N] [--gist "premise"]` |
| `writer/tools/config.py` | Set book-level or chapter-level values on the book plan | `python writer/tools/config.py book\|chapter <bookname> [<range>] <attr>=<value> ...` |
| `writer/tools/expand.py` | Enrich the backlog plan (the `workshop` verb) | `python writer/tools/expand.py workshop <bookname> [n\|range\|list\|all\|*] [--verb summary\|character\|reference\|update\|expand]` |
| `writer/tools/pipeline_readme.py` | Render the pipeline map (`README.md`); imported by scaffold | imported by `scaffold.py`; not run directly |
| `writer/tools/argorder.py` | Normalize the verb-first command order and accept the retired order with a warning | imported by the stage tools; not run directly |

---

## Search / MCP tools

| Tool | Purpose | Command shape |
|------|---------|---------------|
| `writer/tools/search/cli.py` | Web search via a configured provider adapter | `python writer/tools/search/cli.py "query" [--backend searxng] [--max 5] [--engines wikipedia]` |
| `writer/tools/server.py` | MCP server exposing a `search` tool (SearXNG default) | `python writer/tools/server.py` |
| `writer/tools/book_server.py` | MCP server exposing the Novelist book/publish API | `python writer/tools/book_server.py` |
| `writer/tools/mcpbangla/mcpfacebook/facebook.py` | MCP server exposing Facebook Page publishing/insights/comments | `python writer/tools/mcpbangla/mcpfacebook/facebook.py` |
| `writer/tools/mcp_sync.py` | Regenerate/verify every MCP client config from `.vscode/mcp.json` (repo root) | `python writer/tools/mcp_sync.py [status\|sync\|check]` |
| `writer/tools/friends_export.py` | List friends from a Facebook data export (no API exists) | `python writer/tools/friends_export.py <export-folder-or-zip> [--format md\|json] [--search TEXT]` |

**`.vscode/mcp.json` at the repository root is the only MCP configuration in this
repository.** Never add server definitions to `.mcp.json`,
`~/.copilot/mcp-config.json`, or the `chat.mcp.servers` user setting by hand.
Edit `.vscode/mcp.json`, then run `python writer/tools/mcp_sync.py sync`; CI and
pre-commit run `python writer/tools/mcp_sync.py check`, which exits non-zero on drift.
Secrets are never stored in any of these files — use `${input:...}` prompts in
`.vscode/mcp.json` and `writer/.env` for the servers themselves.

---

## PowerShell

| Tool | Purpose | Command shape |
|------|---------|---------------|
| `writer/tools/layout.ps1` | Scaffold a **novel** pipeline (PowerShell equivalent of layout.py) | `.\writer/tools\layout.ps1 -BookName <name> [-ChapterCount N] [-Gist "premise"]` |

---

## Utility / diagnostic

| Tool | Purpose | Command shape |
|------|---------|---------------|
| `writer/tools/quality.py` | Shared library (draft identity, atomic metadata, publish eligibility) — not run directly | — |
| `writer/tools/check_publish.py` | One-off diagnostic: compare chapter.md hash vs quality_review hash | `python writer/tools/check_publish.py` |
| `writer/tools/book-test.py` | Unit tests for book.py helpers | `python -m unittest tools.book-test -v` |
