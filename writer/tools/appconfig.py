#!/usr/bin/env python3
"""appconfig.py — application configuration and the single workspace root.

``writer/config.json`` is the only application configuration file, and
``book.py`` is the only entry point that reads it. At command start it resolves
the roots below and exports them into the environment, so every engine module —
loaded in-process through ``book._load_module`` or spawned as a subprocess
through ``book.run_tool`` — resolves the identical folders.

Roots
-----
``application.workspaceStartPath``
    The dynamic book data root. Every book path is
    ``<workspaceStartPath>/workspaces/projects/<bookname>/...``. The user
    changes it; the engine never assumes the repository holds the books.
``application.dataRootPath``
    The folder that holds ``book.ps1`` (the repository). Used as the fallback
    data root when no workspace is configured.
``application.secretRootPath``
    The folder that holds the secrets configuration
    (``<secretRootPath>/config.json``).
``application.agentRootPath``
    Reserved for the supplementary .NET UI agent. Never a book data root.

Precedence for every root (highest first)

1. The environment variable ``book.py`` exported (or a test set explicitly)
2. ``writer/config.json``
3. The repository default (``writer/..``)
"""

from __future__ import annotations

import json
import os
from pathlib import Path

# writer/tools/appconfig.py -> writer/ -> repository
WRITER_ROOT = Path(__file__).resolve().parent.parent
REPOSITORY_ROOT = WRITER_ROOT.parent

CONFIG_NAME = "config.json"
SECRET_NAME = "config.json"

ENV_WORKSPACE = "WRITER_WORKSPACE_ROOT"
ENV_DATA = "WRITER_DATA_ROOT"
ENV_SECRET = "WRITER_SECRET_ROOT"
ENV_CONFIG = "WRITER_CONFIG"

# Verbs that may create the workspace tree on a fresh machine.
CREATING_VERBS = frozenset({"init", "backlog", "layout", "scaffold", "add"})

_notice_emitted: set[str] = set()


# ---------------------------------------------------------------------------
# Configuration file
# ---------------------------------------------------------------------------

def _env(name: str) -> str:
    return (os.environ.get(name) or "").strip()


def config_path() -> Path:
    """The application configuration file: ``writer/config.json``."""
    stated = _env(ENV_CONFIG)
    if stated:
        return Path(stated).expanduser()
    for candidate in (WRITER_ROOT / CONFIG_NAME, REPOSITORY_ROOT / CONFIG_NAME):
        if candidate.is_file():
            return candidate
    return WRITER_ROOT / CONFIG_NAME


def load() -> dict:
    """Read the configuration, returning an empty object when absent/invalid."""
    try:
        data = json.loads(config_path().read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError):
        return {}
    return data if isinstance(data, dict) else {}


def application() -> dict:
    """The ``application`` section of the configuration."""
    section = load().get("application")
    return section if isinstance(section, dict) else {}


def _stated(key: str) -> str:
    return str(application().get(key) or "").strip()


def _absolute(value: str) -> Path:
    return Path(value).expanduser().resolve()


# ---------------------------------------------------------------------------
# Roots
# ---------------------------------------------------------------------------

def data_root() -> Path:
    """The folder that holds ``book.ps1`` (the repository)."""
    stated = _env(ENV_DATA)
    if stated:
        return _absolute(stated)
    stated = _stated("dataRootPath")
    return _absolute(stated) if stated else REPOSITORY_ROOT


def workspace_root() -> Path:
    """The dynamic book data root: the folder holding ``workspaces/projects``."""
    stated = _env(ENV_WORKSPACE)
    if stated:
        return _absolute(stated)
    stated = _stated("workspaceStartPath")
    return _absolute(stated) if stated else data_root()


def secret_root() -> Path | None:
    """The folder holding the secrets configuration, when one is configured."""
    stated = _env(ENV_SECRET)
    if stated:
        return _absolute(stated)
    stated = _stated("secretRootPath")
    return _absolute(stated) if stated else None


def agent_root() -> Path | None:
    """Reserved for the supplementary .NET UI agent (never a book data root)."""
    stated = _stated("agentRootPath")
    return _absolute(stated) if stated else None


def export_environment() -> dict[str, str]:
    """Export the resolved roots so every child process resolves the same folders.

    ``book.py`` calls this once per command, before loading any engine module or
    spawning any tool, which makes it the only place the configuration is read.
    """
    roots = {ENV_WORKSPACE: workspace_root(), ENV_DATA: data_root()}
    secrets = secret_root()
    if secrets is not None:
        roots[ENV_SECRET] = secrets
    exported: dict[str, str] = {}
    for name, value in roots.items():
        exported[name] = str(value)
        os.environ[name] = str(value)
    return exported


# ---------------------------------------------------------------------------
# Book data
# ---------------------------------------------------------------------------

def projects_root() -> Path:
    """``<workspace>/workspaces/projects`` — the folder that holds the books."""
    return workspace_root() / "workspaces" / "projects"


def project_dir(bookname: str) -> Path:
    """The folder of one book.

    A book that has not been moved into the configured workspace yet keeps
    working from its repository copy, with a single notice per process, so
    changing ``workspaceStartPath`` never makes an existing book disappear.
    """
    candidate = projects_root() / bookname
    if candidate.is_dir():
        return candidate
    legacy = REPOSITORY_ROOT / "workspaces" / "projects" / bookname
    if legacy.is_dir() and legacy.parent != candidate.parent:
        if bookname not in _notice_emitted:
            _notice_emitted.add(bookname)
            print(
                f"Notice: book '{bookname}' is not in the configured workspace "
                f"({candidate.parent}); using the repository copy {legacy}."
            )
        return legacy
    return candidate


def backlog_dir(bookname: str) -> Path:
    return project_dir(bookname) / "backlog"


def pipeline_dir(bookname: str) -> Path:
    return project_dir(bookname) / "pipeline"


def published_dir(bookname: str) -> Path:
    return project_dir(bookname) / "published"


def printer_dir(bookname: str) -> Path:
    return project_dir(bookname) / "printer"


def promotion_dir(bookname: str) -> Path:
    return project_dir(bookname) / "promotion"


def ensure_workspace() -> Path:
    """Create ``<workspace>/workspaces/projects`` when it does not exist.

    Returns the projects root. Called by ``book.py`` for the verbs that create a
    book, so a freshly configured ``workspaceStartPath`` becomes usable on the
    first ``init`` without any manual folder setup.
    """
    root = projects_root()
    root.mkdir(parents=True, exist_ok=True)
    return root


# ---------------------------------------------------------------------------
# Secrets
# ---------------------------------------------------------------------------

def secret_config() -> dict:
    """``<secretRootPath>/config.json`` — the application secrets configuration."""
    root = secret_root()
    if root is None:
        return {}
    try:
        data = json.loads((root / SECRET_NAME).read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError):
        return {}
    return data if isinstance(data, dict) else {}


def genai() -> dict:
    """The ``genai`` block (credentials, pools, usecase) of the secrets file."""
    block = secret_config().get("genai")
    return block if isinstance(block, dict) else {}


if __name__ == "__main__":
    print(f"config       {config_path()}")
    print(f"data root    {data_root()}")
    print(f"workspace    {workspace_root()}")
    print(f"projects     {projects_root()}")
    secrets = secret_root()
    print(f"secrets      {secrets if secrets is not None else '(not configured)'}")
    agent = agent_root()
    print(f"agent root   {agent if agent is not None else '(not configured)'}")
