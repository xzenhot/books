"""Print the quality-review audit for one chapter's chapter.md.

Usage: python writer/tools/check_publish.py <bookname> [<chapter>]
"""
import hashlib
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import appconfig  # noqa: E402
from project_paths import pipeline_dir  # noqa: E402
BOOKS_ROOT = appconfig.workspace_root()

bookname = sys.argv[1] if len(sys.argv) > 1 else "haveli"
chapter = sys.argv[2] if len(sys.argv) > 2 else "1"
ch = pipeline_dir(BOOKS_ROOT, bookname) / "chapters" / str(chapter)
md_text = (ch / 'chapter.md').read_bytes()
sha = hashlib.sha256(md_text).hexdigest()
model = json.loads((ch / 'chapter.json').read_text(encoding='utf-8-sig'))
qr = model.get('quality_review', {})
print(f"chapter.md sha256: {sha}")
print(f"QR sha256: {qr.get('sha256', 'MISSING')}")
print(f"status: {qr.get('status')}")
print(f"reviewer: {qr.get('reviewer', 'MISSING')}")
print(f"reviewed_at: {qr.get('reviewed_at', 'MISSING')}")
match = sha == qr.get('sha256', '')
all_ok = qr.get('status') == 'passed' and match and qr.get('reviewer') and qr.get('reviewed_at')
print(f"All checks pass: {all_ok}")
