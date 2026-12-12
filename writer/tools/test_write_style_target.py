"""Regression tests for the write command's target/style parsing.

`write <book> chapter <n> segment <m>-<k>` used to be misread: `chapter` became
the target and `segment` the style nickname, so the whole chapter was written
instead of the requested segment range.
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import book  # noqa: E402


def _args(tokens: list[str]) -> argparse.Namespace:
    slots = tokens + [None] * (4 - len(tokens))
    return argparse.Namespace(
        objective=slots[0], option=slots[1], range=slots[2], extra=tokens[3:]
    )


@pytest.mark.parametrize(
    ("tokens", "expected"),
    [
        (["chapter", "5", "segment", "5-6"], ("5.5-5.6", None)),
        (["chapter", "5", "segment", "5"], ("5.5", None)),
        (["chapter", "5", "segment", "5-6", "style", "desh"], ("5.5-5.6", "desh")),
        (["5", "segment", "3-4"], ("5.3-5.4", None)),
        (["5-6"], ("5-6", None)),
        (["5.5-5.6"], ("5.5-5.6", None)),
        (["5", "style", "desh"], ("5", "desh")),
        (["5", "desh"], ("5", "desh")),
        (["all", "pijush"], ("all", "pijush")),
        (["continue"], ("continue", None)),
    ],
)
def test_write_target_parsing(tokens, expected):
    assert book._write_style(_args(tokens)) == expected


@pytest.mark.parametrize(
    "tokens",
    [
        ["chapter", "5", "segment"],
        ["chapter", "5", "segment", "0"],
        ["chapter", "5", "segment", "6-5"],
        ["segment", "5-6"],
    ],
)
def test_invalid_segment_forms_raise(tokens):
    with pytest.raises(ValueError):
        book._write_style(_args(tokens))
