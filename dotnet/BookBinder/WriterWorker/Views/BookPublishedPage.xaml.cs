using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

using WriterWorker.Controller;
using WriterWorker.Ctl;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Reader of a finished edition, read from a published version folder. The edition is the book
    /// as it was published: a read-only reader with no editing commands, whose text can be exported
    /// to an RTF or PDF file. It assembles the same segment text the pipeline page shows, so the
    /// reader can always be compared to the working copy it came from.
    /// </summary>
    public partial class BookPublishedPage : UserControl, IBookPage
    {
        private string _folderPath = string.Empty;
        private string _displayName = string.Empty;
        private bool _exporting;

        public BookPublishedPage()
        {
            InitializeComponent();
            BookTheme.Ensure(this);
        }

        public BookPublishedPage(string bookFolder)
            : this()
        {
            Load(() => BookParsers.Parse(bookFolder), bookFolder, null);
        }

        /// <summary>Shows an edition that was already parsed, for example by the published book list.</summary>
        public BookPublishedPage(Book book, string bookFolder)
            : this()
        {
            ArgumentNullException.ThrowIfNull(book);
            Load(() => book, bookFolder, book.Title);
        }

        public Book? Book { get; private set; }

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Book · Published edition";

        /// <summary>Edition badge shown in the status bar, naming the version when the book has one.</summary>
        public string EditionText => Book?.Version is { Length: > 0 } version ? $"Published v{version}" : "Published";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public string FolderPath => _folderPath;

        /// <summary>The assembled markdown the reader shows, for the print harness and diagnostics.</summary>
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
                var markdown = AssembleMarkdown(book);
                BookReader.Document = MarkdownFlow.Build(markdown);
                AssembledText = markdown;

                HeaderTitle = book.Title ?? _displayName;
                HeaderSubtitle = JoinParts(book.Name, book.Language, book.Form);
                HeaderStats = JoinParts(
                    $"{book.Chapters.Count} chapter(s)",
                    $"{book.WordCount:N0} words");
                var segmentCount = book.Chapters
                    .SelectMany(chapter => chapter.Segments)
                    .Count(segment => !string.IsNullOrWhiteSpace(segment.Body));
                StatusText = segmentCount > 0
                    ? $"{EditionText} · assembled from {segmentCount} segment(s)."
                    : $"{EditionText} · no segment text; showing the chapter text.";
                CreatedBy = BookMeta.Text(book.Author);
                CreatedOn = BookMeta.Date(book.CreatedOn, bookFolder);
            }

            DataContext = null;
            DataContext = this;
        }

        /// <summary>
        /// Builds the book markdown: the title, then each chapter heading followed by its segments,
        /// each under its own title so every segment is identifiable.
        /// </summary>
        private static string AssembleMarkdown(Book book)
        {
            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(book.Title))
            {
                builder.Append("# ").Append(book.Title).AppendLine().AppendLine();
            }

            foreach (var chapter in book.Chapters)
            {
                builder.Append("## ").AppendLine(ChapterHeading(chapter)).AppendLine();

                var segments = chapter.Segments
                    .Where(segment => !string.IsNullOrWhiteSpace(segment.Body))
                    .ToList();

                if (segments.Count > 0)
                {
                    foreach (var segment in segments)
                    {
                        builder.Append("### ").AppendLine(segment.DisplayTitle);
                        builder.AppendLine(segment.Body!.TrimEnd()).AppendLine();
                    }
                }
                else if (!string.IsNullOrWhiteSpace(chapter.Body))
                {
                    builder.AppendLine(chapter.Body.TrimEnd()).AppendLine();
                }
            }

            return builder.ToString();
        }

        private static string ChapterHeading(Chapter chapter)
        {
            var name = FirstNonEmpty(chapter.Title, chapter.Name);
            return name.Length == 0 ? $"Chapter {chapter.Index}" : $"Chapter {chapter.Index}: {name}";
        }

        private static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

        private static string JoinParts(params string?[] parts)
            => string.Join("  ·  ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export assembled book",
                Filter = RtfExport.RtfFileFilter,
                DefaultExt = ".rtf",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = Sanitize(HeaderTitle) + ".rtf",
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            try
            {
                RtfExport.Save(BookReader.Document, dialog.FileName);
                StatusText = $"Exported {dialog.FileName}";
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                StatusText = "Export failed";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The book could not be exported.\n\n{exception.Message}",
                    "Export assembled book",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void ExportPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_exporting)
            {
                return;
            }

            var requested = PdfExportOptions.Current.Clone();
            requested.Title = HeaderTitle;
            requested.Author = CreatedBy == BookMeta.Unknown ? null : CreatedBy;

            if (!PdfPageSetupDialog.TryAsk(
                    Window.GetWindow(this),
                    requested,
                    out var options,
                    bookFolder: FolderPath))
            {
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Export assembled book to PDF",
                Filter = PdfExport.PdfFileFilter,
                DefaultExt = ".pdf",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = Sanitize(HeaderTitle) + ".pdf",
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            var path = dialog.FileName;

            // The edition is never edited, so the book model can always drive the chapter-pages
            // layout; the assembled reader document drives the continuous layout instead.
            var fromSegments = options.Layout == PdfLayout.ChapterPages && Book is not null;

            _exporting = true;
            ShowProgress($"Generating {Path.GetFileName(path)}...");
            StatusText = $"Generating {Path.GetFileName(path)}...";
            Mouse.OverrideCursor = Cursors.Wait;

            try
            {
                if (fromSegments)
                {
                    var book = Book!;
                    var settings = options.Clone();
                    await Task.Run(() => PdfExport.Save(book, path, settings));
                }
                else
                {
                    await Dispatcher.Yield(DispatcherPriority.Render);
                    PdfExport.Save(BookReader.Document, path, options);
                }

                StatusText = $"Exported {path}";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The PDF was generated.\n\n{path}",
                    "Export assembled book to PDF",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or InvalidOperationException)
            {
                StatusText = "PDF export failed";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The book could not be exported to PDF.\n\n{exception.Message}",
                    "Export assembled book to PDF",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                HideProgress();
                _exporting = false;
            }
        }

        /// <summary>
        /// Shows the progress strip under the status bar. A null <paramref name="fraction"/> runs the
        /// bar without a value; <see cref="HideProgress"/> removes the strip again.
        /// </summary>
        internal void ShowProgress(string? message, double? fraction = null)
        {
            ProgressText.Text = message ?? string.Empty;
            ExportProgressBar.IsIndeterminate = fraction is null;
            ExportProgressBar.Value = fraction is null ? 0 : Math.Clamp(fraction.Value, 0, 1) * 100;
            ProgressHost.Visibility = Visibility.Visible;
        }

        /// <summary>Hides the progress strip and clears its message.</summary>
        internal void HideProgress()
        {
            ProgressHost.Visibility = Visibility.Collapsed;
            ProgressText.Text = string.Empty;
            ExportProgressBar.IsIndeterminate = true;
            ExportProgressBar.Value = 0;
        }

        private static string Sanitize(string name)
        {
            var value = string.IsNullOrWhiteSpace(name) ? "Book" : name.Trim();
            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                value = value.Replace(invalid, '_');
            }

            return value;
        }
    }
}
