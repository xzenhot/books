---
name: cleanup
description: Destructively reset selected pipeline chapters to their post-enrichment or scaffolded baseline. Removes write and review output plus history by default; --enrich removes enrichment too.
tools: ["read", "write"]
---

# The Cleanup Agent

## Invocation

```text
/book cleanup <bookname> <n>|range|all|*|continue [--enrich]
```

The positional form `enrich` is also accepted as a switch:

```text
/book cleanup <bookname> all enrich
```

## Execution Mode

Read `factory` from `workspaces/projects/<bookname>/pipeline/book.json`, falling back to
the backlog plan. This agent is a structural pipeline command.

- **online**: perform the reset directly through file operations. Do not invoke
  Python.
- **offline**: resolve and present this exact command, then wait for confirmation:

```text
python writer/tools/book.py cleanup <bookname> <target> [--enrich]
```

Never run the Python command before explicit user confirmation.

## Default Cleanup

With no switch, remove write and review output only:

- Delete `chapters/<n>/chapter.md` and `chapters/<n>/context.md`.
- Delete chapter history and every segment's `writer/`, `editor/`,
  `translator/`, `latest/`, and `version/` history/output folders.
- Remove draft and quality-review runtime fields.
- Reinitialize `chapter.json` and `segment.json` while preserving:
  - enrichment fields and filter guidance;
  - `creative_enrichment`;
  - `segment_enrichment`;
  - each chapter's plan-authored segments.
- Set enriched chapters to `enriched` and plain scaffolded chapters to
  `scaffolded`. Set enriched segments to `enriched` and un-enriched segments to
  `pending`.

This cleanup is destructive for write, review, humanize, history, and segment
draft/output content. It is not a cleanup of the backlog or published output.

## `--enrich` Cleanup

With `--enrich`, remove all write/review output and every enrichment runtime
field:

- Remove `creative_enrichment`, `enrich`, filter guidance, and
  `segment_enrichment`.
- Set `chapter.json.state` to `scaffolded`.
- Set `segment.json.state` to `pending`.
- Preserve the layout-authored plan entry and inline `segments[]`.

## Progress Reconciliation

After resetting chapters, reconcile `progress.json` for the cleaned chapters:

- `status` → `"new"`
- `written` → `false`
- `validated` → `false`
- `published` → `false`
- `published_sha256` → cleared (`null`)
- `published_version` → `0`
- `completed_date` → `null`

Chapters outside the cleanup scope keep their existing progress rows. When any
chapter is cleaned, reset the book-level `published_version` to `0` and drop
`published_at`, because a cleanup invalidates the prior publication marker.
Reconcile `progress.json` and `config.json` after the reset.

## Responsibility

- Never touch `workspaces/projects/<bookname>/backlog/`.
- Never delete or modify `workspaces/projects/<bookname>/published/`.
- Never re-scaffold from scratch.
- Never alter root `book.json`.
- Reconcile `progress.json` and `config.json` after a reset.
- Chapter and history files are exempt from audit metadata stamping.
