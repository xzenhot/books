#!/usr/bin/env python3
"""Canonical project paths for the writer engine.

The engine lives under ``writer/`` (``.framework``, ``tools``, ``.env``), while
the live book data (``workspaces/``) moved to the repository root, one level
above ``writer/``. ``BOOKS_ROOT`` is that repository root; ``WRITER_ROOT`` is
the engine root (the parent of ``writer/tools/``).
"""

from pathlib import Path

# writer/tools/project_paths.py -> tools -> writer -> books (the repository root).
WRITER_ROOT = Path(__file__).resolve().parent.parent
BOOKS_ROOT = WRITER_ROOT.parent


def project_dir(root: Path, bookname: str) -> Path:
    root = Path(root)
    canonical = root / "workspaces" / "projects" / bookname
    legacy = root / "projects" / bookname
    if canonical.exists():
        return canonical
    if legacy.exists():
        return legacy
    legacy_workspace_pipeline = root / "workspaces" / "pipeline" / bookname
    if legacy_workspace_pipeline.exists():
        return root / "workspaces"
    legacy_working = root / "workspaces" / "published" / bookname
    if legacy_working.exists():
        return root / "workspaces"
    return canonical


def backlog_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "backlog"


def pipeline_dir(root: Path, bookname: str) -> Path:
    project = project_dir(root, bookname)
    if project.name == "workspaces":
        return project / "pipeline" / bookname
    return project / "pipeline"


def published_dir(root: Path, bookname: str) -> Path:
    project = project_dir(root, bookname)
    if project.name == "workspaces":
        return project / "published" / bookname
    return project / "published"


def printer_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "printer"


def promotion_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "promotion"


def resolve_pipeline_dir(root: Path, bookname: str) -> Path:
    """Resolve pipeline paths for both project and legacy test/workspace roots."""
    if root.name.lower() == "projects":
        return pipeline_dir(root, bookname)
    if root.name.lower() == "pipeline":
        return root / bookname
    return root / bookname


def resolve_published_dir(root: Path, bookname: str) -> Path:
    """Resolve published paths for both project and legacy roots."""
    if root.name.lower() == "projects":
        return published_dir(root, bookname)
    return root / bookname
