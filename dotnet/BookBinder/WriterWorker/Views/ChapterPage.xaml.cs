using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Shows the segments of one chapter and the assembled chapter text; double-clicking a
    /// segment opens the <see cref="SegmentPage"/> tab, and right-clicking one offers the writer
    /// commands - enrich and write the segment, review the chapter, edit the segment text and
    /// publish the book. The page is filled from <see cref="Chapter"/>, which the parser produced.
    /// </summary>
    public partial class ChapterPage : UserControl, IBookPage
    {
        private readonly IBookPageHost? _host;

        public ChapterPage()
        {
            InitializeComponent();
            BookTheme.Ensure(this);
        }

        public ChapterPage(Chapter chapter, string? bookTitle = null, IBookPageHost? host = null)
            : this()
        {
            _host = host;
            Load(chapter, bookTitle);
        }

        public Chapter? Chapter { get; private set; }

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Chapter";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        /// <summary>Stage the chapter has reached in the pipeline, shown beside the kind badge.</summary>
        public string HeaderStage { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public string Directory { get; private set; } = string.Empty;

        private void Load(Chapter chapter, string? bookTitle)
        {
            Chapter = chapter;
            ChapterTextBox.Text = chapter.Body ?? string.Empty;

            HeaderTitle = FirstNonEmpty(chapter.Title, chapter.Name, $"Chapter {chapter.Index}");
            HeaderSubtitle = JoinParts(
                bookTitle,
                $"Chapter {chapter.Index}",
                chapter.Name,
                chapter.State,
                chapter.Status);
            StatusText = chapter.Segments.Count == 0
                ? "This chapter has no segments."
                : "Double-click a segment to read its text.";
            Directory = chapter.FolderPath ?? string.Empty;
            CreatedBy = BookMeta.Text(chapter.CreatedBy);
            CreatedOn = BookMeta.Date(chapter.CreatedOn, chapter.FolderPath);

            AddTextTab("Context", chapter.Context);
            AddTextTab("Draft", chapter.Draft);

            UpdateStats();

            DataContext = null;
            DataContext = this;

            _host?.UpdatePageTitle(this, HeaderTitle);
        }

        private void AddTextTab(string header, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            ChapterTabs.Items.Add(TextTab.Create(this, header, text));
        }

        private static string FirstNonEmpty(params string?[] values)
            => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

        private static string JoinParts(params string?[] parts)
            => string.Join("  ·  ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));

        /// <summary>Refreshes the counts of the header from the segments the grid lists.</summary>
        private void UpdateStats()
        {
            if (Chapter is not { } chapter)
            {
                return;
            }

            var words = chapter.Segments.Count > 0
                ? chapter.Segments.Sum(segment => segment.WordCount)
                : chapter.WordCount;

            HeaderStage = BookStage.Of(chapter);

            HeaderStats = JoinParts(
                $"{chapter.Segments.Count} segment(s)",
                $"{words:N0} words",
                chapter.WordTarget > 0 ? $"target {chapter.WordTarget:N0}" : null,
                chapter.CompletedDate is null ? null : $"completed {chapter.CompletedDate}");
        }

        /// <summary>The segment the commands of the context menu act on.</summary>
        private Segment? SelectedSegment => SegmentsGrid.SelectedItem as Segment;

        /// <summary>Copies the folder of the selected segment, relative to the workspace.</summary>
        private void RelativePath_Click(object sender, RoutedEventArgs e)
            => _host?.CopyRelativePath(SelectedSegment?.FolderPath);

        /// <summary>Selects the segment that was right-clicked, so the menu acts on it.</summary>
        private void SegmentsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(SegmentsGrid, (DependencyObject)e.OriginalSource) is DataGridRow row)
            {
                row.IsSelected = true;
                SegmentsGrid.SelectedItem = row.Item;
            }
        }

        private void SegmentsGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var hasSegment = SelectedSegment is not null;
            var canRun = _host is not null;
            var hasChapter = canRun && TryChapterTarget(out _, out _);

            // The segment commands need a segment, review and publish only need the chapter.
            EnrichMenuItem.IsEnabled = canRun && hasSegment;
            WriteMenuItem.IsEnabled = canRun && hasSegment;
            EditMenuItem.IsEnabled = hasSegment;
            ReviewMenuItem.IsEnabled = hasChapter;
            PublishMenuItem.IsEnabled = hasChapter;
        }

        private async void Enrich_Click(object sender, RoutedEventArgs e)
        {
            if (!TryCommandTarget(out var bookFolder, out var chapterIndex, out var segmentIndex))
            {
                return;
            }

            StatusText = $"Enriching segment {chapterIndex}.{segmentIndex}…";
            RefreshBindings();

            var segment = SelectedSegment;
            var exitCode = await _host!.RunWriterCommandAsync(
                bookFolder,
                "enrich",
                $"{chapterIndex}.{segmentIndex}",
                "Enrich Segment",
                "Enriching");

            StatusText = exitCode == 0
                ? $"Segment {chapterIndex}.{segmentIndex} enriched."
                : $"Segment {chapterIndex}.{segmentIndex} enrichment failed.";

            RefreshSegment(segment);
        }

        private async void Write_Click(object sender, RoutedEventArgs e)
        {
            if (!TryCommandTarget(out var bookFolder, out var chapterIndex, out var segmentIndex))
            {
                return;
            }

            StatusText = $"Writing segment {chapterIndex}.{segmentIndex}…";
            RefreshBindings();

            var segment = SelectedSegment;
            var exitCode = await _host!.RunWriterCommandAsync(
                bookFolder,
                "write",
                $"chapter {chapterIndex} segment {segmentIndex}",
                "Write Segment",
                "Writing");

            StatusText = exitCode == 0
                ? $"Segment {chapterIndex}.{segmentIndex} written."
                : $"Segment {chapterIndex}.{segmentIndex} write failed.";

            RefreshSegment(segment);
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedSegment is not { } segment)
            {
                StatusText = "Select a segment first.";
                RefreshBindings();
                return;
            }

            var savePath = segment.FolderPath is { Length: > 0 } folder
                ? Path.Combine(folder, "editor", "segment.md")
                : null;

            var window = new SegmentEditWindow(
                segment.EditorText ?? segment.Body,
                savePath,
                FirstNonEmpty(segment.Title, segment.Name, $"Segment {segment.Index}"))
            {
                Owner = Window.GetWindow(this),
            };

            if (window.ShowDialog() == true && savePath is not null)
            {
                segment.EditorText = File.ReadAllText(savePath);
                StatusText = $"Segment {segment.Index} saved.";
                RefreshSegment(segment);
            }
        }

        private async void Review_Click(object sender, RoutedEventArgs e)
        {
            if (!TryChapterCommand(out var bookFolder, out var chapterIndex))
            {
                return;
            }

            // A selected segment narrows the review to that segment; without one the whole chapter
            // is reviewed, which is what the verb does when it is given only a chapter number.
            var segment = SelectedSegment;
            var target = segment is null ? chapterIndex : $"{chapterIndex}.{segment.Index}";

            StatusText = segment is null
                ? $"Reviewing chapter {chapterIndex}…"
                : $"Reviewing segment {chapterIndex}.{segment.Index}…";
            RefreshBindings();

            var exitCode = await _host!.RunWriterCommandAsync(
                bookFolder,
                "review",
                target,
                "Review Chapter",
                "Reviewing");

            StatusText = exitCode == 0
                ? segment is null
                    ? $"Chapter {chapterIndex} reviewed."
                    : $"Segment {chapterIndex}.{segment.Index} reviewed."
                : segment is null
                    ? $"Chapter {chapterIndex} review failed."
                    : $"Segment {chapterIndex}.{segment.Index} review failed.";

            RefreshChapter();
        }

        private async void Publish_Click(object sender, RoutedEventArgs e)
        {
            if (!TryChapterCommand(out var bookFolder, out _))
            {
                return;
            }

            StatusText = "Publishing the book…";
            RefreshBindings();

            var exitCode = await _host!.RunWriterCommandAsync(
                bookFolder,
                "publish",
                null,
                "Publish Book",
                "Publishing");

            StatusText = exitCode == 0 ? "Book published." : "Publishing failed.";
            RefreshBindings();
        }

        /// <summary>
        /// Book folder and chapter index the chapter commands act on. The writer scripts take the
        /// book and resolve its stages themselves, so the folder the chapters folder sits in is
        /// enough: <c>chapters/3</c> is chapter 3 of the book whose stage folder holds <c>chapters</c>.
        /// </summary>
        private bool TryChapterTarget(out string bookFolder, out string chapterIndex)
        {
            bookFolder = string.Empty;
            chapterIndex = string.Empty;

            var chapterFolder = Chapter?.FolderPath;
            if (string.IsNullOrWhiteSpace(chapterFolder))
            {
                chapterFolder = Chapter?.Segments
                    .Select(segment => segment.FolderPath)
                    .FirstOrDefault(folder => folder is { Length: > 0 }) is { } segmentFolder
                    ? Path.GetDirectoryName(segmentFolder)
                    : null;
            }

            var stageFolder = chapterFolder is null
                ? null
                : Path.GetDirectoryName(Path.GetDirectoryName(chapterFolder));

            if (string.IsNullOrWhiteSpace(chapterFolder) || string.IsNullOrWhiteSpace(stageFolder))
            {
                return false;
            }

            bookFolder = stageFolder;
            chapterIndex = Path.GetFileName(chapterFolder) is { Length: > 0 } folderName
                ? folderName
                : (Chapter?.Index ?? 0).ToString(CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>True when a command of the whole chapter can run here: there is a host and a folder.</summary>
        private bool TryChapterCommand(out string bookFolder, out string chapterIndex)
        {
            bookFolder = string.Empty;
            chapterIndex = string.Empty;

            if (_host is null)
            {
                StatusText = "No writer host is available here, so the writer commands are disabled.";
                RefreshBindings();
                return false;
            }

            if (!TryChapterTarget(out bookFolder, out chapterIndex))
            {
                StatusText = "This chapter has no folder, so it cannot be reviewed or published.";
                RefreshBindings();
                return false;
            }

            return true;
        }

        /// <summary>
        /// Book folder, chapter index and segment index of the segment the segment commands act on.
        /// </summary>
        private bool TryCommandTarget(out string bookFolder, out string chapterIndex, out int segmentIndex)
        {
            bookFolder = string.Empty;
            chapterIndex = string.Empty;
            segmentIndex = SelectedSegment?.Index ?? 0;

            if (_host is null)
            {
                StatusText = "No writer host is available here, so the writer commands are disabled.";
                RefreshBindings();
                return false;
            }

            if (SelectedSegment is null)
            {
                StatusText = "Select a segment first.";
                RefreshBindings();
                return false;
            }

            if (!TryChapterTarget(out bookFolder, out chapterIndex))
            {
                StatusText = "This segment has no folder, so it cannot be enriched or written.";
                RefreshBindings();
                return false;
            }

            return true;
        }

        /// <summary>Re-reads the text files of <paramref name="segment"/> and shows them in the grid.</summary>
        private void RefreshSegment(Segment? segment)
        {
            if (segment?.FolderPath is { Length: > 0 } folder && System.IO.Directory.Exists(folder))
            {
                segment.LatestText = ReadExisting(Path.Combine(folder, "latest", "segment.md")) ?? segment.LatestText;
                segment.EditorText = ReadExisting(Path.Combine(folder, "editor", "segment.md")) ?? segment.EditorText;
                segment.WriterText = ReadExisting(Path.Combine(folder, "writer", "segment.md")) ?? segment.WriterText;
                segment.TranslatedText = ReadExisting(Path.Combine(folder, "translator", "segment.md")) ?? segment.TranslatedText;

                segment.Body = FirstNonEmpty(segment.LatestText, segment.EditorText, segment.WriterText, segment.TranslatedText);
                segment.WordCount = CountWords(segment.Body);
            }

            UpdateStats();
            RefreshBindings();
        }

        /// <summary>
        /// Rebinds the page after a command. Resetting the context rebuilds the item source of the
        /// grid, so the segment the user selected and the open tab are put back: a command must not
        /// cost the selection the next command needs.
        /// </summary>
        private void RefreshBindings()
        {
            var selected = SelectedSegment;
            var tab = ChapterTabs.SelectedIndex;

            DataContext = null;
            DataContext = this;

            if (selected is not null)
            {
                SegmentsGrid.SelectedItem = selected;
                SegmentsGrid.ScrollIntoView(selected);
            }

            if (tab >= 0 && tab < ChapterTabs.Items.Count)
            {
                ChapterTabs.SelectedIndex = tab;
            }
        }

        /// <summary>
        /// The header refresh reads the chapter text and its segments again, for files the writer
        /// scripts changed while the page was open.
        /// </summary>
        private void Header_RefreshRequested(object sender, RoutedEventArgs e)
        {
            StatusText = "Chapter re-read from disk.";
            RefreshChapter();
        }

        /// <summary>
        /// Re-reads the chapter text and every segment of the chapter, for a command that rewrites
        /// them all - the review step does. The grid and the header counts follow the workspace.
        /// </summary>
        private void RefreshChapter()
        {
            if (Chapter is { } chapter)
            {
                try
                {
                    if (chapter.FolderPath is { Length: > 0 } folder)
                    {
                        var markdown = Path.Combine(folder, "chapter.md");
                        if (File.Exists(markdown))
                        {
                            chapter.Body = File.ReadAllText(markdown);
                            ChapterTextBox.Text = chapter.Body;
                        }
                    }

                    SegmentReloader.Reload(chapter.Segments);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or InvalidOperationException
                    or NotSupportedException
                    or ArgumentException
                    or JsonException)
                {
                    StatusText = exception.Message;
                }
            }

            UpdateStats();
            RefreshBindings();
        }

        private static string? ReadExisting(string path)
            => File.Exists(path) ? File.ReadAllText(path) : null;

        private static int CountWords(string? text)
            => string.IsNullOrWhiteSpace(text)
                ? 0
                : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

        private void SegmentsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || SegmentsGrid.SelectedItem is not Segment segment)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = FirstNonEmpty(segment.Title, segment.Name, $"Segment {segment.Index}"),
                Glyph = BookGlyphs.Segment,
                Key = segment.FolderPath is { Length: > 0 } directory
                    ? $"segment:{directory}"
                    : $"segment:{Directory}|{segment.Index}",
                Content = new SegmentPage(segment, HeaderTitle, _host),
            });
        }
    }
}
