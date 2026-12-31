
What I want:

# What this system should do (in plain English)

## Part 1 — Planning a book (`workspaces/projects/<bookname>/backlog/`)

This is the *idea* stage. Nothing is written yet — you are only deciding what the book will be.

1. Start a new book by giving it a **name** (this creates the book's folder).
2. Every book automatically gets a one-line **gist** (the seed idea) plus a short **summary**.
3. You can change two things at any time:
   - the **type** — **Novel** (prose) or **Poetry** (verse)
   - the **chapter count** — how many chapters / poems
4. The system watches the files: if you **edit the gist by hand**, it notices.
5. When the gist changes → the system writes a detailed story outline called **`storyline.md`**.
6. When `storyline.md` changes → the system writes a chapter plan called **`book.json`**.
7. `book.json` is the **complete blueprint** of the book, built from `storyline.md` + the chapter count.
8. `book.json` must follow the example schema at **`.framework/templates/backlog/v1/book.json`**.
9. Each chapter's `chapter_summary` must carry **enough context** to guide writing it later.
10. Word target per piece:
    - **Poetry** → 200–300 words
    - **Novel** → 4500 words per chapter
11. I can **refresh** the gist or the epic at any time, and the system will **regenerate `book.json`** from the updated material (re-deriving the chapter plan and filter chain from the new content).



## Part 2 — Building the book (`workspaces/projects/<bookname>/pipeline/`)

This is the *writing* stage. The blueprint from Part 1 becomes the actual book.

1. **scaffold** — turn `book.json` into a working folder: one folder per chapter, plus the filter chain.
2. **filters** — each chapter is refined step by step *before* it is written, one filter at a time:
   - Novel: `workshop → research → seeds → genre → history → spatality → movement → correctness → override → quality`
   - Poetry: `workshop → research → genre → history → spatality → movement → correctness → override → quality`
3. **enrich** — optionally fuse the active filters into one combined pass — the sum of all filters **except `override` and `quality`** — to refine chapters in a single run.
4. **qualities** — like filters, assign each chapter its quality dimensions in dedicated folders: 
   - Poetry → `subject`, `genre`, `theme`, `syntax`, `signature`
   - Novel → `genre`, `theme`, `syntax`, `signature`.
5. **style** — pick the voice each chapter is written in (default: `pijush`); this is recorded in `book.json` so the writer knows which style to use.
6. **write** — the actual chapter/poem text is authored here (one chapter, or all), in the style from `book.json`.
7. **review** — audit the written chapter/poem against its quality dimensions before it is marked done.
8. **publish** — copy the finished chapters into the final book at `workspaces/projects/<bookname>/published/`.



