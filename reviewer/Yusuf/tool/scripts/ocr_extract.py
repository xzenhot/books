#!/usr/bin/env python3
"""Multilingual OCR extractor for Bengali, Hindi, and English using Tesseract."""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import cv2
import numpy as np
from PIL import Image, ImageOps

try:
    import fitz  # PyMuPDF
except ImportError:
    fitz = None

IMAGE_EXTS = {".jpg", ".jpeg", ".png", ".webp", ".tif", ".tiff", ".bmp"}
DEFAULT_TESSERACT_CANDIDATES = (
    r"C:\Program Files\Tesseract-OCR\tesseract.exe",
    r"C:\Program Files (x86)\Tesseract-OCR\tesseract.exe",
)


def find_tesseract() -> str:
    found = shutil.which("tesseract")
    if found:
        return found
    for candidate in DEFAULT_TESSERACT_CANDIDATES:
        if os.path.isfile(candidate):
            return candidate
    raise FileNotFoundError(
        "Tesseract OCR executable not found on PATH or in standard Program Files locations."
    )


def list_languages(tesseract_bin: str) -> list[str]:
    proc = subprocess.run(
        [tesseract_bin, "--list-langs"],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=True,
    )
    lines = [line.strip() for line in (proc.stdout + "\n" + proc.stderr).splitlines()]
    langs: list[str] = []
    started = False
    for line in lines:
        if not line:
            continue
        if line.lower().startswith("list of available languages"):
            started = True
            continue
        if started:
            langs.append(line)
    return langs


def natural_key(path: Path) -> list[int | str]:
    parts = re.split(r"(\d+)", path.name.lower())
    return [int(p) if p.isdigit() else p for p in parts]


def pil_to_cv_gray(pil_img: Image.Image) -> np.ndarray:
    fixed = ImageOps.exif_transpose(pil_img)
    rgb = fixed.convert("RGB")
    arr = np.array(rgb)
    return cv2.cvtColor(arr, cv2.COLOR_RGB2GRAY)


def resize_if_needed(gray: np.ndarray, max_width: int) -> np.ndarray:
    if max_width <= 0:
        return gray
    h, w = gray.shape[:2]
    if w <= max_width:
        return gray
    scale = max_width / float(w)
    new_size = (max_width, max(1, int(round(h * scale))))
    return cv2.resize(gray, new_size, interpolation=cv2.INTER_AREA)


def deskew_gray(gray: np.ndarray, max_angle: float = 12.0) -> np.ndarray:
    inv = cv2.bitwise_not(gray)
    _, thresh = cv2.threshold(inv, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
    coords = np.column_stack(np.where(thresh > 0))
    if coords.shape[0] < 100:
        return gray
    angle = cv2.minAreaRect(coords)[-1]
    if angle < -45:
        angle = -(90 + angle)
    elif angle > 45:
        angle = 90 - angle
    else:
        angle = -angle
    if abs(angle) < 0.3 or abs(angle) > max_angle:
        return gray
    h, w = gray.shape[:2]
    center = (w // 2, h // 2)
    matrix = cv2.getRotationMatrix2D(center, angle, 1.0)
    return cv2.warpAffine(
        gray,
        matrix,
        (w, h),
        flags=cv2.INTER_CUBIC,
        borderMode=cv2.BORDER_REPLICATE,
    )


def preprocess_image(
    pil_img: Image.Image,
    mode: str,
    deskew: bool = False,
    max_width: int = 0,
) -> Image.Image:
    if mode == "none" and not deskew and max_width <= 0:
        return ImageOps.exif_transpose(pil_img)

    gray = pil_to_cv_gray(pil_img)
    gray = resize_if_needed(gray, max_width)
    if deskew:
        gray = deskew_gray(gray)

    if mode == "none":
        processed = gray
    elif mode == "auto":
        # Light denoise + CLAHE keeps Bengali/Devanagari matras intact.
        denoised = cv2.fastNlMeansDenoising(gray, None, h=6, templateWindowSize=7, searchWindowSize=21)
        clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8))
        processed = clahe.apply(denoised)
    elif mode == "adaptive":
        denoised = cv2.GaussianBlur(gray, (3, 3), 0)
        processed = cv2.adaptiveThreshold(
            denoised,
            255,
            cv2.ADAPTIVE_THRESH_GAUSSIAN_C,
            cv2.THRESH_BINARY,
            31,
            11,
        )
    elif mode == "otsu":
        denoised = cv2.GaussianBlur(gray, (3, 3), 0)
        _, processed = cv2.threshold(denoised, 0, 255, cv2.THRESH_BINARY | cv2.THRESH_OTSU)
    else:
        raise ValueError(f"Unsupported preprocess mode: {mode}")

    return Image.fromarray(processed)


def run_tesseract_on_image(
    tesseract_bin: str,
    pil_img: Image.Image,
    lang: str,
    psm: int,
    oem: int,
    preprocess: str,
    deskew: bool,
    max_width: int,
) -> str:
    prepared = preprocess_image(pil_img, preprocess, deskew=deskew, max_width=max_width)
    with tempfile.NamedTemporaryFile(suffix=".png", delete=False) as tmp:
        tmp_path = Path(tmp.name)
    try:
        prepared.save(tmp_path, format="PNG")
        cmd = [
            tesseract_bin,
            str(tmp_path),
            "stdout",
            "-l",
            lang,
            "--oem",
            str(oem),
            "--psm",
            str(psm),
        ]
        proc = subprocess.run(
            cmd,
            capture_output=True,
            check=False,
        )
        if proc.returncode != 0:
            err = proc.stderr.decode("utf-8", errors="replace").strip()
            raise RuntimeError(f"Tesseract failed (exit {proc.returncode}): {err}")
        text = proc.stdout.decode("utf-8", errors="replace")
        # Normalize Windows line endings and trailing whitespace per line.
        lines = [line.rstrip() for line in text.replace("\r\n", "\n").replace("\r", "\n").split("\n")]
        cleaned = "\n".join(lines).strip()
        return cleaned
    finally:
        if tmp_path.exists():
            tmp_path.unlink()


def process_image_file(path: Path, tesseract_bin: str, args: argparse.Namespace) -> list[tuple[str, str]]:
    with Image.open(path) as img:
        text = run_tesseract_on_image(
            tesseract_bin=tesseract_bin,
            pil_img=img,
            lang=args.lang,
            psm=args.psm,
            oem=args.oem,
            preprocess=args.preprocess,
            deskew=args.deskew,
            max_width=args.max_width,
        )
    return [(path.name, text)]


def process_pdf_file(path: Path, tesseract_bin: str, args: argparse.Namespace) -> list[tuple[str, str]]:
    if fitz is None:
        raise RuntimeError("PyMuPDF (fitz) is required for PDF OCR but is not installed.")
    results: list[tuple[str, str]] = []
    zoom = args.dpi / 72.0
    matrix = fitz.Matrix(zoom, zoom)
    with fitz.open(path) as doc:
        total = len(doc)
        start = max(1, args.start_page) if args.start_page else 1
        end = min(total, args.end_page) if args.end_page else total
        for page_num in range(start, end + 1):
            page = doc[page_num - 1]
            pix = page.get_pixmap(matrix=matrix, colorspace=fitz.csRGB, alpha=False)
            pil_img = Image.frombytes("RGB", [pix.width, pix.height], pix.samples)
            text = run_tesseract_on_image(
                tesseract_bin=tesseract_bin,
                pil_img=pil_img,
                lang=args.lang,
                psm=args.psm,
                oem=args.oem,
                preprocess=args.preprocess,
                deskew=args.deskew,
                max_width=args.max_width,
            )
            results.append((f"{path.name} — Page {page_num}", text))
    return results


def collect_inputs(target: Path, include_pdf: bool, recursive: bool) -> list[Path]:
    if target.is_file():
        return [target]
    if not target.is_dir():
        raise FileNotFoundError(f"Input path does not exist: {target}")
    allowed = set(IMAGE_EXTS)
    if include_pdf:
        allowed.add(".pdf")
    iterator = target.rglob("*") if recursive else target.iterdir()
    files = [p for p in iterator if p.is_file() and p.suffix.lower() in allowed]
    return sorted(files, key=natural_key)


def build_markdown(source: str, lang: str, sections: list[tuple[str, str]], errors: list[str]) -> str:
    parts = [
        "# OCR Extraction",
        "",
        f"- **Source:** `{source}`",
        f"- **Languages:** `{lang}`",
        f"- **Sections:** {len(sections)}",
    ]
    if errors:
        parts.append(f"- **Errors:** {len(errors)}")
    parts.append("")
    for title, text in sections:
        parts.extend(["---", "", f"## {title}", ""])
        parts.append(text if text else "_[No text detected]_")
        parts.append("")
    if errors:
        parts.extend(["---", "", "## Errors", ""])
        for err in errors:
            parts.append(f"- {err}")
        parts.append("")
    return "\n".join(parts)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Extract Bengali, Hindi, and English text from images/PDFs into Markdown."
    )
    parser.add_argument("input", nargs="?", help="Image file, PDF file, or directory path.")
    parser.add_argument("-o", "--output", help="Output Markdown file path (UTF-8).")
    parser.add_argument(
        "-l", "--lang", default="ben+hin+eng", help="Tesseract language codes (default: ben+hin+eng)."
    )
    parser.add_argument(
        "--preprocess",
        choices=["none", "auto", "adaptive", "otsu"],
        default="auto",
        help="Image preprocessing mode (default: auto).",
    )
    parser.add_argument("--psm", type=int, default=3, help="Tesseract page segmentation mode (default: 3).")
    parser.add_argument("--oem", type=int, default=3, help="Tesseract OCR engine mode (default: 3).")
    parser.add_argument("--dpi", type=int, default=300, help="PDF render DPI (default: 300).")
    parser.add_argument("--start-page", type=int, default=0, help="First PDF page (1-indexed).")
    parser.add_argument("--end-page", type=int, default=0, help="Last PDF page (1-indexed, inclusive).")
    parser.add_argument("--deskew", action="store_true", help="Attempt small-angle deskewing.")
    parser.add_argument("--max-width", type=int, default=0, help="Resize images wider than N px (0 = off).")
    parser.add_argument("--include-pdf", action="store_true", help="Include PDFs when input is a directory.")
    parser.add_argument("--recursive", action="store_true", help="Scan subdirectories recursively.")
    parser.add_argument("--append", action="store_true", help="Append to output file instead of overwriting.")
    parser.add_argument("--check", action="store_true", help="Check Tesseract and requested language packs.")
    return parser.parse_args()


def main() -> int:
    # Ensure UTF-8 stdout on Windows consoles.
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")

    args = parse_args()
    tesseract_bin = find_tesseract()
    available = set(list_languages(tesseract_bin))
    requested = [code.strip() for code in args.lang.split("+") if code.strip()]
    missing = [code for code in requested if code not in available]

    if args.check:
        print(f"Tesseract: {tesseract_bin}")
        print(f"PyMuPDF (PDF support): {'available' if fitz is not None else 'missing'}")
        print(f"Requested languages: {', '.join(requested)}")
        if missing:
            print(f"Missing languages: {', '.join(missing)}", file=sys.stderr)
            return 1
        print("Status: OK — all requested languages are installed.")
        return 0

    if not args.input:
        print("Error: input path is required unless --check is passed.", file=sys.stderr)
        return 2

    if missing:
        print(
            f"Error: missing Tesseract language pack(s): {', '.join(missing)}",
            file=sys.stderr,
        )
        return 1

    target = Path(args.input)
    files = collect_inputs(target, include_pdf=args.include_pdf, recursive=args.recursive)
    if not files:
        print(f"No supported input files found in: {target}", file=sys.stderr)
        return 1

    sections: list[tuple[str, str]] = []
    errors: list[str] = []

    for idx, path in enumerate(files, start=1):
        suffix = path.suffix.lower()
        print(f"[{idx}/{len(files)}] OCR: {path.name}", file=sys.stderr)
        try:
            if suffix == ".pdf":
                sections.extend(process_pdf_file(path, tesseract_bin, args))
            elif suffix in IMAGE_EXTS:
                sections.extend(process_image_file(path, tesseract_bin, args))
            else:
                errors.append(f"{path.name}: unsupported file extension '{suffix}'")
        except Exception as exc:
            errors.append(f"{path.name}: {exc}")

    markdown = build_markdown(str(target), args.lang, sections, errors)

    if args.output:
        out_path = Path(args.output)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        mode = "a" if args.append and out_path.exists() else "w"
        with out_path.open(mode, encoding="utf-8", newline="\n") as fh:
            if mode == "a":
                fh.write("\n")
            fh.write(markdown)
        print(f"Saved {len(sections)} section(s) to {out_path} ({len(errors)} error(s)).", file=sys.stderr)
    else:
        print(markdown)

    return 1 if errors and not sections else 0


if __name__ == "__main__":
    raise SystemExit(main())
