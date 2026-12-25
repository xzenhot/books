# Source Versioning

Reader-facing output is always versioned. The workflow must never write finished
chapters directly under `workspaces/projects/<bookname>/published/` or an unversioned
`workspaces/projects/<bookname>/published/chapters/` folder.

For every `/book write <bookname> <n>|range|all|continue <language>` invocation:

1. Resolve the final output root as `workspaces/projects/<bookname>/published/`.
2. Inspect existing numeric child folders under that root.
3. Choose `<version>` as one greater than the highest numeric folder, or `1` if
   none exist.
4. Create `workspaces/projects/<bookname>/published/<version>/chapters/`.
5. Write all chapters selected by this invocation into that version's `chapters/`
   folder.
6. Assemble that version's consolidated book at
   `workspaces/projects/<bookname>/published/<version>/book.md`.
7. Report the version number and version folder.

Existing versions are immutable reader-facing snapshots. Do not overwrite files in
an older version unless the user explicitly names that version and asks for repair.
