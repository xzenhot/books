using System;
using System.Threading;
using System.Threading.Tasks;

namespace WriterWorker.Views
{
    /// <summary>
    /// One <c>book.ps1 author</c> run the New Book window asks the shell to perform. The window owns
    /// the form and the progress display; the shell owns finding <c>book.ps1</c> and starting it, so
    /// the window never has to know where the repository lives.
    /// </summary>
    public sealed class NewBookRequest
    {
        /// <summary>Logical book name, which is also the project folder name.</summary>
        public required string BookName { get; init; }

        /// <summary>Tokens after the book name, already quoted for PowerShell.</summary>
        public required string Arguments { get; init; }

        /// <summary>The premise the backlog gist is written from.</summary>
        public string Gist { get; init; } = string.Empty;

        /// <summary><c>poetry</c> or <c>novel</c>.</summary>
        public string Form { get; init; } = "poetry";

        /// <summary>Number of chapters (poems) the layout plans.</summary>
        public int Chapters { get; init; } = 12;

        /// <summary>Segments per chapter; poetry only, null for a novel.</summary>
        public int? Segments { get; init; }

        /// <summary>Output language recorded in the book plan.</summary>
        public string Language { get; init; } = "bengali";

        /// <summary>Style nickname the writer stage composes with.</summary>
        public string Style { get; init; } = "desh";

        /// <summary>The command as a reader would type it, shown in the window.</summary>
        public required string CommandLine { get; init; }
    }

    /// <summary>Outcome of one <c>book.ps1 author</c> run.</summary>
    public sealed class NewBookResult
    {
        /// <summary>Exit code of <c>book.ps1</c>; 0 means the whole lifecycle finished.</summary>
        public int ExitCode { get; init; }

        /// <summary>Why the run failed, or null when it succeeded.</summary>
        public string? FailureMessage { get; init; }

        /// <summary>Folder the book was created in, when it could be resolved.</summary>
        public string? BookFolder { get; init; }

        public bool Succeeded => ExitCode == 0;
    }

    /// <summary>
    /// Implemented by the application shell (the main window) so the New Book window can resolve the
    /// writer command line and run it while the console output streams into the window.
    /// </summary>
    public interface INewBookHost
    {
        /// <summary>Folder that holds <c>book.ps1</c>, or null when the application is outside the repository.</summary>
        string? FindWriterRoot();

        /// <summary>Folder the book is (or will be) created in, or null when the root is unknown.</summary>
        string? BookFolderOf(string bookName);

        /// <summary>
        /// Runs <c>book.ps1 author</c> for the request and reports every output line through
        /// <paramref name="output"/> while the process runs.
        /// </summary>
        Task<NewBookResult> CreateBookAsync(NewBookRequest request, IProgress<string> output, CancellationToken cancellationToken);
    }
}
