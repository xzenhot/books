---
name: status
description: Read-only book status reporter. Assembles one complete snapshot of a pipeline — book identity, filter chain, per-chapter write/validate/publish readiness, segment coverage, and published versions — from on-disk state only.
---

# Status — Report Complete Book Status

## Audit Metadata

This skill is strictly read-only: it never creates or edits a file, so it never
stamps `updated_by`/`updated_date` per `.framework/rules/audit-metadata.md`. If it
detects a missing or stale audit field on a non-exempt workspace `.md`/`.json`, it
may note it as a finding but never repairs it.

## Purpose

For `/book status <bookname>`, report a complete, human-readable status of the
book. This is a **snapshot**, not an evaluation gate and not a mutation: it reads
on-disk state and reports it as-is, never running filters, writes, reviews, or
publication.

## Inputs

Read (falling back to legacy names where noted):

- `workspaces/projects/<bookname>/pipeline/book.json` (fall back to `model.json`) — book
  identity: `book_long_title`, `form`, `language`, `style`, `factory`,
  `chapter_count`, `filter_chain`, `chapters[]`.
- `workspaces/projects/<bookname>/pipeline/progress.json` — per-chapter `written`,
  `validated`, `published`, `published_version`, `published_at`.
- `workspaces/projects/<bookname>/pipeline/filters/filters.json` — filter registry
  (`order`, `name`, `autorun`).
- For each chapter `chapters/<n>/`:
  - `chapter.json` (fall back to `model.json`) — `chapter_title`, `state`,
    `draft.sha256`, `quality_review`.
  - `chapter.md` — the live draft bytes (hash them for write/validate truth).
  - `segments/<m>/` — segment stage presence for poetry chapters.

## What To Report

1. **Book identity** — title, form, language, style, factory, chapter count,
   and current `published_version` / `published_at`.
2. **Filter chain** — the ordered filter names with their `autorun` on/off state.
3. **Per-chapter table** — one row per chapter with:
   - `chapter_title`, `state`;
   - `written` (draft exists and its hash matches `draft.sha256`);
   - `validated` (quality review passed and its hash is current — for a
     segmented chapter, against the publish-stage bytes and complete coverage);
   - `published` (from `progress.json`);
   - segment coverage (`staged/planned`) for segmented chapters.
4. **Totals** — written / validated / published counts.
5. **Published versions** — the version folders under
   `workspaces/projects/<bookname>/published/`, with a marker for a missing `book.md`.

## Rules

- Read-only. Never write to any pipeline, `workspaces/projects/<bookname>/published/`, or config file.
- Never run filters, write, style, translate, review, or publish.
- Derive every field from actual on-disk state; never report a cached or
  remembered value.
- A stale quality hash is reported as not-validated, not silently passed.
- Report per-chapter, never only a single global boolean.

## Output

Return the header block, the filter chain, the per-chapter table, the totals, and
the published-versions list.
