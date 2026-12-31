---
name: book
description: The authoritative command registry for the /book surface. Enumerates every command in the /book lifecycle and delegates execution to the two specialized start-point workflows — backlog.md (Phase 0–1) and pipeline.md (Phase 2 onward). Read this file first to resolve which command family a request belongs to and which workflow owns its behavior.
---

# The Book Command Registry

This file is the **single command surface** for `/book`. It lists every supported command, maps each command to its owning workflow, and delegates detailed behavior to the two start-point workflows. It defines **no command behavior of its own** — it only routes.

```text
.framework/workflows/backlog.md   # Phase 0–1: backlog creation (init/backlog/layout)
.framework/workflows/pipeline.md  # Phase 2 onward: scaffold, filters, write, style, translate, publish
```

`backlog.md` is the authoritative spec for backlog creation. `pipeline.md` is the authoritative spec for everything after the backlog. This registry is the index over both.

## Workspace Root

Every book path on this surface — in this registry, in `backlog.md`, in `pipeline.md`, and in every agent and skill they delegate to — resolves from **one configured workspace root**: `application.workspaceStartPath` in `writer/config.json`, via `writer/tools/appconfig.py`. It is never the current working directory, never the repository root, and never the folder holding `book.ps1`.

The framework writes book paths in the shorthand `workspaces/projects/<bookname>/...`. Read every such path as prefixed by the configured root:

```text
workspaces/projects/<bookname>/...   ≡   <workspaceStartPath>/workspaces/projects/<bookname>/...
```

That holds for the glob forms too: `workspaces/projects/*/` means one match per book folder inside `<workspaceStartPath>/workspaces/projects/`, and a bare `workspaces/` means `<workspaceStartPath>/workspaces/`. When `workspaceStartPath` is absent or empty the root falls back to `application.dataRootPath`, so a default checkout still works and the shorthand happens to coincide with the repository's own `workspaces/projects` — but the configured value always wins. `.framework/rules/workspace-root.md` is the binding rule.

## How To Resolve A Command

For every `/book [args...]` request, follow this procedure:

1. Parse the arguments left to right, preserving user text exactly unless a workflow normalizes it.
2. Classify the first positional argument. **The verb always comes first**, immediately after `/book`:
   - `-o` / `--options` / `list` → **Options** (read-only), delegated to `pipeline.md`.
   - `-h` / `--help` → **Help** (read-only), delegated to `pipeline.md`.
   - `eval-judge` → **Eval-Judge** (read-only), delegated to `eval-judge.md`.
   - A subcommand keyword in the first argument → that verb's family below; the **next** argument is `<bookname>`.
   - Anything else → an unknown verb. Stop and show the usage surface; do not guess a book name.
3. Classify the verb (the first argument):
   - `init`, `backlog`, `layout`, `workshop` → **backlog.md**.
   - `scaffold`, `add`, `filter`, `enrich`, `eval`, `status`, `review`, `write`, `chapter`, `story`, `style`, `translate`, `publish`, `preview`, `cleanup`, `form`, `config`, `poet`/`poetry`/`poem`, `poyar`/`payar`, `amitra`, `line`/`rhyme`/`sonnet`, `lyrics`, `limerick`/`limeric`, `haiku`, or a `<filter>`/`<agentname>` → **pipeline.md**.
4. Read the delegated workflow spec and execute its matching section.
5. Stamp every `.md`/`.json` file written under `workspaces/` (that is, `<workspaceStartPath>/workspaces/`) with `updated_by` and `updated_date`, per `.framework/rules/audit-metadata.md` — except the pipeline chapter tree and history/archive snapshots.
6. Append the **Next Steps** section per `.framework/rules/next-steps.md` after **every** command (including read-only, no-op, and error stops).

## Command Families

### Backlog creation — owned by `backlog.md`

```text
/book init <bookname> [<gist>] [form] [refresh]      # gist.md only; refresh → full bootstrap
/book layout <bookname> [<count>] [form] [offline|online]  # rewrite storyline.md from gist + materials, then derive book.json
/book init <bookname> idea
/book workshop <bookname> chapter <n|range|*> update <verb>   # backlog-only; verb: summary|character|reference|update|expand
```

### Pipeline — owned by `pipeline.md`

```text
/book scaffold <bookname> <gist> count|chapter-count <number> [--form novel|poetry] [offline|online]
/book add <bookname> <chapter-count> filter <filter>
/book add <bookname> <chapter-title> <chapter-summary-seed>
/book filter <bookname> <filter> *|all|<n>
/book <agentname> <bookname> <chapter>|<n>|all|continue
/book enrich <bookname> <count>|range|*
/book review <bookname> *|all|<n> [<language>]   # default language: bengali (bn)
/book humanize <bookname> *|all|<n>
/book eval <bookname> all|*|<n>|<range>|continue
/book status <bookname>                                        # complete read-only status snapshot
/book write <bookname> <target> [<style>] [offline|online] # mode from token or factory; see pipeline.md
/book chapter <bookname> <target> [<style>] [offline|online] # alias of write
/book story <bookname> <target> [<style>] [offline|online]  # alias of write
/book style <bookname> [<style>]
/book translate <bookname> <n>|all|continue <language>
/book publish <bookname>
/book preview <bookname> [<language>]                             # draft preview (skips the quality gate)
/book cleanup <bookname> <n>|range|all|*|continue [--enrich]      # remove write/review output; optional enrich cleanup
/book form <bookname> <novel|poetry>
/book config <bookname> book|chapter <attr>=<value> ...
/book poet|poetry|poem <bookname>
/book poyar|payar <bookname> <n>|<chapter> [replace]              # dedicated couplet form (poyar agent → skills/poyar)
/book lyrics <bookname> <n>|<chapter> [<target_syllables>] [replace]   # modern song lyrics (lyrics agent → skills/lyrics)
/book limerick|limeric <bookname> <n>|<chapter> [replace]         # fixed limerick (limerick agent → skills/limerick)
/book haiku <bookname> <n>|<chapter> [replace]                    # fixed haiku (haiku agent → skills/haiku)
/book amitra <bookname> <n>|<chapter> [<scheme>] [replace]        # blank verse (amitra agent → skills/amitra)
/book line <bookname> <chapter> sonnet [replace]                  # sonnet calibration (line agent)
/book rhyme <bookname> <chapter> sonnet [<scheme>] [replace]      # sonnet composition (rhyme agent → skills/sonnet)
```

### Read-only — owned by `pipeline.md`

```text
/book -o | --options | list
/book -h | --help
/book eval-judge [--completeness] [--effectiveness] [--book <bookname>] [--all]
/book status <bookname>                                 # complete read-only status snapshot
```

## Execution Mode

`layout`, like `scaffold` and `publish`, accepts an optional trailing
`offline` or `online` token that sets the execution mode for that single
invocation:

```text
/book layout <bookname> <count> <form> offline   # display the CLI command, await "go / don't go"
/book layout <bookname> <count> <form> online    # agentic — the agent does the work directly, no Python
```

When the token is omitted, the mode resolves from the book plan's `factory`
field; when neither is present, `layout` defaults to `online`. This token must
never be treated as a chapter count, form, gist, or prose.

Pipeline commands with an execution-mode route, including `write`, also accept
an explicit `offline` or `online` token. Pass that token unchanged to the
owning workflow; it is a routing instruction, not a target, style, or book
setting. For `/book write`, `online` means the write agent and its skills do
the work directly without Python; `offline` means resolve and run the Python
CLI only after the user confirms. Both routes must treat the project
`pipeline/gist.md` as the highest story authority; the offline writer must load
it and both routes must refuse to draft when it is missing or empty. If omitted,
resolve the pipeline's `factory` as specified in
`.framework/rules/command-boundary.md`.

## Command Reference

| Command | Family | Owning workflow | What it does |
|---------|--------|-----------------|--------------|
| `init <bookname>` / `backlog <bookname>` | Backlog | `backlog.md` | Create/edit **`gist.md` only** (no `storyline.md`/`book.json`). With `refresh`, full bootstrap: `gist.md` + `storyline.md` + `book.json`, grounded in `materials/`. |
| `layout <bookname> [<count>] [<form>] [offline\|online]` | Backlog | `backlog.md` | Rewrite `storyline.md` from `gist.md` + `materials/`, then derive `book.json`. The trailing `offline\|online` token sets the execution mode for that invocation (see *Execution Mode* below). |
| `init <bookname> idea` | Backlog | `backlog.md` | Rewrite the gist with AI assistance. |
| `workshop <bookname> chapter <n\|range\|*> update <verb>` | Backlog | `backlog.md` | Enrich the backlog plan (backlog-only; never touches the pipeline). Verb: `summary`\|`character`\|`reference`\|`update`\|`expand`. |
| `scaffold <bookname> [<count>] [<form>]` | Pipeline | `pipeline.md` | Build/repair the pipeline tree from the backlog book plan. |
| `add <bookname> ... filter` | Pipeline | `pipeline.md` | Add chapters and run one filter on the new chapters. |
| `add <bookname> <chapter-title> <chapter-summary-seed>` | Pipeline | `pipeline.md` | Add one fully-detailed chapter (title + seed → full summary), create its state, and reconcile its stage. Routes through the add agent (`.framework/agents/add/agent.md`). |
| `filter <bookname> <filter> *\|all\|<n>` | Pipeline | `pipeline.md` | Run a single named filter against `*`/`all` chapters or one chapter `<n>`. |
| `<agentname> <bookname> <chapter>\|<n>\|all\|continue` | Pipeline | `pipeline.md` | Run a registered agent against selected chapters. |
| `enrich <bookname> <count>\|range\|*` | Pipeline | `pipeline.md` | Fuse active filters into one combined pass. |
| `review <bookname> [<language>]` | Pipeline | `pipeline.md` | Audit chapters against quality parameters via the review agent; also normalize language — transform any foreign-language fragments (words/phrases) into the given `<language>` (default: Bengali). The review agent rewrites such fragments in-place, then runs the final quality gate before publish. |
| `humanize <bookname>` | Pipeline | `pipeline.md` | Ensure content is in the target language only; remove non-relevant characters and replace with Bengali equivalents. |
| `eval <bookname>` | Pipeline | `pipeline.md` | Evaluate pipeline completeness before write/publish. Read-only. |
| `status <bookname>` | Pipeline | `pipeline.md` | Report a complete read-only status snapshot of the book. |
| `write <bookname>` | Pipeline | `pipeline.md` | Write finished chapters via the write agent (→ poetry/novel skill). |
| `chapter <bookname>` | Pipeline | `pipeline.md` | Alias of `write` — write chapters via the write agent. |
| `story <bookname>` | Pipeline | `pipeline.md` | Alias of `write` — write chapters via the write agent. |
| `style <bookname>` | Pipeline | `pipeline.md` | Transform writer-stage chapters through a style template. |
| `translate <bookname>` | Pipeline | `pipeline.md` | Translate latest writer-stage chapter versions. |
| `publish <bookname>` | Pipeline | `pipeline.md` | Promote segments to `workspaces/projects/<bookname>/published/<version>/` and assemble `book.md`. |
| `preview <bookname> [<language>]` | Pipeline | `pipeline.md` | Assemble `book.md` from current drafts and skip the quality gate (draft preview). |
| `cleanup <bookname> <n>\|range\|all\|*\|continue [--enrich]` | Pipeline | `pipeline.md` | Remove write/review output and history; preserve enrichment by default. `--enrich` removes enrichment too (destructive). |
| `form <bookname>` | Pipeline | `pipeline.md` | Set/change the book's form. |
| `config <bookname> book\|chapter <attr>=<value> ...` | Pipeline | `pipeline.md` | Get/set book-level and chapter-level config on the book plan (`book.json`). |
| `poet <bookname>` | Pipeline | `pipeline.md` | Produce a single finished poem (aliases: `poetry`, `poem`). |
| `poyar\|payar <bookname> <n>\|<chapter> [replace]` | Pipeline | `pipeline.md` | Compose the dedicated couplet form via the poyar agent → `.framework/skills/poyar/SKILL.md`. |
| `lyrics <bookname>` | Pipeline | `pipeline.md` | Compose a modern Bengali song lyrics via the lyrics agent → `.framework/skills/lyrics/SKILL.md`. |
| `limerick|limeric <bookname>` | Pipeline | `pipeline.md` | Compose a 5-line AABBA Bengali limerick via the limerick agent → `.framework/skills/limerick/SKILL.md`. |
| `haiku <bookname>` | Pipeline | `pipeline.md` | Compose a 5-7-5 akshar Bengali haiku via the haiku agent → `.framework/skills/haiku/SKILL.md`. |
| `amitra <bookname> <n> [<scheme>] [replace]` | Pipeline | `pipeline.md` | Compose Bengali অমিত্রাক্ষর ছন্দ (blank verse) via the amitra agent → `.framework/skills/amitra/SKILL.md`. Scheme: `blank` (no rhyme) \| `poyar` (couplets) \| `srijato` (quatrains). |
| `line <bookname> ... sonnet` | Pipeline | `pipeline.md` | Calibrate a 14-line Bengali sonnet via the line agent. |
| `rhyme <bookname> ... sonnet` | Pipeline | `pipeline.md` | Compose a rhymed Bengali sonnet via the rhyme agent → `.framework/skills/sonnet/SKILL.md`. |
| `-o` / `--options` / `list` | Read-only | `pipeline.md` | List books across backlog, pipeline, and `workspaces/projects/*/published` — that is, in `<workspaceStartPath>/workspaces/projects/`. |
| `-h` / `--help` | Read-only | `pipeline.md` | Show usage and phase overview. |
| `eval-judge` | Read-only | `eval-judge.md` | Test framework completeness (via `self-eval`) and effectiveness (routing, boundary, lifecycle). |

## Delegation Rules

- This registry never executes skill-backed work directly. Each owning workflow routes through its agents (`.framework/agents/<agent>/agent.md`), which may then read skills (`.framework/skills/<skill>/SKILL.md`).
- Backlog commands operate only inside `workspaces/projects/<bookname>/backlog/` (in `<workspaceStartPath>/workspaces/projects/<bookname>/backlog/`). Pipeline commands operate only inside `workspaces/projects/<bookname>/pipeline/` and `workspaces/projects/<bookname>/published/` under the same root.
- Do not invent alternate slash commands. Do not treat subcommand keywords as book names, chapter names, filters, or prose.
- Every command — including read-only ones — must end with the **Next Steps** section per `.framework/rules/next-steps.md`.
