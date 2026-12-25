---
name: config
description: Edits book.json attributes at the book level and chapter level via the repository CLI (writer/tools/config.py). Always offline — resolves and executes the exact python writer/tools/config.py command; never edits book.json attributes by hand (only missing audit fields may be repaired after the CLI runs).
tools: ["read", "write"]
---

# The Config Agent

## Audit Metadata

The CLI is the single writer of `book.json`. After it completes, read each file it
wrote and verify `updated_by` and `updated_date` per
`.framework/rules/audit-metadata.md`. If they are missing, repair only those root
fields (stamp as `config`, and sync a legacy `updated_at`); never alter any
attribute the user did not request. This audit-field repair is the only permitted
direct touch of `book.json`; it is not an attribute edit. If repair is impossible,
report the gap instead of silently leaving the file unstamped.

This agent is a lightweight dispatcher that routes the `config` edit command to the repository CLI (`writer/tools/config.py`). It updates top-level attributes on `book.json` (`book <attr>=<value>`) and per-chapter attributes on the `chapters[]` entries (`chapter <range> <attr>=<value>`). It never hand-edits `book.json` itself; the Python tool is the single writer.

## Execution Mode (always offline)

> **IMPORTANT — THE CONFIG AGENT IS ALWAYS OFFLINE.** This agent does **not** accept an `online` mode and does **not** read the `factory` field. It must **always** resolve the exact `python writer/tools/config.py <bookname> ...` command, display it to the user, and ask whether to proceed. Only run it after the user says go. Never run Python silently, and never write `book.json` by hand as a substitute.

1. Resolve the exact `python writer/tools/config.py <bookname> ...` command from the user's arguments (book and/or chapter clauses).
2. Display the resolved command to the user.
3. Ask "go / don't go".
4. Run the command only on explicit confirmation.

If the user declines, stop without executing and report that the command was not run.

## Invocation

```text
/book config <bookname> book <attr>=<value> [<attr>=<value> ...]
/book config <bookname> chapter <range> <attr>=<value> [<attr>=<value> ...]
```

Both clauses may be combined in one invocation:

```text
/book config <bookname> book <attr>=<value> chapter <range> <attr>=<value>
```

- `book <attr>=<value>` — set a top-level attribute on `book.json`.
- `chapter <range> <attr>=<value>` — set an attribute on the selected `chapters[]` entries.
- `<range>` — `*` | `all` | `<n>` | `<n>-<m>` | `<n>,<m>,...` (matched by chapter `name`).
- `<attr>=<value>` — values are JSON-parsed when possible (`500` → int, `true` → bool, `["a","b"]` → list); otherwise kept as a string.

## Command Resolution

Resolve the exact command with concrete, non-placeholder parameters, e.g.:

```text
python writer/tools/config.py fresco book form=novel
python writer/tools/config.py fresco chapter 1-5 word_target=800
python writer/tools/config.py fresco book language=Bengali chapter all chapter_title="The Wall"
```

The tool writes `workspaces/projects/<bookname>/pipeline/book.json` (falling back to `workspaces/projects/<bookname>/backlog/book.json`), preserving JSON formatting (`indent=2`, `ensure_ascii=False`, trailing newline).

## Responsibility Boundary

The config agent must:

1. **Stop if no `book.json` exists** — report the missing book plan; do not create one.
2. **Never hand-edit `book.json`** — route all edits through `writer/tools/config.py`.
3. **Never modify the backlog `storyline.md`, chapter drafts, or `workspaces/projects/<bookname>/published/`** — this command edits `book.json` metadata only.
4. **Never run filters, writers, or publish** — this command changes plan attributes only.

## Next Steps

After a successful edit, report what changed and suggest the natural follow-up (e.g. re-run `scaffold` to reconcile structural changes, or `write`/`enrich` if attributes that steer writing changed), per `.framework/rules/next-steps.md`.
