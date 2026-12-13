#!/usr/bin/env python3
"""Canonical project paths for the writer engine."""

from pathlib import Path


def project_dir(root: Path, bookname: str) -> Path:
    canonical = root / "workspaces" / "projects" / bookname
    legacy = root / "projects" / bookname
    if canonical.exists() or not legacy.exists():
        return canonical
    return legacy


def backlog_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "backlog"


def pipeline_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "pipeline"


def published_dir(root: Path, bookname: str) -> Path:
    return project_dir(root, bookname) / "published"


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
