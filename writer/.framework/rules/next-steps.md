# Next Steps Rule

Every time a `/book` command completes, the runtime must report what changed and then display the most logical next steps for the user. This rule applies to all `/book` subcommands and all forms (novel, poetry).

This rule is **mandatory and unconditional**: after **every** workflow command in both `.framework/workflows/backlog.md` and `.framework/workflows/pipeline.md`, a **Next Steps** section must be appended to the response. It is not optional, and it is not skipped for read-only commands (`options`/`list`), error stops, or no-op completions.

## What to Show

After finishing the requested work, append a concise **Next Steps** section to the response that contains:

1. **What just happened** — one or two lines summarizing the state change (e.g., "Created backlog epic", "Scaffolded pipeline", "Wrote chapter 3", "Ran syntax filter").
2. **The natural next action** — the single most useful command to run next, based on the command that just completed.
3. **Optional follow-ups** — up to two additional commands that make sense at this point, ordered by usefulness.

If a command stopped early (missing prerequisite, boundary violation, no-op), still show **Next Steps** — the recommended step is the command that resolves the blocker (e.g. `init` before `scaffold`).

## Next-Step Mapping by Command

Use this table to choose the recommended follow-up command. Remember the boundary: backlog commands never touch the pipeline; pipeline commands normally do not touch the backlog, except for scaffold's explicitly authorized signature staging and filter-chain repair. Commands are listed for both workflows.

### Backlog commands (`.framework/workflows/backlog.md`)

| Completed command | State after completion | Recommended next step | Optional follow-ups |
|---|---|---|---|
| `/book init <bookname>` | Backlog epic created or reported existing; no pipeline | `/book layout <bookname> [<count>] [<form>]` | `/book scaffold <bookname> <gist> count <n>` (after init) |
| `/book init <bookname> [<gist>] [form] [refresh]` | Backlog epic + `gist.md` created/updated/rewritten; no pipeline | `/book layout <bookname> [<count>] [<form>]` | `/book scaffold <bookname> <gist> count <n>` (after init) |
| `/book init\|backlog\|layout <bookname> [<gist>] [<count>] [form] [refresh]` | Backlog book plan (`book.json`) + filter chain configured; pipeline may or may not exist | If pipeline exists: `/book filter <bookname> <filter>` or `enrich`<br>If pipeline missing: `/book scaffold <bookname> <gist> count <n>` | `/book write <bookname> all` (if pipeline exists and chapters are ready) |
| `/book init <bookname> idea` | `gist.md` rewritten with AI assistance; epic/plan untouched | `/book layout <bookname> [<count>] [<form>]` | `/book scaffold <bookname> <gist> count <n>` (after init) |

### Pipeline commands (`.framework/workflows/pipeline.md`)

| Completed command | State after completion | Recommended next step | Optional follow-ups |
|---|---|---|---|
| `/book scaffold <bookname> <gist> count\|chapter-count <n> [--form]` | Pipeline + chapter structure exist; filters not yet run | `/book enrich <bookname> *` (or `filter <filter>`) | `/book write <bookname> all` |
| `/book <agentname> <bookname> <chapter>\|<n>\|all\|continue` | One agent ran on selected chapters; no promotion | Next filter/agent in chain, or `/book enrich <bookname> *` | `/book write <bookname> all` |
| `/book enrich <bookname> <count>\|range\|*` | Active filters fused into one pass; guidance recorded in `model.json` | `/book write <bookname> <n>\|all\|continue` | `/book filter <bookname> quality` |
| `/book filter <bookname> <filter> *\|all\|<n>` | Single filter completed on the selected scope | Next filter in chain: `/book filter <bookname> <next>` | `/book enrich <bookname> *` |
| `/book write <bookname> <n>\|range\|all\|continue [<style>]` | One or more finished chapters written | If chapters remain: `/book write <bookname> continue`<br>If all complete: `/book filter <bookname> quality` | `/book publish <bookname> [<language>]` |
| `/book style <bookname> [<style>]` | New writer-stage version created under `segments/1/writer/` | `/book write <bookname> <n>\|all` (to promote) or `/book publish <bookname>` | `/book translate <bookname> <n> <language>` |
| `/book translate <bookname> <n>\|all\|continue <language>` | Translated derivative written to `segments/1/translator/` | `/book publish <bookname> <language>` | `/book write <bookname> continue` |
| `/book poet\|poetry\|poem <bookname>` | A single finished poem produced | `/book filter <bookname> quality` | `/book publish <bookname>` |
| `/book filter <bookname> quality` | Quality gate passed or recorded | `/book publish <bookname> [<language>]` | Review `workspaces/projects/<bookname>/published/chapters/` |
| `/book review <bookname> *\|all\|<n>` | Quality audit passed; all chapter models have `quality_review` and `state: "completed"` | `/book humanize <bookname> *\|all\|<n>` | Review `workspaces/projects/<bookname>/published/chapters/` |
| `/book humanize <bookname> *\|all\|<n>` | Chapter drafts humanized to target language only; all foreign characters replaced | `/book publish <bookname> [<language>]` | Review `workspaces/projects/<bookname>/published/version<k>/` |
| `/book add <bookname> <chapter-count> filter <filter>` | New chapters added; filter run on new chapters | `/book write <bookname> continue` | `/book enrich <bookname> *` |
| `/book form <bookname> <formname>` | Form changed in `model.json` | `/book scaffold <bookname>` (if structure needs rebuilding) | `/book config <bookname> book <attr>=<value>` |
| `/book config <bookname> book\|chapter <attr>=<value> ...` | Configuration inspected or updated | `/book write <bookname> all` | `/book enrich <bookname> *` |
| `/book publish <bookname> [<language>]` | Versioned output promoted to `workspaces/projects/<bookname>/published/version<k>/` | Review `workspaces/projects/<bookname>/published/version<k>/book.md` | Start a new book: `/book init <bookname>` |
| `/book -o` / `--options` / `list` | Read-only list displayed | Choose any book and run its next logical command | `/book write <bookname> continue` |
| `/book eval <bookname> all\|*\|<n>\|<range>\|continue` | Pipeline completeness evaluated (read-only) | `/book write <bookname> continue` | `/book publish <bookname>` |
| `/book status <bookname>` | Complete book status reported (read-only) | `/book write <bookname> continue` (if unwritten chapters remain) | `/book publish <bookname>` |
| `/book preview <bookname> [<language>]` | Draft version assembled, quality gate skipped | `/book review <bookname> all` | `/book publish <bookname>` |
| `/book cleanup <bookname> <n>\|range\|all\|*\|continue [--enrich]` | Write/review output and history cleared; enrichment preserved unless `--enrich` is used | `/book write <bookname> <n>\|continue` | `/book enrich <bookname> *` |
| `/book add <bookname> <chapter-title> <summary-seed>` | One fully-detailed chapter added and its stage reconciled | `/book write <bookname> continue` | `/book enrich <bookname> *` |
| `/book poyar\|payar <bookname> <n>\|<chapter> [replace]` | A couplet-form poem produced | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book amitra <bookname> <n>\|<chapter> [<scheme>] [replace]` | A blank-verse poem produced | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book lyrics <bookname> <n>\|<chapter> [replace]` | A song-lyrics piece produced | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book limerick\|limeric <bookname> <n>\|<chapter> [replace]` | A fixed-form limerick produced | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book haiku <bookname> <n>\|<chapter> [replace]` | A fixed-form haiku produced | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book line <bookname> <chapter> sonnet [replace]` | A sonnet calibrated line by line | `/book rhyme <bookname> <chapter> sonnet` | `/book publish <bookname>` |
| `/book rhyme <bookname> <chapter> sonnet [<scheme>] [replace]` | A rhymed sonnet composed | `/book review <bookname> <n>` | `/book publish <bookname>` |
| `/book workshop <bookname> chapter <n\|range\|*> update <verb>` | Backlog plan enriched (pipeline untouched) | `/book scaffold <bookname>` | `/book layout <bookname>` |
| `/book eval-judge [--all]` | Framework audit reported (read-only) | Fix the reported defects | Re-run `/book eval-judge --all` |
| `/book -h` / `--help` | Help displayed | Choose a `/book` command to run | — |

## Determining the Next Filter

When recommending a single next filter, look up the current filter chain in `workspaces/projects/<bookname>/pipeline/filters/filters.json` and suggest the filter with the next higher `order` value after the one just completed. If the completed filter was the last in the chain, recommend `write all` (or `publish` if chapters are already written) instead.

## Format

Present the section as plain Markdown:

```markdown
Next steps:
- Recommended: `/book <command> <bookname>` — short reason
- Optional: `/book <command> <bookname>` — short reason
- Optional: `/book <command> <bookname>` — short reason
```

Keep each reason to one line. Do not invent commands that do not exist in `.framework/workflows/backlog.md` or `.framework/workflows/pipeline.md`.
