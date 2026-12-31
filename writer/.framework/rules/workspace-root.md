# Workspace Root

Every book path resolves from **one configured workspace root**, never from the
current working directory, never from the folder holding `book.ps1`, and never
from the location of an engine module.

This rule is binding on all commands, in both execution modes, in every phase.

## The Single Source

`writer/config.json` → `application.workspaceStartPath` is the workspace root.
The user changes it; the engine must follow it on the next command without any
other edit.

```text
<workspaceStartPath>/workspaces/projects/<bookname>/
├── backlog/     # init, layout
├── pipeline/    # scaffold, enrich, write, review, publish source
├── published/   # version<k>
└── printer/     # print profile
```

When `workspaceStartPath` is absent or empty, the root falls back to
`application.dataRootPath` (the folder holding `book.ps1`), so a fresh clone with
no configuration still works.

### Reading The Shorthand

Across the framework — workflows, agents, skills, and rules — a book path is
written as the shorthand `workspaces/projects/<bookname>/...`. Read every such
path as if it were prefixed:

```text
workspaces/projects/<bookname>/...   ≡   <workspaceStartPath>/workspaces/projects/<bookname>/...
```

The shorthand is **never** relative to the current working directory, the
repository root, `writer/`, or the folder holding `book.ps1`. It is only a
shorter way to spell the resolved path; the prefix is always the configured
workspace root. The same applies to the globbing forms `workspaces/projects/*/`
(one match per book folder in the workspace) and `workspaces/projects/`
itself (the folder that holds the books).

When `workspaceStartPath` falls back to `dataRootPath`, the resolved path happens
to coincide with the repository's own `workspaces/projects`, which is why the
shorthand looks repo-relative in a default checkout. It is not: as soon as the
user points `workspaceStartPath` somewhere else, every shorthand resolves to that
new root.

## Who Resolves It

**`writer/tools/book.py` is the only reader of `writer/config.json`.** At command
start it resolves the roots and exports them:

| Variable | Meaning |
|---|---|
| `WRITER_WORKSPACE_ROOT` | the workspace root above |
| `WRITER_DATA_ROOT` | the folder holding `book.ps1` |
| `WRITER_SECRET_ROOT` | `application.secretRootPath` (secrets config) |

Every engine module resolves its paths through `writer/tools/appconfig.py`, which
prefers those exported values, then the configuration, then the repository
default. Because `book.py` exports before it loads or spawns anything, an
in-process engine module and a subprocess tool always agree.

Engine assets — `.framework/templates`, `.framework/editor`, `.env`, `_logs/` —
are **not** book data. They stay engine-relative under `dataRootPath/writer`.

## Creating The Workspace

`init` (and its aliases `backlog`, `layout`, plus `scaffold` and `add`) creates
`<workspaceStartPath>/workspaces/projects` when it does not exist, before writing
anything. A configured workspace that points at an empty folder therefore becomes
usable on the first `init` with no manual setup.

The book's own folder is created by `init` the same way
(`backlog/`, and `materials/` inside it). No other command creates a workspace
root: a pipeline, published, or printer command that finds no book stops and
reports the path it looked in, recommending `init`/`scaffold`.

## Prohibited

- Do not resolve a book path from `Path.cwd()`.
- Do not resolve a book path from `writer/`, `writer/tools/`, or the repository
  root while a `workspaceStartPath` is configured.
- Do not create a `workspaces/` tree beside an engine module.
- Do not read `writer/config.json` from an agent, skill, or engine module; ask
  `appconfig` (or the exported variable) instead.

## Reporting

Every command that resolves the workspace root must report it when the book is
not found there, naming the absolute path it looked in. A book that still lives
in the repository while a different workspace is configured keeps working through
`appconfig.project_dir`, which prints one notice per process.
