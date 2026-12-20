using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Reader of a book that only exists as a backlog plan. A backlog book has no chapter or
    /// segment text yet, so the page assembles what the plan does hold - the gist, the metadata,
    /// the chapter plan and the seed documents - into a single read-only summary. It never edits
    /// or exports: a plan is laid out by the <c>layout</c> command, not by this reader.
    /// </summary>
    public partial class BookBacklogPage : UserControl, IBookPage
    {
        /// <summary>Seed documents shown first, in the order a plan is normally read.</summary>
        private static readonly string[] PreferredDocuments =
        [
            "storyline",
            "gist",
            "bookseed",
            "style",
            "override",
            "signature",
        ];

        private string _folderPath = string.Empty;
        private string _displayName = string.Empty;

        public BookBacklogPage()
        {
            InitializeComponent();
            BookTheme.Ensure(this);
        }

        public BookBacklogPage(string bookFolder)
            : this()
        {
            Load(() => BookParsers.Parse(bookFolder), bookFolder, null);
        }

        /// <summary>Shows a plan that was already parsed, for example by the backlog book list.</summary>
        public BookBacklogPage(Book book, string bookFolder)
            : this()
        {
            ArgumentNullException.ThrowIfNull(book);
            Load(() => book, bookFolder, book.Title);
        }

        public Book? Book { get; private set; }

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Book · Backlog plan";

        /// <summary>Badge shown in the status bar; a plan is always read from the backlog stage.</summary>
        public string EditionText => "Backlog";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public string FolderPath => _folderPath;

        /// <summary>The assembled plan prose the reader shows, for diagnostics.</summary>
        public string AssembledText { get; private set; } = string.Empty;

        private void Load(Func<Book> loadBook, string bookFolder, string? displayName)
        {
            _folderPath = bookFolder;
            _displayName = displayName ?? Path.GetFileName(bookFolder.TrimEnd(Path.DirectorySeparatorChar));

            Book? book = null;
            try
            {
                book = loadBook();
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or NotSupportedException
                or ArgumentException
                or System.Text.Json.JsonException)
            {
                StatusText = exception.Message;
            }

            Book = book;
            if (book is not null)
            {
                var markdown = AssemblePlanMarkdown(book);
                BookReader.Document = MarkdownFlow.Build(markdown);
                AssembledText = markdown;

                HeaderTitle = book.Title ?? _displayName;
                HeaderSubtitle = JoinParts(book.Name, book.Language, book.Form);
                HeaderStats = $"{book.Chapters.Count} chapter(s) planned · {book.Documents.Count} seed document(s)";
                StatusText = "Backlog plan · not written yet.";
                CreatedBy = BookMeta.Text(book.Author);
                CreatedOn = BookMeta.Date(book.CreatedOn, bookFolder);
            }

            DataContext = null;
            DataContext = this;
        }

        /// <summary>
        /// Assembles the plan into readable prose: the title, the gist, the metadata, the chapter
        /// plan and the seed documents that drive the <c>layout</c> command.
        /// </summary>
        private static string AssemblePlanMarkdown(Book book)
        {
            var builder = new StringBuilder();

            if (!string.IsNullOrWhiteSpace(book.Title))
            {
                builder.Append("# ").Append(book.Title).AppendLine().AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(book.Gist))
            {
                builder.AppendLine(book.Gist.Trim()).AppendLine();
            }

            var meta = JoinParts(
                book.Language,
                book.Form,
                $"{book.Chapters.Count} chapter(s)");
            if (meta.Length > 0)
            {
                builder.AppendLine(meta).AppendLine();
            }

            if (book.Chapters.Count > 0)
            {
                builder.AppendLine("## Chapter Plan").AppendLine();
                foreach (var chapter in book.Chapters.OrderBy(chapter => chapter.Index))
                {
                    builder.Append("### ").AppendLine(ChapterHeading(chapter));

                    if (!string.IsNullOrWhiteSpace(chapter.Summary))
                    {
                        builder.AppendLine(chapter.Summary.Trim()).AppendLine();
                    }

                    if (chapter.WordTarget > 0)
                    {
                        builder.Append("_target ").Append(chapter.WordTarget).AppendLine(" words_").AppendLine();
                    }
                }
            }

            var documents = book.Documents
                .OrderBy(pair => OrderOf(pair.Key))
                .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (documents.Count > 0)
            {
                builder.AppendLine("## Seed Documents").AppendLine();
                foreach (var document in documents)
                {
                    builder.Append("### ").AppendLine(Caption(document.Key));
                    builder.AppendLine(document.Value.Trim()).AppendLine();
                }
            }

            return builder.ToString();
        }

        private static string ChapterHeading(Chapter chapter)
        {
            var name = FirstNonEmpty(chapter.Title, chapter.Name);
            return name.Length == 0 ? $"Chapter {chapter.Index}" : $"Chapter {chapter.Index}: {name}";
        }

        private static int OrderOf(string key)
        {
            for (var i = 0; i < PreferredDocuments.Length; i++)
            {
                if (string.Equals(PreferredDocuments[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return PreferredDocuments.Length;
        }

        private static string Caption(string key)
            => key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..];

        private static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

        private static string JoinParts(params string?[] parts)
            => string.Join("  ·  ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
