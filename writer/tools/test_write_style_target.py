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


def test_reset_writer_session_clears_the_cached_writer_engine(monkeypatch):
    class FakeWriter:
        def __init__(self):
            self.resets = 0

        def reset_writer_state(self):
            self.resets += 1

    writer = FakeWriter()
    monkeypatch.setitem(
        book._MODULE_CACHE, ("writer_write_engine", "write.py"), writer
    )

    book.reset_writer_session()

    assert writer.resets == 1


def test_reset_writer_session_is_a_no_op_before_the_writer_is_loaded(monkeypatch):
    monkeypatch.setattr(book, "_MODULE_CACHE", {})

    book.reset_writer_session()  # must not load or fail on a cold process


def test_cli_main_resets_writer_session_before_dispatch(monkeypatch, capsys):
    calls: list[str] = []

    monkeypatch.setattr(book, "reset_writer_session", lambda: calls.append("reset"))
    monkeypatch.setattr(book, "dispatch_workflow", lambda *a, **k: calls.append("dispatch"))
    monkeypatch.setattr(book, "validate_bookname", lambda name: name)
    monkeypatch.setattr(book.sys, "argv", ["book.py", "write", "demo", "1"])

    assert book.main() == 0
    assert calls == ["reset", "dispatch"]


def test_load_module_returns_the_same_instance_each_time(monkeypatch):
    monkeypatch.setattr(book, "_MODULE_CACHE", {})

    first = book._load_module("test_cached_engine", "env.py")
    second = book._load_module("test_cached_engine", "env.py")

    assert first is second
