# Command Boundary Rule

The `/book` workflow is strictly divided into **backlog commands** and **pipeline commands**. This boundary must never be crossed.

## Factory (Execution Mode)

Every command must first read the book plan's `factory` attribute, which is the
**single authoritative execution-mode switch** and overrides every other
instruction in this repository (including anything in `workspaces/start.md`,
the workflows, the agents, and the skills).

Resolve it from the correct `book.json` for the command's phase:

- **Backlog commands** read `workspaces/projects/<bookname>/backlog/book.json`.
- **Pipeline commands** read `workspaces/projects/<bookname>/pipeline/book.json`.

**Search order (pipeline commands).** When resolving `factory` for a pipeline
command, search in this order and stop at the first `book.json` that exists:

1. `workspaces/projects/<bookname>/pipeline/book.json` — the pipeline book plan.
2. `workspaces/projects/<bookname>/backlog/book.json` — fall back to the backlog book plan when the pipeline copy is not yet available (e.g. before scaffold).

Read `factory` from whichever `book.json` is found first. If neither exists,
treat `factory` as `"online"` and report that no book plan was found.

The `factory` value governs how every workflow, agent, and skill must run:

| `factory` | Meaning |
|---|---|
| `"offline"` | **Display the resolved repository Python CLI command (`./writer/tools/*.py`) and ask the user whether to proceed — do not execute it.** The agent resolves the exact command with the correct parameters, presents it to the user, and waits for the user's go-ahead before running anything. |
| `"online"` | **Do not use Python at all.** No `python ./writer/tools/*.py`, no `run_in_terminal` Python invocation, no Python helper scripts — for any workflow, agent, or skill. Perform every step agentically (direct file reads/writes by the agents/skills themselves). |

### Offline Mode — Display And Confirm

In `offline` mode, the agent does **not** run Python on its own authority. It must:

1. **Resolve the command from `.framework/offline_registry.md`.** Do not re-read
   or re-scan the `writer/tools/` folder to discover commands — consult
   `.framework/offline_registry.md`, the authoritative index of every offline
   command, and pick the matching entry with the correct, concrete parameters
   (book name, verb, count, form, scope, style, language, etc.) — no
   placeholders left unresolved.
2. Present that single command to the user in the response, clearly formatted as the command that will be run.
3. Ask the user to confirm — a plain "go / don't go" — before executing anything.
4. Do **not** run `python`, `run_in_terminal`, or any helper script until the user explicitly confirms.

The user may decline; if they do, the agent stops without executing and reports that the command was not run. The agent must never assume consent and never execute an offline command silently.

- If `factory` is `"online"`, every workflow, agent, and skill must carry out its
  work through direct reasoning and file operations, never by shelling out to
  Python. The existing `> **Delegate to the repository CLI.**` notes are
  **suspended** in online mode.
- If `factory` is absent, treat it as `"online"` (the default).
- Read the `factory` value before executing anything, and never cache it across
  commands — re-read the authoritative `book.json` for the phase on every run.

### Agent-Specific Defaults

The `factory` field is the standing mode for the book. When it is absent (or
before the book plan exists), each agent falls back to its own default:

| Agent / command | Default when `factory` is absent |
|---|---|
| `scaffold` | **Ask the user** to choose `offline` or `online` (do not default silently) |
| `publish` | **Ask the user** to choose `offline` or `online` (do not default silently) |
| All other agents, workflows, and skills | `online` (agentic — no Python) |

A resolved `factory` field always overrides these per-agent defaults. When
`scaffold` or `publish` finds neither an explicit `offline`/`online` argument
nor a `factory` field, it must ask the user to choose before proceeding — it
does not assume a default.

### Per-Invocation Mode Override

Any agent, workflow, or skill may still be invoked with an explicit
**`offline`** or **`online`** parameter, regardless of the book's resolved
`factory` mode. This is a scoped, per-invocation override:

- Only the **execution of that single invocation** runs in the overridden mode.
  `offline` → resolve the exact Python CLI command, display it, and ask the
  user to confirm before running it. `online` → agentic, no Python.
- The override must **not change any configuration** — it must not write or
  persist the `factory` value back to any `book.json`, and must not alter
  `workspaces/start.md` or any other config file.
- Structural commands such as `scaffold` and `publish` may be run with an
  explicit `offline` override even when the book's standing mode is `online`
  (and vice versa).
- After the invocation completes, the book's `factory` remains unchanged; the
  override is not sticky.

## User Configurations

Before applying this rule, read `workspaces/start.md` — the user-maintained default configuration. It is the single source of truth for user-specific default values (form, chapter count, style, word targets, presets, filter chains, search provider, and any other user overrides). If `workspaces/start.md` declares a value that differs from a default here or elsewhere, the user configuration wins. If no user-specific value is declared, fall back to the framework defaults.

## Backlog commands (1–3)

These commands operate only inside the backlog folder:

```text
workspaces/projects/<bookname>/backlog/
```

They are allowed to create, read, or modify only the backlog files:

- `storyline.md`
- `book.json`
- `gist.md`
- `bookseed.md` (staged by `layout`/`refresh`)
- `override.md`

`bookseed.md` is a layout-staged backlog artifact; `signature.md` is copied by
scaffold straight from the framework style folder. Neither is a backlog-command
output. The scaffold exception below governs scaffold's pipeline copies.

The backlog commands are:

| # | Command | Responsibility |
|---|---|---|
| 1 | `/book init <bookname> [<gist>] [form] [refresh]` | Create or edit `gist.md` (with `refresh`: full bootstrap) |
| 2 | `/book layout <bookname> [<count>] [<form>]` | Rewrite `storyline.md`, then derive `book.json` |
| 3 | `/book init <bookname> idea` | Rewrite the gist with AI assistance |
| 4 | `/book workshop <bookname> chapter <n|range|*> update <verb>` | Enrich the backlog plan only |

### Invariants

- A backlog command must **never** create, read, or modify any file under `workspaces/projects/<bookname>/pipeline/`.
- A backlog command must **never** create, read, or modify any file under `workspaces/projects/<bookname>/published/`.
- If a pipeline already exists, backlog commands must leave it untouched.
- If `init` produces a filter chain, it must write the result to `workspaces/projects/<bookname>/backlog/book.json` (the `filter_chain` field), not to `workspaces/projects/<bookname>/pipeline/filters/filters.json`.

## Pipeline commands (4–10)

These commands operate only on the pipeline and the final output folder:

```text
workspaces/projects/<bookname>/pipeline/
workspaces/projects/<bookname>/published/
```

The pipeline commands are:

| # | Command | Responsibility |
|---|---|---|
| 5 | `/book scaffold <bookname> count|chapter-count <n> [--form novel|poetry]` | Build pipeline structure only |
| 6 | `/book <agentname> <bookname> <chapter>|<n>|all|continue` | Run a registered agent on pipeline chapters |
| 7 | `/book filter <bookname> <filter> *\|all\|<n>` | Run one filter on all chapters or one chapter |
| 8 | `/book form <bookname> <novel|poetry>` | Change pipeline form |
| 9 | `/book config <bookname> book|chapter <attr>=<value> ...` | Inspect or modify pipeline configuration |
| 10 | `/book add <bookname> <chapter-count> filter <filter>|*|all` | Add chapters and run filters on them |
| 11 | `/book write <bookname> <n>|all|continue` | Write finished reader-facing chapters |
| 12 | `/book enrich <bookname> <count>|range|*` | Fuse active filters into one pass |
| 13 | `/book style <bookname> [<style>]` | Transform writer-stage chapters |
| 14 | `/book translate <bookname> <n>|all|continue <language>` | Translate writer-stage chapters |
| 15 | `/book review <bookname> *|all|<n>` | Quality gate; clean and promote to the editor stage |
| 16 | `/book humanize <bookname> *|all|<n>` | Target-language-only polish |
| 17 | `/book eval <bookname> all|*|<n>|<range>|continue` | Evaluate pipeline completeness (read-only) |
| 17a | `/book status <bookname>` | Report a complete read-only status snapshot of the book |
| 18 | `/book publish <bookname> [<language>]` | Promote to `workspaces/projects/<bookname>/published/` |
| 19 | `/book preview <bookname> [<language>]` | Draft preview (skips the quality gate) |
| 20 | `/book cleanup <bookname> <n>|range|all|*|continue [--enrich]` | Remove write/review output and history; preserve enrichment unless `--enrich` is supplied |

### Invariants

- A pipeline command must **never** create, modify, or delete `workspaces/projects/<bookname>/backlog/storyline.md` or `workspaces/projects/<bookname>/backlog/book.json`, except scaffold may repair the book plan's filter chain to the resolved form's canonical order as specified by `.framework/agents/scaffold/agent.md`.
- Scaffold may repair `book.json`'s filter chain to the resolved form's canonical order as specified by `.framework/agents/scaffold/agent.md`. It never stages files in the backlog: `signature.md` is read directly from `.framework/editor/<form>/styles/<style>/`, and `bookseed.md` is staged by the backlog `layout`/`refresh` path. No pipeline command may otherwise write to the backlog.
- Pipeline commands may otherwise read the backlog as read-only input (for example, scaffold reads `storyline.md` and `book.json`).
- If the required pipeline does not exist, a pipeline command must stop and tell the user to run `scaffold` first.

## Sequence rules

1. `init` must complete before `scaffold`.
2. `scaffold` must complete before any agent, filter, form change, chapter command, or add command.
3. `filter all` or equivalent upstream filters should complete before `chapter` commands.
4. `write all` or `write continue` should complete before final promotion to `workspaces/projects/<bookname>/published/book.md`.

## Error messages

If a command violates a boundary, respond with the exact form:

```text
Backlog command `<command>` must not touch the pipeline. Stop.
```

or

```text
Pipeline command `<command>` must not modify the backlog outside the scaffold exceptions above. Stop.
```

If a required prior phase is missing:

```text
<phase> required first. Run: /book <required-command> <bookname>
```

where `<phase>` is one of `init`, `scaffold`, `filters`.
