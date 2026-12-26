using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Shows the chapters of one book. The book is read through <see cref="BookParsers"/>, so the
    /// page only ever works with <see cref="Book"/>; double-clicking a chapter opens the
    /// <see cref="ChapterPage"/> tab, and right-clicking one offers the writer commands - enrich,
    /// write and review the chapter and publish the book that holds it.
    /// </summary>
    public partial class BookPage : UserControl, IBookPage
    {
        private readonly IBookPageHost? _host;
        private string _folderPath = string.Empty;
        private string _displayName = string.Empty;

        public BookPage()
        {
            InitializeComponent();
            BookTheme.Ensure(this);
        }

        public BookPage(string bookFolder, IBookPageHost? host = null)
            : this()
        {
            _host = host;
            Load(bookFolder);
        }

        public Book? Book { get; private set; }

        public IReadOnlyList<string> DocumentNames { get; private set; } = [];

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Book";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        /// <summary>Stage the book has reached in the pipeline, shown beside the kind badge.</summary>
        public string HeaderStage { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public string FolderPath => _folderPath;

        private void Load(string bookFolder)
        {
            _folderPath = bookFolder;
            _displayName = FolderName(bookFolder);

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                Book = BookParsers.Parse(bookFolder);
                DocumentNames = Book.Documents.Keys
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                StatusText = $"{Book.ChapterCount} chapter(s) · {Book.CompletedChapterCount} completed · double-click a chapter to open it.";
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or NotSupportedException
                or ArgumentException
                or JsonException)
            {
                Book = null;
                DocumentNames = [];
                StatusText = exception.Message;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            HeaderTitle = Book?.Title ?? _displayName;
            HeaderSubtitle = JoinParts(Book?.Name, Book?.Language, Book?.Form);
            HeaderStats = Book is null
                ? Book?.Gist ?? string.Empty
                : $"{Book.WordCount:N0} words · {Book.ChapterCount} chapter(s) · {Book.SegmentCount:N0} segment(s)";
            CreatedBy = BookMeta.Text(Book?.Author);
            CreatedOn = BookMeta.Date(Book?.CreatedOn, bookFolder);
            HeaderStage = BookStage.Of(Book);

            // Plain properties: reset the data context so every binding re-reads them.
            DataContext = null;
            DataContext = this;

            if (DocumentNames.Count > 0)
            {
                DocumentsList.SelectedIndex = 0;
            }

            StatusTextBlock.Text = StatusText;

            _host?.UpdatePageTitle(this, HeaderTitle);
        }

        private static string FolderName(string folder)
        {
            var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? folder : name;
        }

        private static string JoinParts(params string?[] parts)
            => string.Join("  ·  ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_folderPath.Length > 0)
            {
                Load(_folderPath);
            }
        }

        /// <summary>The header refresh reads the book again, like the toolbar button does.</summary>
        private void Header_RefreshRequested(object sender, RoutedEventArgs e) => Refresh_Click(sender, e);

        /// <summary>Copies the folder of the selected chapter, relative to the workspace.</summary>
        private void RelativePath_Click(object sender, RoutedEventArgs e)
            => _host?.CopyRelativePath(SelectedChapter?.FolderPath);

        private void BookPage_Click(object sender, RoutedEventArgs e)
        {
            if (_folderPath.Length == 0)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = FirstNonEmpty(HeaderTitle, _displayName),
                Glyph = BookGlyphs.Book,
                Key = $"bookview:{FolderPath}",
                Content = new BookPipelinePage(FolderPath),
            });
        }

        private void ChaptersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || ChaptersGrid.SelectedItem is not Chapter chapter)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = FirstNonEmpty(chapter.Title, chapter.Name, $"Chapter {chapter.Index}"),
                Glyph = BookGlyphs.Chapter,
                Key = chapter.FolderPath is { Length: > 0 } directory
                    ? $"chapter:{directory}"
                    : $"chapter:{FolderPath}|{chapter.Index}",
                Content = new ChapterPage(chapter, HeaderTitle, _host),
            });
        }

        private static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

        /// <summary>The chapter the commands of the context menu act on.</summary>
        private Chapter? SelectedChapter => ChaptersGrid.SelectedItem as Chapter;

        /// <summary>Selects the chapter that was right-clicked, so the menu acts on it.</summary>
        private void ChaptersGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(ChaptersGrid, (DependencyObject)e.OriginalSource) is DataGridRow row)
            {
                row.IsSelected = true;
                ChaptersGrid.SelectedItem = row.Item;
            }
        }

        /// <summary>
        /// The chapter verbs scale the explorer menu down to one chapter: enrich and write it, review
        /// it, then publish the book that holds it. Every verb needs a host and a chapter folder.
        /// </summary>
        private void ChaptersGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var hasChapter = SelectedChapter is not null;
            var canRunChapter = hasChapter && _host is not null && TryChapterIndex(out _);

            EnrichChapterMenuItem.Header = TitleOf("Enrich Chapter", SelectedChapter);
            EnrichChapterMenuItem.IsEnabled = canRunChapter;
            WriteChapterMenuItem.IsEnabled = canRunChapter;
            ReviewChapterMenuItem.IsEnabled = canRunChapter;
            PublishBookMenuItem.IsEnabled = _host is not null && _folderPath.Length > 0;
            ChapterCommandSeparator.Visibility = canRunChapter ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void EnrichChapter_Click(object sender, RoutedEventArgs e) =>
            await RunChapterCommandAsync("enrich", "Enriching", "enriched");

        private async void WriteChapter_Click(object sender, RoutedEventArgs e) =>
            await RunChapterCommandAsync("write", "Writing", "written");

        private async void ReviewChapter_Click(object sender, RoutedEventArgs e) =>
            await RunChapterCommandAsync("review", "Reviewing", "reviewed");

        private async void PublishBook_Click(object sender, RoutedEventArgs e)
        {
            if (_host is null || _folderPath.Length == 0)
            {
                return;
            }

            StatusText = "Publishing the book…";
            StatusTextBlock.Text = StatusText;

            var exitCode = await _host.RunWriterCommandAsync(_folderPath, "publish", null, "Publish Book", "Publishing");

            Refresh(exitCode == 0 ? "Book published." : "Publishing failed.");
        }

        /// <summary>
        /// Runs one verb of <c>book.ps1</c> for the selected chapter. The scripts take the book name
        /// and the chapter number, so only the chapter index is passed along.
        /// </summary>
        private async Task RunChapterCommandAsync(string verb, string label, string done)
        {
            if (_host is null || !TryChapterIndex(out var chapterIndex))
            {
                return;
            }

            StatusText = $"{label} chapter {chapterIndex}…";
            StatusTextBlock.Text = StatusText;

            var header = $"{char.ToUpperInvariant(verb[0])}{verb[1..]} Chapter";
            var exitCode = await _host.RunWriterCommandAsync(_folderPath, verb, chapterIndex, header, label);

            Refresh(exitCode == 0
                ? $"Chapter {chapterIndex} {done}."
                : $"{label} chapter {chapterIndex} failed (exit code {exitCode}).");
        }

        /// <summary>
        /// Number of the selected chapter as the scripts take it: the name of its folder
        /// (<c>chapters\3</c> is chapter 3), falling back to its position in the book.
        /// </summary>
        private bool TryChapterIndex(out string chapterIndex)
        {
            chapterIndex = string.Empty;

            if (SelectedChapter is not { } chapter)
            {
                return false;
            }

            chapterIndex = chapter.FolderPath is { Length: > 0 } folder
                && Path.GetFileName(folder) is { Length: > 0 } folderName
                    ? folderName
                    : chapter.Index.ToString(CultureInfo.InvariantCulture);
            return chapterIndex.Length > 0;
        }

        private static string TitleOf(string header, Chapter? chapter) =>
            chapter is null ? header : $"{header} \"{chapter.DisplayTitle}\"";

        /// <summary>
        /// Re-reads the book after a command and reports its outcome: the selection the next command
        /// needs is put back, and the status keeps the outcome instead of the read summary.
        /// </summary>
        private void Refresh(string? message)
        {
            var selected = SelectedChapter?.Index;
            Load(_folderPath);

            if (selected is { } index && Book is { } book)
            {
                var row = book.Chapters.FirstOrDefault(chapter => chapter.Index == index);
                ChaptersGrid.SelectedItem = row;
                if (row is not null)
                {
                    ChaptersGrid.ScrollIntoView(row);
                }
            }

            if (!string.IsNullOrEmpty(message))
            {
                StatusText = message;
                StatusTextBlock.Text = message;
            }
        }

        private void DocumentsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            DocumentText.Text = DocumentsList.SelectedItem is string name
                && Book is not null
                && Book.Documents.TryGetValue(name, out var text)
                    ? text
                    : string.Empty;
        }
    }
}
