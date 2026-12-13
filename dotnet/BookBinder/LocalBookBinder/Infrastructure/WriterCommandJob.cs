using System.Diagnostics;
using System.IO;
using System.Text;

namespace LocalBookBinder.Infrastructure;

/// <summary>
/// One run of the writer command line (<c>writer\book.ps1</c>). Output lines are raised while the
/// process runs, so a window can show progress instead of waiting for the exit code, and the
/// failure line is kept so the caller can report the reason.
/// </summary>
internal sealed class WriterCommandJob
{
    private const int MaxMessageLength = 300;

    private string? _firstOutputLine;
    private string? _firstErrorLine;

    public WriterCommandJob(string root, string verb, string bookName, string? arguments, string header, string label)
    {
        Root = root;
        Verb = verb;
        BookName = bookName;
        Arguments = arguments;
        Header = header;
        Label = label;
    }

    /// <summary>Folder the script runs from, the writer root that holds <c>book.ps1</c>.</summary>
    public string Root { get; }

    /// <summary>The <c>book.ps1</c> verb, for example <c>enrich</c>.</summary>
    public string Verb { get; }

    /// <summary>The book folder name the verb receives.</summary>
    public string BookName { get; }

    /// <summary>Extra tokens after the book name (e.g. <c>chapter 3 segment 2</c>), or null.</summary>
    public string? Arguments { get; }

    /// <summary>Menu caption the window shows, for example <c>Enrich Book</c>.</summary>
    public string Header { get; }

    /// <summary>Gerund the status bar shows, for example <c>Enriching</c>.</summary>
    public string Label { get; }

    public string ScriptPath => Path.Combine(Root, "book.ps1");

    /// <summary>The command as a reader would type it, shown in the window.</summary>
    public string CommandLine => string.IsNullOrWhiteSpace(Arguments)
        ? $".\\book.ps1 {Verb} {BookName}"
        : $".\\book.ps1 {Verb} {BookName} {Arguments}";

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public int? ExitCode { get; private set; }

    public bool IsRunning => StartedAt is not null && FinishedAt is null;

    /// <summary>Why the run failed, or null when it succeeded or is still running.</summary>
    public string? FailureMessage { get; private set; }

    /// <summary>Raised for every line the process prints, on a background thread.</summary>
    public event Action<string>? OutputReceived;

    /// <summary>
    /// Runs the verb and returns its exit code. Cancelling the token kills the whole process tree,
    /// which is what the Stop button of the window does.
    /// </summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        // PowerShell writes host output in the console code page, so forcing UTF-8 keeps the Bengali
        // book titles readable. The two Python variables stop the tools from buffering their progress
        // until the process ends, which is what makes the console window feel live.
        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        foreach (var argument in new[]
                 {
                     "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-Command", PowerShellCommand,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => OnLine(e.Data, isError: false);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, isError: true);

        StartedAt = DateTimeOffset.Now;
        FinishedAt = null;
        ExitCode = null;
        FailureMessage = null;
        _firstOutputLine = null;
        _firstErrorLine = null;

        if (!process.Start())
        {
            FinishedAt = DateTimeOffset.Now;
            ExitCode = -1;
            FailureMessage = "The writer command could not be started.";
            return -1;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = cancellationToken.Register(() => Kill(process));

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
        }

        // Waiting once more lets the asynchronous readers hand over the last lines.
        process.WaitForExit();

        FinishedAt = DateTimeOffset.Now;
        ExitCode = process.ExitCode;

        if (cancellationToken.IsCancellationRequested)
        {
            FailureMessage = "Stopped.";
        }
        else if (process.ExitCode != 0)
        {
            // A thrown PowerShell error starts with the message, while a rejected command prints
            // its reason on stdout first, so the first line of either stream is the useful one.
            FailureMessage = _firstErrorLine ?? _firstOutputLine;
        }

        return process.ExitCode;
    }

    /// <summary>
    /// The PowerShell command: force UTF-8, call the script, then forward its exit code. The
    /// <c>exit</c> suffix is what preserves a non-zero code, because <c>-Command</c> would otherwise
    /// collapse every failing exit into 1.
    /// </summary>
    private string PowerShellCommand
    {
        get
        {
            var command = new StringBuilder();
            command.Append("$OutputEncoding=[Console]::OutputEncoding=[Text.Encoding]::UTF8; & '");
            command.Append(ScriptPath.Replace("'", "''"));
            command.Append("' ");
            command.Append(Verb);
            command.Append(" '");
            command.Append(BookName.Replace("'", "''"));
            command.Append("'");
            if (!string.IsNullOrWhiteSpace(Arguments))
            {
                command.Append(' ');
                command.Append(Arguments);
            }
            command.Append("; if ($null -eq $LASTEXITCODE) { exit 0 } else { exit $LASTEXITCODE }");
            return command.ToString();
        }
    }

    private void OnLine(string? line, bool isError)
    {
        if (line is null)
        {
            return;
        }

        var trimmed = line.Trim();
        if (trimmed.Length > 0)
        {
            if (isError)
            {
                _firstErrorLine ??= Shorten(trimmed);
            }
            else
            {
                _firstOutputLine ??= Shorten(trimmed);
            }
        }

        OutputReceived?.Invoke(line);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and the kill.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The process is already gone.
        }
    }

    private static string? Shorten(string? text) =>
        text is null || text.Length <= MaxMessageLength ? text : text[..MaxMessageLength];
}
