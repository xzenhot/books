<#
.SYNOPSIS
    PowerShell command wrapper for the /book workflow registry.

.DESCRIPTION
    book.ps1 mirrors the command surface defined in writer/.framework/workflows/book.md.
    It parses the same arguments as `/book <subcommand> <bookname> ...` and forwards
    each command to the appropriate Python tool under writer/tools/. It defines no workflow
    behavior of its own - it only routes, exactly like the Markdown registry.

    The command is split into two phases, matching the two workflow specs:

    Backlog creation (Phase 0-1, owned by writer/.framework/workflows/backlog.md):
      - init <bookname>            create/update the backlog gist.md only
      - backlog <bookname>         create/update gist.md (alias of init)
      - layout <bookname>          rewrite storyline.md from gist + materials,
                                   then derive book.json (the chapter plan)
      - init <bookname> idea       rewrite the gist with AI assistance

    Pipeline (Phase 2 onward, owned by writer/.framework/workflows/pipeline.md):
      - scaffold                   build the pipeline tree from the backlog plan
      - enrich / write / review    produce and refine finished chapters
      - filter / humanize / eval   run a single filter, language cleanup, or check
      - style / translate          apply a style or produce a translation
      - publish / preview          promote to workspaces/projects/<bookname>/published/ (with or
                                   without the quality gate)
      - form / config              inspect or change book-level configuration
      - add ... filter             append chapters and run one filter on them
      - poet|poetry|poem           produce a single finished poem

    Read-only commands:
      - -o | --options | list      list books across backlog/pipeline/published
      - -h | --help                show usage
      - eval-judge                 read-only framework completeness/effectiveness check

    Routing model: the VERB is the first positional argument and the book name is
    the second. Each verb belongs to a group that selects the Python entry point.
    No verb keyword is ever treated as a book name, chapter, filter, or prose.
    A book name given FIRST (the retired `book <bookname> <verb>` order) is still
    accepted, but rewrites the arguments and prints a deprecation warning.

    pyinstaller --onefile -w 'filename.py'

.PARAMETER verb
    The command family (the first positional argument): init, backlog, layout,
    scaffold, add, filter, enrich, review, humanize, write, chapter, story, style,
    translate, publish, preview, form, config, poet, poetry, poem, eval, cleanup,
    workshop, or a read-only flag.

.PARAMETER bookname
    The logical book name (the second positional argument). Maps to
    workspaces/projects/<bookname>/backlog/, workspaces/projects/<bookname>/pipeline/, and
    workspaces/projects/<bookname>/published/<version>/.

.INPUTS
    None. All arguments are positional strings read from the automatic $args.

.OUTPUTS
    None (this wrapper forwards to Python tools; it writes status to the host).

.EXAMPLE
    .\book.ps1 scaffold haveli 60 poetry
    Scaffold a 60-topic poetry pipeline for 'haveli'.

.EXAMPLE
    .\book.ps1 layout haveli 60 poetry online
    Regenerate the backlog layout (storyline.md + book.json) in online mode.

.EXAMPLE
    .\book.ps1 enrich haveli all
    Fuse the active filters and enrich every chapter in one pass.

.EXAMPLE
    .\book.ps1 write haveli 1
    Write a single finished chapter.

.EXAMPLE
    .\book.ps1 publish haveli
    Promote the latest writer-stage segments to a new versioned output.

.EXAMPLE
    .\book.ps1 -o
    .\book.ps1 --help
    List all books, or show this help.

.NOTES
    - The script intentionally has no param() block and no [CmdletBinding()].
      This prevents PowerShell's common-parameter binder from intercepting flags
      like -o and --help; the raw automatic $args are read instead.
    - Keep this file ASCII-only. Windows PowerShell 5.1 reads BOM-less .ps1 files
      as Windows-1252, so any non-ASCII character (e.g. an em-dash) corrupts
      string parsing. Use plain hyphens and ASCII quotes only.
    - The Python entry point is 'python' on PATH. Override $Python if needed.
    - Exit code 1 is returned when the forwarded Python command fails.

.LINK
    writer/.framework/workflows/book.md
    writer/.framework/workflows/backlog.md
    writer/.framework/workflows/pipeline.md
    writer/.framework/offline_registry.md
#>

# No param() block and no [CmdletBinding()]: this script passes its arguments
# straight through, so flags like `-o` and `--help` must not be intercepted by
# PowerShell's common-parameter binder. We read the automatic $args instead.
#
# IMPORTANT: keep this file ASCII-only. Windows PowerShell 5.1 (the default on
# Windows) reads BOM-less .ps1 files as Windows-1252. Any non-ASCII character -
# notably the em-dash (U+2014) - decodes to a stray double-quote and breaks the
# parser ("missing terminator" errors). Use ASCII hyphens and quotes only.
$ErrorActionPreference = 'Stop'
# Repo root = the directory containing this script. The engine lives one level
# down under writer/ (writer/tools/, writer/.framework/, writer/.env).
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
# The Python tools run from the repo root (book.ps1 now lives here), and each
# tool resolves its own engine root from its location under writer/tools/.
# Anchor the working directory to the script rather than the caller's shell.
Set-Location -LiteralPath $RepoRoot
# The Python interpreter used to run writer/tools/*.py. Override to a venv path
# if the system 'python' does not have the required dependencies.
$Python = 'python'

# --- Workspace root ---------------------------------------------------------
# The book data root is writer/config.json -> application.workspaceStartPath,
# resolved by book.py (appconfig.py). Only dataRootPath and secretRootPath are
# exported here so a tool that runs before book.py still sees a consistent
# engine root; book.py resolves and exports the workspace itself. An explicit
# WRITER_WORKSPACE_ROOT set by the caller always wins and is left untouched.
$env:WRITER_DATA_ROOT = $RepoRoot
$ProjectConfig = Join-Path (Join-Path $RepoRoot 'writer') 'config.json'
if (-not (Test-Path -LiteralPath $ProjectConfig)) {
    $ProjectConfig = Join-Path $RepoRoot 'config.json'
}
if ((Test-Path -LiteralPath $ProjectConfig) -and -not $env:WRITER_SECRET_ROOT) {
    try {
        $ProjectSettings = Get-Content -LiteralPath $ProjectConfig -Raw | ConvertFrom-Json
        if ($ProjectSettings.application -and $ProjectSettings.application.secretRootPath) {
            $env:WRITER_SECRET_ROOT = [string]$ProjectSettings.application.secretRootPath
        }
    }
    catch {
        # An unreadable or partial configuration is not fatal here: book.py
        # reports it. Never fail the wrapper before the tool runs.
    }
}
Remove-Variable ProjectConfig, ProjectSettings -ErrorAction SilentlyContinue

# The raw arguments exactly as typed (preserves -o, --help, and other tokens).
# Each is cast to [string] so numeric and wildcard tokens stay verbatim.
$Remaining = @($args | ForEach-Object { [string]$_ })

# --- Verb groups ------------------------------------------------------------
# Each subcommand keyword maps to exactly one group. A group decides which
# Python tool (or which routing note) the command forwards to. The grouping
# mirrors the Command Reference in writer/.framework/workflows/book.md.

# Backlog subcommands owned by backlog.md (Phase 0-1).
$BacklogVerbs = @('init', 'backlog', 'layout')
# Pipeline subcommands owned by pipeline.md that book.py dispatches directly.
# (book.py's argparse 'verb' choices include these.)
$BookPyVerbs = @('scaffold', 'enrich', 'review', 'humanize', 'write', 'publish', 'preview', 'print', 'cleanup', 'status')

# Pipeline subcommands that are aliases of write.
$WriteAliases = @('chapter', 'story')

# Pipeline subcommands routed to a dedicated tool (not book.py's verb list).
#  - form/config -> writer/tools/config.py
#  - add          -> writer/tools/add_chapters.py
#  - eval         -> writer/tools/verify_pipeline.py (read-only)
$ConfigVerbs = @('form', 'config')

# Agentic-only commands (no standalone Python CLI): filter, style, translate,
# poet/poetry/poem, and the fixed-form poetry verbs (line, rhyme, lyrics, limerick, haiku).
$AgenticVerbs = @('filter', 'style', 'translate', 'poet', 'poetry', 'poem', 'poyar', 'payar', 'amitra', 'line', 'rhyme', 'lyrics', 'limerick', 'limeric', 'haiku')

# Read-only commands.
$ReadOnlyFlags = @('-o', '--options', 'list', '-h', '--help', 'help')
$EvalJudge = @('eval-judge')

# The end-to-end orchestration verb. It is not a single stage: it runs the whole
# lifecycle (init -> layout -> scaffold -> enrich -> write -> review -> publish
# -> print) by invoking the stage CLIs in order. See Invoke-Author.
$AuthorVerbs = @('author')

function Write-Usage {
    @"
book.ps1 - PowerShell wrapper for the /book command registry.

Usage:
  .\book.ps1 <verb> <bookname> [args...]
  .\book.ps1 -o | --options | list     list books across backlog, pipeline, published
  .\book.ps1 -h | --help               show this usage

Backlog (owned by backlog.md):
  init <bookname> [<gist>] [form] [refresh]
  backlog <bookname> [<gist>] [form] [refresh]
  layout <bookname> [<count>] [form] [offline|online]
  init <bookname> idea

Pipeline (owned by pipeline.md):
  scaffold <bookname> <count> [form] [offline|online]
  add <bookname> <count> filter <filter>
  filter <bookname> <filter> *|all|<n>
  enrich <bookname> <count>|range|*
  review <bookname> *|all|<n>
  humanize <bookname> *|all|<n>
  eval <bookname> all|*|<n>|<range>|continue
  status <bookname>                                report a complete read-only status snapshot
  write <bookname> <n>|all|continue [style <nickname>]   (aliases: chapter, story)
  write <bookname> chapter <n> segment <m>|<m>-<k> [style <nickname>]
                                                       write only those segments
  cleanup <bookname> <n>|range|all|*|continue
  style <bookname> [<style>]
  translate <bookname> <n>|all|continue <language>
  publish <bookname>
  print <bookname> [<version>] [--version <version>]  build the printer setup for the selected or latest published version
  form <bookname> <novel|poetry>
  config <bookname> book|chapter <attr>=<value> ...
  poet|poetry|poem <bookname>
  poyar|payar <bookname> <n>|<chapter> [replace]
  amitra <bookname> <n>|<chapter> [<scheme>] [replace]
  lyrics <bookname> <n>|<chapter> [<target_syllables>] [replace]
  limerick|limeric <bookname> <n>|<chapter> [replace]
  haiku <bookname> <n>|<chapter> [replace]
  line <bookname> <chapter> sonnet [replace]
  rhyme <bookname> <chapter> sonnet [<scheme>] [replace]
  workshop <bookname> chapter <n|range|*> update summary|character|reference|update|expand

Read-only (owned by pipeline.md / eval-judge.md):
  -o | --options | list
  -h | --help
  eval-judge [--completeness] [--effectiveness] [--book <bookname>] [--all]

Orchestration:
  author <bookname> [-gist "<premise>"] [-form poetry|novel] [-chapter <n>]
                     [-segment <n>] [-language <lang>] [-style <nickname>]
                     [-from <stage>] [-to <stage>]
                     Run the whole lifecycle in order:
                     init -> layout -> scaffold -> enrich -> write -> review
                     -> publish -> print. Each stage is the same CLI the
                     individual verbs call; -from/-to resume or stop part-way.

Note: the retired '<bookname> <verb>' order still runs, but prints a
deprecation warning and is rewritten to '<verb> <bookname>' internally.
"@
}

function Invoke-Python {
    <#
    .SYNOPSIS
        Run a Python tool and fail the script on a non-zero exit code.

    .DESCRIPTION
        Echoes the resolved command (cyan), runs `python <arguments>`, then throws
        if the process exits non-zero. Because $ErrorActionPreference is 'Stop',
        a thrown error halts the wrapper, mirroring the Python tool's own failure.
    #>
    param([Parameter(Mandatory)][string[]]$Arguments)
    Write-Host "`n> $Python $($Arguments -join ' ')" -ForegroundColor Cyan
    & $Python @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE"
    }
}

function Get-AuthorOptions {
    <#
    .SYNOPSIS
        Parse the named options of the `author` verb.

    .DESCRIPTION
        Accepts -name value pairs (case-insensitive): -gist, -form, -chapter,
        -segment, -language, -style, -from, -to. Values are taken verbatim, so a
        quoted premise keeps its spaces. Unknown tokens are collected as errors
        rather than silently ignored. Returns a hashtable.
    #>
    param([string[]]$Tokens)
    $known = @{
        '-gist' = 'Gist'; '-form' = 'Form'; '-chapter' = 'Chapter'
        '-segment' = 'Segment'; '-language' = 'Language'; '-style' = 'Style'
        '-from' = 'From'; '-to' = 'To'
    }
    $options = @{
        Gist = $null; Form = $null; Chapter = $null; Segment = $null
        Language = $null; Style = $null; From = $null; To = $null
    }
    $i = 0
    while ($i -lt $Tokens.Count) {
        $token = $Tokens[$i]
        $key = $token.ToLowerInvariant()
        if (-not $known.ContainsKey($key)) {
            throw "author: unknown option '$token'. Known options: -gist -form -chapter -segment -language -style -from -to"
        }
        if ($i + 1 -ge $Tokens.Count) {
            throw "author: '$token' requires a value."
        }
        $options[$known[$key]] = $Tokens[$i + 1]
        $i += 2
    }
    return $options
}

function Invoke-Author {
    <#
    .SYNOPSIS
        Orchestrate the whole book lifecycle for one book.

    .DESCRIPTION
        Runs the stages in order, each by invoking the same CLI the individual
        verb uses, so `author` adds sequencing only and defines no stage behavior:

          init -> layout -> scaffold -> enrich -> write -> review -> publish -> print

        Values are applied with writer/tools/config.py right after scaffold, which is
        the first point a pipeline book.json exists for them to land in.

        -from and -to trim the run (for example -from scaffold to resume after a
        finished backlog, or -to enrich to stop before writing). Every stage is
        checked against the trimmed sequence, so skipping is explicit.
    #>
    param([string]$BookName, [hashtable]$Options)

    $stages = @('init', 'layout', 'scaffold', 'enrich', 'write', 'review', 'publish', 'print')
    $from = if ($Options.From) { $Options.From.ToLowerInvariant() } else { 'init' }
    $to = if ($Options.To) { $Options.To.ToLowerInvariant() } else { 'print' }
    foreach ($name in @($from, $to)) {
        if ($name -notin $stages) {
            throw "author: invalid stage '$name'. Stages: $($stages -join ' -> ')"
        }
    }
    $startIdx = [Array]::IndexOf($stages, $from)
    $endIdx = [Array]::IndexOf($stages, $to)
    if ($startIdx -gt $endIdx) {
        throw "author: -from '$from' comes after -to '$to'."
    }

    # Poetry defaults; only poetry accepts -segment.
    $form = if ($Options.Form) { $Options.Form.ToLowerInvariant() } else { 'poetry' }
    if ($form -notin @('poetry', 'novel')) {
        throw "author: -form must be 'poetry' or 'novel', got '$($Options.Form)'."
    }
    $chapter = if ($Options.Chapter) { $Options.Chapter } else { '12' }
    if ($chapter -notmatch '^\d+$' -or [int]$chapter -lt 1) {
        throw "author: -chapter must be a positive integer, got '$chapter'."
    }
    $segment = if ($Options.Segment) { $Options.Segment } else { $null }
    if ($segment -and ($segment -notmatch '^\d+$' -or [int]$segment -lt 1)) {
        throw "author: -segment must be a positive integer, got '$segment'."
    }
    if ($segment -and $form -ne 'poetry') {
        throw "author: -segment applies to poetry only (form is '$form')."
    }
    $language = if ($Options.Language) { $Options.Language } else { 'bengali' }
    $style = if ($Options.Style) { $Options.Style } else { 'pijush' }

    $should = {
        param([string]$stage)
        $idx = [Array]::IndexOf($stages, $stage)
        return ($idx -ge $startIdx -and $idx -le $endIdx)
    }

    Write-Host "`n=== author $BookName ===" -ForegroundColor Green
    Write-Host "  form     : $form"
    Write-Host "  chapters : $chapter"
    Write-Host "  segments : $(if ($segment) { $segment } else { '8 (layout default)' })"
    Write-Host "  language : $language"
    Write-Host "  style    : $style"
    Write-Host "  stages   : $from -> $to"

    # --- init: backlog gist (full bootstrap so layout has a grounded storyline).
    if (& $should 'init') {
        Write-Host "`n--- [1/8] init ---" -ForegroundColor Magenta
        $initArgs = @('writer/tools/book.py', 'init', $BookName, $form, 'refresh')
        if ($Options.Gist) { $initArgs += @('--gist', $Options.Gist) }
        Invoke-Python $initArgs
    }

    # --- layout: storyline.md + book.json (chapter/segment/language authored here).
    if (& $should 'layout') {
        Write-Host "`n--- [2/8] layout ---" -ForegroundColor Magenta
        $layoutArgs = @('writer/tools/book.py', 'layout', $BookName, $chapter, $form,
                        '--language', $language)
        if ($segment) { $layoutArgs += @('--segment', $segment) }
        Invoke-Python $layoutArgs
    }

    # --- scaffold: build the pipeline tree from the backlog plan.
    if (& $should 'scaffold') {
        Write-Host "`n--- [3/8] scaffold ---" -ForegroundColor Magenta
        Invoke-Python @('writer/tools/book.py', 'scaffold', $BookName)
        # Style is a pipeline-level setting; the pipeline book.json exists only now.
        Invoke-Python @('writer/tools/config.py', 'book', $BookName, "style=$style")
    }

    # --- enrich: fuse the active filters into one guidance pass.
    if (& $should 'enrich') {
        Write-Host "`n--- [4/8] enrich ---" -ForegroundColor Magenta
        Invoke-Python @('writer/tools/book.py', 'enrich', $BookName, 'all')
    }

    # --- write: compose every chapter, carrying the style nickname.
    if (& $should 'write') {
        Write-Host "`n--- [5/8] write ---" -ForegroundColor Magenta
        Invoke-Python @('writer/tools/book.py', 'write', $BookName, 'all', $style)
    }

    # --- review: the quality gate.
    if (& $should 'review') {
        Write-Host "`n--- [6/8] review ---" -ForegroundColor Magenta
        Invoke-Python @('writer/tools/book.py', 'review', $BookName, 'all', $language)
    }

    # --- publish: promote to a new immutable version.
    if (& $should 'publish') {
        Write-Host "`n--- [7/8] publish ---" -ForegroundColor Magenta
        # Publish takes no language: it always promotes the standard stages.
        Invoke-Python @('writer/tools/book.py', 'publish', $BookName)
    }

    # --- print: build the print profile of the newest published version.
    if (& $should 'print') {
        Write-Host "`n--- [8/8] print ---" -ForegroundColor Magenta
        Invoke-Python @('writer/tools/book.py', 'print', $BookName)
    }

    Write-Host "`n=== author $BookName complete ($from -> $to) ===" -ForegroundColor Green
}

function Get-BookList {
    <#
    .SYNOPSIS
        List every book folder across the three workspace roots.

    .DESCRIPTION
        Scans workspaces/projects/ and prints each book folder name grouped by the
        project stages it holds (backlog, pipeline, published). This backs the
        read-only `-o` / `--options` / `list` command. It writes nothing and
        changes nothing.
    #>
    $projects = Join-Path $RepoRoot 'workspaces\projects'
    if (-not (Test-Path $projects)) {
        Write-Host "No projects found under $projects" -ForegroundColor Yellow
        return
    }
    $stages = @('backlog', 'pipeline', 'published', 'printer', 'promotion')
    foreach ($stage in $stages) {
        Write-Host "`n== $stage ==" -ForegroundColor Yellow
        Get-ChildItem $projects -Directory | Sort-Object Name | ForEach-Object {
            if (Test-Path (Join-Path $_.FullName $stage)) { Write-Host "  $($_.Name)" }
        }
    }
}

# ---------------------------------------------------------------------------
# Main dispatch
# ---------------------------------------------------------------------------
# The remainder of this script is a single left-to-right parser:
#   first arg  -> the verb (or a read-only flag / eval-judge)
#   second arg -> the book name
#   remaining  -> verb-specific arguments, forwarded verbatim to the Python tool.
# No verb keyword is reinterpreted as a book name, chapter, filter, or prose.
#
# Backward compatibility: the retired `<bookname> <verb>` order is still
# accepted. When the first token is not a recognized verb but the second token
# is, the two are swapped and a deprecation warning is printed.
if ($Remaining.Count -eq 0) {
    Write-Usage
    exit 0
}

$first = $Remaining[0]
# Slice safely: `1..0` is `@(1,0)` in PowerShell, so a single remaining argument
# must be guarded to avoid a phantom $null (and a duplicated token) in $rest.
# Use Select-Object -Skip, which is safe for both single and multiple elements.
$rest = @($Remaining | Select-Object -Skip 1)

# Read-only flags.
if ($first -in $ReadOnlyFlags) {
    if ($first -in @('-h', '--help', 'help')) {
        Write-Usage
        exit 0
    }
    # -o | --options | list
    Get-BookList
    exit 0
}

# eval-judge (read-only, agentic).
if ($first -eq 'eval-judge') {
    Write-Host "eval-judge is a read-only agentic check (no Python CLI)." -ForegroundColor Yellow
    Write-Host "See writer/.framework/workflows/eval-judge.md and writer/.framework/rules/self-eval.md."
    exit 0
}

# author (end-to-end orchestration). It takes <bookname> then named options, so it
# resolves before the generic <verb> <bookname> parser below.
if ($first -in $AuthorVerbs) {
    if ($rest.Count -eq 0) {
        throw "author requires a book name: .\book.ps1 author <bookname> [-gist ""...""] [-form poetry] [-chapter 12] [-segment 4] [-language bengali] [-style desh]"
    }
    $authorBook = $rest[0]
    $authorTokens = @($rest | Select-Object -Skip 1)
    $authorOptions = Get-AuthorOptions -Tokens $authorTokens
    Invoke-Author -BookName $authorBook -Options $authorOptions
    exit 0
}

# --- Verb-first resolution with a legacy-order shim ------------------------
$AllVerbs = @($BacklogVerbs + $BookPyVerbs + $WriteAliases + $ConfigVerbs + $AgenticVerbs + $AuthorVerbs + @('add', 'eval', 'workshop'))
$verb = $null
$verbRest = @()

if ($first -in $AllVerbs) {
    # Canonical order: <verb> <bookname> [args...]
    $verb = $first
    $verbRest = $rest
}
elseif (($rest | Measure-Object).Count -gt 0 -and $rest[0] -in $AllVerbs) {
    # Retired order: <bookname> <verb> [args...]
    $legacyBook = $first
    $verb = $rest[0]
    $verbRest = @($legacyBook) + @($rest | Select-Object -Skip 1)
    Write-Host "DEPRECATED: '.\book.ps1 <bookname> <verb>' was replaced by '.\book.ps1 <verb> <bookname>'." -ForegroundColor Yellow
    Write-Host "            Running '$verb $legacyBook ...' instead." -ForegroundColor Yellow
}
else {
    # Bare bookname (no verb) is no longer a command: a verb is required.
    Write-Host "A verb is required: .\book.ps1 <verb> <bookname> [args...]" -ForegroundColor Red
    Write-Host "For example: .\book.ps1 init $first" -ForegroundColor Red
    Write-Usage
    exit 1
}

if ($verbRest.Count -eq 0) {
    Write-Host "'$verb' requires a book name: .\book.ps1 $verb <bookname> [args...]" -ForegroundColor Red
    Write-Usage
    exit 1
}
$bookname = $verbRest[0]
$verbRest = @($verbRest | Select-Object -Skip 1)

switch ($verb) {
    { $_ -in $BacklogVerbs } {
        # init [gist] [form] [refresh]; init idea; layout [count] [form] [offline|online]
        # The workspace tree is created by book.py (appconfig.ensure_workspace) for
        # every creating verb, so the wrapper does not duplicate that rule.
        if ($verb -eq 'init' -and $verbRest.Count -gt 0 -and $verbRest[0] -eq 'idea') {
            Invoke-Python @('writer/tools/book.py', 'init', $bookname, 'idea')
        }
        else {
            $pyArgs = @('writer/tools/book.py', $verb, $bookname) + $verbRest
            Invoke-Python $pyArgs
        }
    }
    { $_ -in $BookPyVerbs } {
        # scaffold/enrich/review/humanize/write/publish/preview -> book.py
        $pyArgs = @('writer/tools/book.py', $verb, $bookname) + $verbRest
        Invoke-Python $pyArgs
    }
    { $_ -in $WriteAliases } {
        # chapter/story are aliases of write.
        $pyArgs = @('writer/tools/book.py', 'write', $bookname) + $verbRest
        Invoke-Python $pyArgs
    }
    { $_ -in $ConfigVerbs } {
        # form <novel|poetry> | config [key [value]]
        if ($verb -eq 'form') {
            if ($verbRest.Count -eq 0) {
                throw "form requires a value: novel or poetry"
            }
            $formValue = $verbRest[0]
            Invoke-Python @('writer/tools/config.py', 'book', $bookname, "form=$formValue")
        }
        else {
            # config [<clause> ...] -> pass through to config.py, which expects
            # `<clause> <bookname> ...`. With no clause, show the book-level plan.
            if ($verbRest.Count -eq 0) {
                throw "config requires a clause: config <bookname> book <attr>=<value> | config <bookname> chapter <range> <attr>=<value>"
            }
            elseif ($verbRest[0] -in @('book', 'chapter')) {
                $pyArgs = @('writer/tools/config.py', $verbRest[0], $bookname) + @($verbRest | Select-Object -Skip 1)
                Invoke-Python $pyArgs
            }
            else {
                throw "config expects 'book <attr>=<value>' or 'chapter <range> <attr>=<value>': config <bookname> book ... | chapter ..."
            }
        }
    }
    'add' {
        # Two shapes:
        #   add <bookname> <chapter-count> filter <filter>   -> append + run one filter
        #   add <bookname> <chapter-title> <summary-seed>    -> add one detailed chapter
        if ($verbRest.Count -eq 0) {
            throw "add requires a chapter count or a chapter title: add <bookname> <count> filter <filter> | add <bookname> <title> <summary-seed>"
        }
        $filterIdx = [Array]::IndexOf($verbRest, 'filter')
        if ($filterIdx -ge 0) {
            $count = if ($filterIdx -gt 0) { $verbRest[0] } else { $null }
            if (-not $count) {
                throw "add requires a chapter count before 'filter': add <bookname> <count> filter <filter>"
            }
            $filterName = if ($filterIdx + 1 -lt $verbRest.Count) { $verbRest[$filterIdx + 1] } else { $null }
            Write-Host "Appending chapters via writer/tools/add_chapters.py (the NEW_CHAPTERS list; requested: $count)" -ForegroundColor Yellow
            Invoke-Python @('writer/tools/add_chapters.py', 'add', $bookname)
            if ($filterName) {
                Write-Host "Filter '$filterName' runs through the filter agent (writer/.framework/agents/filter/agent.md) - no standalone CLI." -ForegroundColor Yellow
            }
        }
        else {
            # Single fully-detailed chapter: the add agent owns this path.
            Write-Host "Adding one chapter through the add agent (writer/.framework/agents/add/agent.md)" -ForegroundColor Yellow
            Write-Host "  book   : $bookname"
            Write-Host "  title  : $($verbRest[0])"
            Write-Host "  seed   : $($verbRest[1])"
            Write-Host "  No standalone CLI: the add agent expands the seed and reconciles the chapter stage." -ForegroundColor Yellow
        }
    }
    'eval' {
        # eval (read-only) -> verify_pipeline.py
        Invoke-Python @('writer/tools/verify_pipeline.py', 'eval', $bookname)
    }
    'workshop' {
        # workshop <bookname> chapter <n|range|*> update <verb> -> writer/tools/expand.py
        $scope = 'all'
        $updateVerb = 'expand'
        # Find the scope token after the literal 'chapter' keyword.
        $chapterIdx = [Array]::IndexOf($verbRest, 'chapter')
        if ($chapterIdx -ge 0 -and $chapterIdx + 1 -lt $verbRest.Count) {
            $scope = $verbRest[$chapterIdx + 1]
        }
        # Find the verb token after the literal 'update' keyword.
        $updateIdx = [Array]::IndexOf($verbRest, 'update')
        if ($updateIdx -ge 0 -and $updateIdx + 1 -lt $verbRest.Count) {
            $updateVerb = $verbRest[$updateIdx + 1]
        }
        Invoke-Python @('writer/tools/expand.py', 'workshop', $bookname, $scope, '--verb', $updateVerb)
    }
    { $_ -in $AgenticVerbs } {
        $agent = $_
        Write-Host "'$agent' is agent-driven (no standalone Python CLI)." -ForegroundColor Yellow
        Write-Host "  Book: $bookname" -ForegroundColor Yellow
        Write-Host "  filter    -> writer/.framework/agents/filter/agent.md"
        Write-Host "  style     -> writer/.framework/agents/style/agent.md"
        Write-Host "  translate -> writer/.framework/agents/translate/agent.md"
        Write-Host "  poet      -> writer/.framework/agents/write/agent.md (single finished poem)"
        switch ($agent) {
            'poyar'     { Write-Host "  poyar     -> writer/.framework/agents/poyar/agent.md -> writer/.framework/skills/poyar/SKILL.md" -ForegroundColor Cyan }
            'payar'     { Write-Host "  payar     -> alias of poyar" -ForegroundColor Cyan }
            'amitra'    { Write-Host "  amitra    -> writer/.framework/agents/amitra/agent.md -> writer/.framework/skills/amitra/SKILL.md" -ForegroundColor Cyan }
            'line'      { Write-Host "  line      -> writer/.framework/agents/line/agent.md -> writer/.framework/skills/sonnet/SKILL.md (calibration)" -ForegroundColor Cyan }
            'rhyme'     { Write-Host "  rhyme     -> writer/.framework/agents/rhyme/agent.md -> writer/.framework/skills/sonnet/SKILL.md (composition)" -ForegroundColor Cyan }
            'lyrics'     { Write-Host "  lyrics     -> writer/.framework/agents/lyrics/agent.md -> writer/.framework/skills/lyrics/SKILL.md" -ForegroundColor Cyan }
            'limerick'  { Write-Host "  limerick  -> writer/.framework/agents/limerick/agent.md -> writer/.framework/skills/limerick/SKILL.md" -ForegroundColor Cyan }
            'limeric'   { Write-Host "  limeric   -> alias of limerick" -ForegroundColor Cyan }
            'haiku'     { Write-Host "  haiku     -> writer/.framework/agents/haiku/agent.md -> writer/.framework/skills/haiku/SKILL.md" -ForegroundColor Cyan }
        }
    }
    default {
        Write-Host "Unknown verb '$verb'." -ForegroundColor Red
        Write-Usage
        exit 1
    }
}
