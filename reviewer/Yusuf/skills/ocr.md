---
name: multilingual-ocr
description: >-
  Extracts text from images, photo folders, and scanned PDFs in Bengali (বাংলা),
  Hindi (हिन्दी), and English using direct visual reading and/or local
  Tesseract OCR (ben+hin+eng), saving clean UTF-8 Markdown output. Use when the
  user asks to OCR, read, transcribe, or extract text from images or scanned
  documents containing Bengali, Hindi, or English text.
---

# Multilingual OCR (Bengali, Hindi & English)

Extract accurate UTF-8 text from images (`.jpg`, `.jpeg`, `.png`, `.webp`,
`.tif`, `.tiff`, `.bmp`), folders of images, or scanned `.pdf` files containing
**Bengali (`ben`)**, **Hindi (`hin`)**, and **English (`eng`)** text.

## Choose the Right Mode

| Scenario | Recommended Method |
| :--- | :--- |
| Small batch (1–15 images), handwriting, stylized fonts, dense tables, or noisy camera photos | **Mode A: Direct Vision Reading** (`read_file`) |
| Large batch (15+ images) or multi-page scanned PDFs where speed matters | **Mode B: Local Tesseract Script** (`ocr_extract.py`) |
| High-accuracy batch digitization of printed books/documents | **Mode C: Hybrid** (Tesseract draft + Vision verification) |

---

## Mode A: Direct Vision Reading (Highest Accuracy)

1. Read each image with `read_file` using high resolution:
   - Images: `ImageOptions: { MediaResolution: "high" }`
   - PDFs: `DocumentOptions: { StartPage, EndPage, ContentLayers: ["page_image"], MediaResolution: "high" }`
2. Transcribe text **verbatim** in its original script—do not translate,
   summarize, or normalize spellings:
   - **Bengali** (`বাংলা`, Unicode `U+0980–U+09FF`) — carefully preserve *matras*,
     *hasant* (`্`), *chandrabindu* (`ঁ`), conjuncts (*যুক্তাক্ষর*), and
     *dari* (`।`).
   - **Hindi** (`हिन्दी`, Unicode `U+0900–U+097F`) — carefully preserve *shirorekha*
     vowel signs, *nukta* (`़`), *anusvara* (`ं`), *chandrabindu* (`ँ`),
     conjuncts (*संयुक्ताक्षर*), and *purna viram* (`।`).
   - **English** — preserve capitalization, punctuation, numbers, and symbols.
3. Preserve document structure (headings, paragraphs, bullet lists, tables).
4. Mark unreadable or cropped spans explicitly as `[illegible]` or
   `[unclear: best_guess?]`.
5. Save the final UTF-8 Markdown output to the file requested by the user.

---

## Mode B: Local Tesseract OCR Script (Fast Batch Processing)

This workflow uses the bundled helper script
[ocr_extract.py](../tool/scripts/ocr_extract.py) backed by Tesseract OCR (`ben`,
`hin`, `eng`), Pillow (EXIF auto-orientation), OpenCV (optional denoising /
CLAHE contrast), and PyMuPDF (PDF page rendering).

### 1. Verify environment

```powershell
python tool/scripts/ocr_extract.py --check --lang ben+hin+eng
```

Confirm that `tesseract` is found and all requested language packs are listed
as available.

### 2. Run extraction (Windows PowerShell)

Single image (prints UTF-8 Markdown to stdout or writes to file):

```powershell
python tool/scripts/ocr_extract.py "path/to/image.jpg" -o "output.md"
```

Entire folder of images (sorted naturally by filename):

```powershell
python tool/scripts/ocr_extract.py "path/to/folder" -l ben+hin+eng --preprocess auto -o "output.md"
```

Scanned PDF (renders pages at 300 DPI by default):

```powershell
python tool/scripts/ocr_extract.py "path/to/document.pdf" --dpi 300 -l ben+hin+eng -o "output.md"
```

Combine a folder containing both images and PDFs:

```powershell
python tool/scripts/ocr_extract.py "Doha" --include-pdf -l ben+hin+eng --preprocess auto -o "doha_ocr.md"
```

### 3. Language & Tuning Options

| Flag | Default | When to change |
| :--- | :--- | :--- |
| `-l`, `--lang` | `ben+hin+eng` | Narrow to the scripts actually present (e.g., `ben+eng`, `hin+eng`, `ben`, `hin`, `eng`) to improve accuracy and speed. |
| `--preprocess` | `auto` | `auto` (grayscale + light denoise + CLAHE; best default for Indic scripts because it keeps *matras* intact), `none` (clean digital screenshots), `adaptive` (uneven shadows on white paper), `otsu` (high-contrast clean scans). |
| `--psm` | `3` | `3` (auto layout, default), `4` (single column of variable text), `6` (single uniform text block), `11` (sparse text, signs, labels). |
| `--dpi` | `300` | Increase to `350–400` for small Indic font sizes in PDFs. |
| `--deskew` | off | Enable for slightly tilted scans (attempts small-angle deskew up to ±12°). |
| `--max-width` | `0` | Resize very large photos down (e.g., `2400`) if Tesseract runs slowly. |
| `--append` | off | Append output instead of overwriting the target Markdown file. |

---

## Mode C: Hybrid Workflow (Recommended for Large Important Sets)

1. Run `ocr_extract.py` to produce a draft Markdown file with one section per
   image/page (`## <filename>`).
2. Spot-check the extracted text for:
   - Bengali/Devanagari conjuncts and similar glyphs (e.g., Bengali `ব`/`র`/`ক`,
     `ন`/`ল`, `য`/`য়`; Hindi `ध`/`घ`, `म`/`भ`, `व`/`ब`, `ख`/`रव`).
   - Dropped *matras*, vowel signs, or `।` misread as `|` / `I` / `1`.
   - Mixed-script lines where Bengali/Hindi words were forced into Latin glyphs.
   - Very short or garbled sections (signs of blur, tilt, shadow, or wrong
     `--psm` / `--preprocess` setting).
3. Re-read any weak or low-quality pages directly with `read_file`
   (`MediaResolution: "high"`) and fix the draft in place.

---

## Output Format Convention

Save extracted text as **UTF-8** Markdown using a consistent header per source:

```markdown
# OCR Extraction

- **Source:** `<folder_or_file>`
- **Languages:** `ben+hin+eng`

---

## IMG_001.jpg

<extracted text preserving paragraphs, lists, and original scripts>

---

## document.pdf — Page 1

<extracted text>
```

## Validation Checklist

Before finishing, verify:
1. Output file exists, is non-empty, and is valid **UTF-8** (no mojibake like
   `à¦` or `â€`).
2. Every requested image/page has a corresponding `##` section heading.
3. Expected scripts appear properly (Bengali `U+0980–U+09FF`, Hindi
   `U+0900–U+097F`, English ASCII) without accidental translation.
4. Any blurry/unreadable passages are noted rather than silently fabricated.
5. Report summary counts: total images/pages processed, any skipped/failed
   files, and the output file path.
