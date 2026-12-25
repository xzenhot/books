#!/usr/bin/env python3
"""argorder.py — one normalizer for the canonical verb-first command order.

Every `/book` command is written `<verb> <bookname> [args...]`. The standalone
tools under `writer/tools/` accept that order, and still accept the retired
`<bookname> <verb> [args...]` order with a deprecation warning, so existing
scripts and shell history keep working.

`writer/tools/book.py` (the unified engine) is stricter: it requires a verb, because it
has no implicit one. The per-stage tools are themselves the verb, so a bare
bookname stays valid there. A leading help flag is always passed through as
`--help`, never treated as a book name.
"""

from __future__ import annotations

import sys
from collections.abc import Sequence

HELP_TOKENS = frozenset({"-h", "--help", "help"})


def split_verb(argv: Sequence[str], verbs: frozenset[str], *, tool: str) -> tuple[str | None, list[str]]:
    """Return ``(verb, args)`` for one `writer/tools/` invocation.

    ``args`` always starts at the book name, so each tool's existing book-first
    parser keeps working.

    - Canonical ``<verb> <bookname> ...`` -> ``(verb, [<bookname>, ...])``.
    - Retired ``<bookname> <verb> ...`` -> rewritten, warned, and returned as
      ``(verb, [<bookname>, ...])``.
    - A bare ``<bookname>`` -> ``(None, argv)``; the stage tools treat their own
      name as the implicit verb, so no verb token is required.
    - A help flag is never mistaken for a book name.

    The verb is returned rather than discarded so tools whose verb changes
    behaviour (for example `publish` vs `preview`) can still act on it.
    """
    tokens = list(argv)
    if not tokens:
        return None, tokens
    # Never let a help flag be mistaken for a book name.
    if tokens[0] in HELP_TOKENS:
        return None, ["--help", *tokens[1:]]
    if tokens[0] in verbs:
        return tokens[0], tokens[1:]
    if len(tokens) > 1 and tokens[1] in verbs:
        print(
            f"DEPRECATED: '{tool} <bookname> <verb>' was replaced by "
            f"'{tool} <verb> <bookname>'. Running '{tokens[1]} {tokens[0]} ...' instead.",
            file=sys.stderr,
        )
        return tokens[1], [tokens[0], *tokens[2:]]
    return None, tokens


def normalize(argv: Sequence[str], verbs: frozenset[str], *, tool: str) -> list[str]:
    """Return *argv* with any leading verb token removed (see :func:`split_verb`)."""
    return split_verb(argv, verbs, tool=tool)[1]
