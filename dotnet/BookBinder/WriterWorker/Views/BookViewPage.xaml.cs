using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WriterWorker.Assistant;
using WriterWorker.Configuration;
using WriterWorker.Ctl;
using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Shows the whole book assembled from the text of every segment in the folder picked by the
    /// content-source dropdown (latest, editor, translator or writer — see <see cref="ContentSource"/>),
    /// falling back to the chapter text when no segment has content. The page reads the workspace
    /// through <see cref="BookParsers"/> and then works only with <see cref="Book"/>, so the
    /// reader, the status bar and the PDF export all see the same model. The reader is filled
    /// section by section - one <see cref="Section"/> per segment, tagged with the
    /// <see cref="SectionTag"/> that identifies the segment - and is shown in a RichTextBox with a
    /// Word-style formatting toolbar; the section holding the caret is tinted and its tag is shown
    /// in the status bar, and the result can be exported to an <c>.rtf</c> or <c>.pdf</c> file.
    /// <para>
    /// The page serves both editions of a book: <see cref="PipelineBookViewPage"/> shows the working
    /// copy, which can be edited and whose sections can be saved, refreshed, rephrased, translated
    /// and rewritten, while <see cref="PublishedBookViewPage"/> shows a finished edition read-only.
    /// The header badge and the status bar name the edition the text came from.
    /// </para>
    /// <para>
    /// Binding the book writes <c>{bookname}.rtf</c> into the folder the text was read from - the
    /// pipeline folder of a working copy, the version folder of a published edition - and the Save
    /// button writes it again whenever the reader has been changed.
    /// </para>
    /// </summary>
    public partial class BookViewPage : UserControl, IBookPage, INotifyPropertyChanged
    {
        private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

        private Func<Book>? _loadBook;
        private string _folderPath = string.Empty;
        private string _displayName = string.Empty;
        private string _bindingPath = string.Empty;
        private Book? _book;
        private string _statusText = string.Empty;
        private string _editStatus = string.Empty;
        private bool _documentLoaded;
        private bool _edited;
        private bool _exporting;
        private Section? _focusedSection;
        private Brush? _sectionFocusBrush;
        private bool _highlighting;
        private Section? _contextSection;

        public BookViewPage()
        {
            InitializeComponent();
            ContentSourceBox.ItemsSource = ContentSource.Options;
            ContentSourceBox.SelectedItem = ContentSource.Selected;
            BookTheme.Ensure(this);
            _statsTimer.Tick += (_, _) =>
            {
                _statsTimer.Stop();
                UpdateEditStatus();
            };
        }

        public BookViewPage(string bookFolder)
            : this()
        {
            // A profile that travelled with the book - the copy inside a published edition, or one
            // shared with a printer - still names the folder the content is printed from.
            var folder = BookProfile.ContentFolderOf(bookFolder) ?? bookFolder;

            Load(
                () => BookParsers.Parse(folder),
                folder,
                Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)));
        }

        /// <summary>
        /// Shows a book that was already parsed, for example a published edition read through
        /// <see cref="BookParsers"/>. The page works only with <see cref="Book"/>.
        /// </summary>
        public BookViewPage(Book book, string bookFolder)
            : this()
        {
            ArgumentNullException.ThrowIfNull(book);
            Load(
                () => book,
                bookFolder,
                book.Title ?? Path.GetFileName(bookFolder.TrimEnd(Path.DirectorySeparatorChar)));
        }

        public Book? Book => _book;

        /// <summary>The document shown in the reader, i.e. what the exporters write out.</summary>
        public FlowDocument Document => BookReader.Document;

        /// <summary>Sections of the reader - one per segment - in reading order.</summary>
        public IEnumerable<Section> Sections => BookReader.Document.Blocks.OfType<Section>();

        /// <summary>The reader section tagged <paramref name="tag"/>, or null when the book has none.</summary>
        public Section? FindSection(string tag)
            => Sections.FirstOrDefault(section => string.Equals(
                SectionTagOf(section)?.Identifier,
                tag,
                StringComparison.Ordinal));

        /// <summary>Section the caret is in, or null while it sits outside a segment.</summary>
        public Section? FocusedSection => _focusedSection;

        /// <summary>Tag of <see cref="FocusedSection"/>, or null while the caret sits outside a segment.</summary>
        public SectionTag? FocusedSectionTag => SectionTagOf(_focusedSection);

        /// <summary>Identifier of <see cref="FocusedSectionTag"/>, empty while the caret sits outside a segment.</summary>
        public string SectionIdentifier => FocusedSectionTag?.Identifier ?? string.Empty;

        /// <summary>Tag carried by a reader section, or null when the section was not built from a book.</summary>
        public static SectionTag? SectionTagOf(Section? section) => section?.Tag as SectionTag;

        public string HeaderTitle { get; private set; } = string.Empty;

        string IBookPage.Title => HeaderTitle;

        /// <summary>
        /// True when the page shows a book the user may change. A published edition is finished,
        /// so its reader is read-only and the commands that write are not offered.
        /// </summary>
        protected virtual bool IsEditableEdition => _book?.Source != BookSource.Published;

        /// <summary>True when the reader is shown read-only; the reader binds its IsReadOnly to it.</summary>
        public bool IsReaderReadOnly => !IsEditableEdition;

        /// <summary>Collapsed on a read-only edition, where the formatting commands do nothing.</summary>
        public Visibility FormattingToolbarVisibility
            => IsEditableEdition ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Kind of page, shown in the header badge, naming the edition.</summary>
        public virtual string WindowTitle
            => IsEditableEdition ? "Book · Pipeline" : "Book · Published edition";

        /// <summary>Edition the text was read from, shown as a badge in the status bar.</summary>
        public string EditionText => IsEditableEdition
            ? "Pipeline"
            : _book?.Version is { Length: > 0 } version ? $"Published v{version}" : "Published";

        public string CreatedBy { get; private set; } = BookMeta.Unknown;

        public string CreatedOn { get; private set; } = BookMeta.Unknown;

        public string HeaderSubtitle { get; private set; } = string.Empty;

        public string HeaderStats { get; private set; } = string.Empty;

        public string StatusText
        {
            get => _statusText;
            private set
            {
                if (_statusText == value)
                {
                    return;
                }

                _statusText = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Live word count of the edited document, shown in the middle of the status bar.</summary>
        public string EditStatus
        {
            get => _editStatus;
            private set
            {
                if (_editStatus == value)
                {
                    return;
                }

                _editStatus = value;
                OnPropertyChanged();
            }
        }

        public string FolderPath => _folderPath;

        /// <summary>
        /// File the binding of the book is written to: <c>{bookname}.rtf</c> in the folder the book
        /// was read from - the pipeline folder of a working copy, the version folder of a published
        /// edition. Empty when the book has no folder a binding may be written to.
        /// </summary>
        public string BindingPath => _bindingPath;

        /// <summary>True while the reader holds changes the binding file does not have yet.</summary>
        public bool IsBindingDirty => _edited && _bindingPath.Length > 0;

        /// <summary>The Save button appears once the reader has been changed.</summary>
        public Visibility BindingSaveVisibility => IsBindingDirty ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        /// <summary>The text of the reader: reviewed segments first, then the chapter text.</summary>
        public string AssembledText { get; private set; } = string.Empty;

        private void Load(Func<Book> loadBook, string bookFolder, string? displayName)
        {
            _loadBook = loadBook;
            _folderPath = bookFolder;
            _displayName = displayName ?? bookFolder;

            // Parsing stays with the loader; the page itself only sees the book model.
            _book = loadBook();
            _bindingPath = BindingPathOf(_book, bookFolder);

            // A finished edition holds one text per segment, so the content-source dropdown would
            // only reload the same text; it is left out of the toolbar.
            ContentSourceBox.Visibility = IsEditableEdition ? Visibility.Visible : Visibility.Collapsed;

            var segmentTexts = _book.Chapters
                .SelectMany(chapter => chapter.Segments)
                .Select(segment => segment.Body)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToList();

            var useSegments = segmentTexts.Count > 0;
            var document = BuildReaderDocument(_book, useSegments);
            document.PageWidth = double.NaN;

            BookReader.Document = document;
            AssembledText = PdfExport.PlainText(document);

            ClearSectionHighlight();
            _focusedSection = null;
            OnPropertyChanged(nameof(FocusedSection));
            OnPropertyChanged(nameof(FocusedSectionTag));
            OnPropertyChanged(nameof(SectionIdentifier));

            HeaderTitle = _book.Title ?? _displayName;
            HeaderSubtitle = JoinParts(_book.Name, _book.Language, _book.Form);
            HeaderStats = JoinParts(
                $"{_book.Chapters.Count} chapter(s)",
                $"{_book.WordCount:N0} words",
                useSegments
                    ? $"{segmentTexts.Count} segment(s) with text"
                    : $"{_book.CompletedChapterCount} completed chapter(s)");
            var stage = string.IsNullOrWhiteSpace(_book.Stage) ? null : _book.Stage;
            StatusText = useSegments
                ? stage is null
                    ? $"{EditionText} · assembled from segment text: {segmentTexts.Count} segment(s)."
                    : $"{EditionText} · assembled from segment text: {segmentTexts.Count} segment(s) at the {stage} stage."
                : $"{EditionText} · no segment text found; showing the chapter text.";
            CreatedBy = BookMeta.Text(_book.Author);
            CreatedOn = BookMeta.Date(_book.CreatedOn, bookFolder);

            _documentLoaded = true;
            SetEdited(false);
            UpdateEditStatus();

            // Binding the book writes it next to its content, so the folder always holds the RTF of
            // the text the reader shows; edits are written over it with the Save button.
            if (_bindingPath.Length > 0 && WriteBinding(report: false))
            {
                StatusText += $" Binding written to {Path.GetFileName(_bindingPath)}.";
            }

            OnPropertyChanged(nameof(BindingPath));
            DataContext = null;
            DataContext = this;
        }

        private void ContentSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ContentSourceBox.SelectedItem is not string source
                || string.Equals(source, ContentSource.Selected, StringComparison.Ordinal))
            {
                return;
            }

            if (_edited
                && MessageBox.Show(
                    Window.GetWindow(this),
                    "Loading the text from another content source discards your edits. Continue?",
                    "Content source",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                ContentSourceBox.SelectedItem = ContentSource.Selected;
                return;
            }

            ContentSource.Selected = source;

            if (_loadBook is not null)
            {
                Load(_loadBook, _folderPath, _displayName);
            }
        }

        private void BookReader_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Tinting the focused section is a formatting change, which the reader also reports
            // as a text change; it is not an edit of the book.
            if (!_documentLoaded || _highlighting)
            {
                return;
            }

            SetEdited(true);
            _statsTimer.Stop();
            _statsTimer.Start();
        }

        /// <summary>Sets the edited mark and keeps the Save button and the status bar in step.</summary>
        private void SetEdited(bool edited)
        {
            if (_edited == edited)
            {
                return;
            }

            _edited = edited;
            OnPropertyChanged(nameof(IsBindingDirty));
            OnPropertyChanged(nameof(BindingSaveVisibility));
        }

        private void BookReader_SelectionChanged(object sender, RoutedEventArgs e) => UpdateFocusedSection();

        /// <summary>
        /// Tints the section the caret is in, so the segment being read or edited stands out, and
        /// reports its tag in the status bar. The tint belongs to the reader only: the exporters
        /// take it off while they write the document out.
        /// </summary>
        private void UpdateFocusedSection()
        {
            var section = SectionAtCaret();
            if (ReferenceEquals(section, _focusedSection))
            {
                return;
            }

            _highlighting = true;
            try
            {
                if (_focusedSection is not null)
                {
                    _focusedSection.Background = null;
                }

                _focusedSection = section;

                if (_focusedSection is not null)
                {
                    _focusedSection.Background = SectionFocusBrush;
                }
            }
            finally
            {
                _highlighting = false;
            }

            OnPropertyChanged(nameof(FocusedSection));
            OnPropertyChanged(nameof(FocusedSectionTag));
            OnPropertyChanged(nameof(SectionIdentifier));
        }

        /// <summary>The section that holds the caret, or null when it sits in a heading or the title.</summary>
        private Section? SectionAtCaret() => SectionOf(BookReader.CaretPosition);

        /// <summary>The section under <paramref name="point"/>, or null when the point is not in one.</summary>
        private Section? SectionAt(Point point)
            => SectionOf(BookReader.GetPositionFromPoint(point, snapToText: true));

        private static Section? SectionOf(TextPointer? position)
        {
            DependencyObject? current = position?.Parent;

            while (current is not null)
            {
                if (current is Section section)
                {
                    return section;
                }

                current = current is FrameworkContentElement element ? element.Parent : null;
            }

            return null;
        }

        /// <summary>Removes the focus tint, so an export never writes it into the file.</summary>
        private void ClearSectionHighlight()
        {
            if (_focusedSection is null)
            {
                return;
            }

            _highlighting = true;
            try
            {
                _focusedSection.Background = null;
            }
            finally
            {
                _highlighting = false;
            }
        }

        private void RestoreSectionHighlight()
        {
            if (_focusedSection is null)
            {
                return;
            }

            _highlighting = true;
            try
            {
                _focusedSection.Background = SectionFocusBrush;
            }
            finally
            {
                _highlighting = false;
            }
        }

        /// <summary>
        /// Offers the section commands only over a segment: the menu is suppressed on the title and
        /// the chapter headings, and each command is enabled for what the section can do.
        /// </summary>
        private void BookReader_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var section = e.CursorLeft < 0
                ? SectionAtCaret()
                : SectionAt(new Point(e.CursorLeft, e.CursorTop));

            _contextSection = section;
            if (section is null)
            {
                e.Handled = true;
                return;
            }

            // Only a segment of a working copy has a folder the commands may read and write.
            var canWrite = IsEditableEdition
                && SectionTagOf(section)?.Segment is { FolderPath: { Length: > 0 } folder }
                && Directory.Exists(folder);

            ConfigureContextMenu(canWrite);
        }

        /// <summary>
        /// Enables the commands of the open section menu. Text that changes the section in the
        /// reader is offered while the edition is editable; the commands that touch the workspace
        /// also need the segment folder. A read-only edition keeps only the commands that read or
        /// copy text.
        /// </summary>
        protected virtual void ConfigureContextMenu(bool canWrite)
        {
            var canEdit = IsEditableEdition;

            RephraseItem.IsEnabled = canEdit;
            TranslateItem.IsEnabled = canEdit;
            SaveSectionItem.IsEnabled = canWrite;
            RefreshSectionItem.IsEnabled = canWrite;
            RewriteItem.IsEnabled = canWrite;

            CutItem.IsEnabled = canEdit && ApplicationCommands.Cut.CanExecute(null, BookReader);
            CopyItem.IsEnabled = ApplicationCommands.Copy.CanExecute(null, BookReader);
            PasteItem.IsEnabled = canEdit && ApplicationCommands.Paste.CanExecute(null, BookReader);

            // A read-only edition has nothing to write, so the groups that write are taken out
            // instead of being shown disabled.
            var writing = canEdit ? Visibility.Visible : Visibility.Collapsed;
            RephraseItem.Visibility = writing;
            TranslateItem.Visibility = writing;
            SaveSectionItem.Visibility = writing;
            RefreshSectionItem.Visibility = writing;
            RewriteItem.Visibility = writing;
            CutItem.Visibility = writing;
            PasteItem.Visibility = writing;
            WriteSeparator.Visibility = writing;
        }

        /// <summary>The section the open context menu belongs to.</summary>
        private Section? ContextSection => _contextSection ?? SectionAtCaret();

        private void Rephrase_Click(object sender, RoutedEventArgs e)
            => RunAssistant(
                "Rephrase",
                "Rephrase the following passage. Keep the meaning, the tone and the approximate length, "
                + "keep the language it is written in, and reply with the rephrased text only.");

        private void Translate_Click(object sender, RoutedEventArgs e)
        {
            var target = string.IsNullOrWhiteSpace(_book?.Language) ? "English" : _book!.Language!;
            RunAssistant(
                "Translate",
                $"Translate the following passage into {target}. Keep the paragraph breaks and reply "
                + "with the translation only.");
        }

        /// <summary>
        /// Asks the assistant model about the section and, when the user applies the answer, puts
        /// that text in the section. The model is the one chosen in the assistant pane.
        /// </summary>
        private void RunAssistant(string operation, string instruction)
        {
            if (ContextSection is not { } section)
            {
                return;
            }

            if (!IsEditableEdition)
            {
                StatusText = $"This edition is read-only; {operation} is not available.";
                return;
            }

            if (string.IsNullOrWhiteSpace(ChatAssistantSettings.Load().Model))
            {
                StatusText = $"Choose a model in the assistant pane before using {operation}.";
                return;
            }

            var window = new SectionAiWindow(
                operation,
                SectionTagOf(section)?.Identifier ?? string.Empty,
                SectionText(section),
                instruction)
            {
                Owner = Window.GetWindow(this),
            };

            if (window.ShowDialog() != true)
            {
                return;
            }

            ReplaceSectionText(section, window.ResultText);
            StatusText = $"{operation} applied to {SectionTagOf(section)?.Identifier}.";
        }

        /// <summary>Writes the section text to the editor stage of its segment, like the segment editor does.</summary>
        private void SaveSection_Click(object sender, RoutedEventArgs e)
        {
            if (ContextSection is not { } section
                || SectionTagOf(section) is not { Segment: { } segment })
            {
                return;
            }

            if (!IsEditableEdition)
            {
                StatusText = "This edition is read-only; the section cannot be saved over it.";
                return;
            }

            if (segment.FolderPath is not { Length: > 0 } folder)
            {
                StatusText = "This segment has no folder, so it cannot be saved.";
                return;
            }

            var path = Path.Combine(folder, "editor", "segment.md");
            var text = SectionText(section);
            if (!text.EndsWith('\n'))
            {
                text += Environment.NewLine;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                segment.EditorText = text;
                StatusText = $"Saved {path}";
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                StatusText = "Save failed";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The section could not be saved.\n\n{exception.Message}",
                    "Save section",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>Re-reads the segment from disk and refills the section with what the workspace holds now.</summary>
        private void RefreshSection_Click(object sender, RoutedEventArgs e)
        {
            if (ContextSection is not { } section
                || SectionTagOf(section) is not { Segment: { } segment })
            {
                return;
            }

            if (!IsEditableEdition)
            {
                StatusText = "This edition is read-only; the section cannot be refreshed.";
                return;
            }

            try
            {
                if (!SegmentReloader.Reload(segment))
                {
                    StatusText = "The segment folder could not be read again.";
                    return;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                StatusText = "Refresh failed";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"The segment could not be read again.\n\n{exception.Message}",
                    "Refresh section",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            var text = segment.Body ?? string.Empty;
            if (!string.Equals(SectionText(section), text.TrimEnd(), StringComparison.Ordinal))
            {
                ReplaceSectionText(section, text);
            }

            StatusText = $"Refreshed {SectionTagOf(section)?.Identifier}.";
        }

        private void Cut_Click(object sender, RoutedEventArgs e)
            => ApplicationCommands.Cut.Execute(null, BookReader);

        private void Copy_Click(object sender, RoutedEventArgs e)
            => ApplicationCommands.Copy.Execute(null, BookReader);

        private void Paste_Click(object sender, RoutedEventArgs e)
            => ApplicationCommands.Paste.Execute(null, BookReader);

        private void CountWords_Click(object sender, RoutedEventArgs e)
        {
            if (ContextSection is not { } section)
            {
                return;
            }

            var text = SectionText(section);
            StatusText = $"{SectionTagOf(section)?.Identifier}: {CountWords(text):N0} words, {text.Length:N0} characters.";
        }

        /// <summary>Runs the writer pipeline for the segment again and refills its section with the new text.</summary>
        private async void Rewrite_Click(object sender, RoutedEventArgs e)
        {
            if (ContextSection is not { } section
                || SectionTagOf(section) is not { Segment: { } segment, Chapter: { } chapter })
            {
                return;
            }

            if (!IsEditableEdition)
            {
                StatusText = "This edition is read-only; ReWrite runs on the pipeline book.";
                return;
            }

            if (Window.GetWindow(this) is not IBookPageHost host)
            {
                StatusText = "ReWrite needs the writer command line of the book browser.";
                return;
            }

            var chapterIndex = chapter.Index;
            var segmentIndex = segment.Index;
            StatusText = $"Rewriting segment {chapterIndex}.{segmentIndex}…";

            var exitCode = await host.RunWriterCommandAsync(
                FolderPath,
                "write",
                $"chapter {chapterIndex} segment {segmentIndex}",
                "Rewrite Segment",
                "Rewriting");

            if (exitCode != 0)
            {
                StatusText = $"Rewriting segment {chapterIndex}.{segmentIndex} failed.";
                return;
            }

            try
            {
                SegmentReloader.Reload(segment);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                StatusText = $"Rewritten, but the segment could not be read again: {exception.Message}";
                return;
            }

            ReplaceSectionText(section, segment.Body);
            StatusText = $"Segment {chapterIndex}.{segmentIndex} rewritten.";
        }

        /// <summary>Plain text of a section, as the section commands read and write it.</summary>
        private static string SectionText(Section section)
            => new TextRange(section.ContentStart, section.ContentEnd).Text.TrimEnd();

        /// <summary>Refills a section from markdown and keeps the caret, and the status tag, in it.</summary>
        private void ReplaceSectionText(Section section, string? text)
        {
            section.Blocks.Clear();
            MarkdownFlow.Append(section.Blocks, text);
            BookReader.CaretPosition = section.ContentStart;
        }

        private void UpdateEditStatus()
        {
            var words = CountWords(PdfExport.PlainText(BookReader.Document));
            EditStatus = _edited ? $"Edited · {words:N0} words" : $"{words:N0} words";
        }

        private static int CountWords(string text)
        {
            var count = 0;
            var inWord = false;

            foreach (var character in text)
            {
                if (char.IsWhiteSpace(character))
                {
                    inWord = false;
                }
                else if (!inWord)
                {
                    inWord = true;
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Fills the reader section by section: the title and the chapter headings are plain blocks,
        /// and every segment is a <see cref="Section"/> of its own, tagged with the
        /// <see cref="SectionTag"/> that identifies it so the segment can be found again in the
        /// edited document. A book without segment text falls back to one section per chapter.
        /// </summary>
        private FlowDocument BuildReaderDocument(Book book, bool useSegments)
        {
            var document = MarkdownFlow.CreateDocument();

            if (!string.IsNullOrWhiteSpace(book.Title))
            {
                MarkdownFlow.Append(document.Blocks, "# " + book.Title);
            }

            foreach (var chapter in book.Chapters)
            {
                if (useSegments)
                {
                    AppendSegmentSections(document.Blocks, book, chapter);
                }
                else
                {
                    AppendChapterSection(document.Blocks, book, chapter);
                }
            }

            return document;
        }

        private void AppendSegmentSections(BlockCollection blocks, Book book, Chapter chapter)
        {
            var segments = chapter.Segments
                .Where(segment => !string.IsNullOrWhiteSpace(segment.Body))
                .ToList();
            if (segments.Count == 0)
            {
                return;
            }

            MarkdownFlow.Append(blocks, ChapterHeading(chapter));

            foreach (var segment in segments)
            {
                blocks.Add(CreateSection(book, chapter, segment));
            }
        }

        private void AppendChapterSection(BlockCollection blocks, Book book, Chapter chapter)
        {
            if (string.IsNullOrWhiteSpace(chapter.Body))
            {
                return;
            }

            MarkdownFlow.Append(blocks, ChapterHeading(chapter));
            blocks.Add(CreateSection(book, chapter, null));
        }

        /// <summary>One container of the reader: the text of a segment under the tag that identifies it.</summary>
        private Section CreateSection(Book book, Chapter chapter, Segment? segment)
        {
            var section = new Section
            {
                Tag = SectionTag.For(book, chapter, segment),
                BorderBrush = SectionBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 8),
            };

            MarkdownFlow.Append(section.Blocks, segment?.Body ?? chapter.Body);
            return section;
        }

        private static string ChapterHeading(Chapter chapter)
        {
            var name = FirstNonEmpty(chapter.Title, chapter.Name);
            return name.Length == 0
                ? $"## Chapter {chapter.Index}"
                : $"## Chapter {chapter.Index}: {name}";
        }

        /// <summary>
        /// Binding file of the book: <c>{bookname}.rtf</c> in the folder the book was read from.
        /// Only a bound book has one - the pipeline folder of a working copy or the version folder
        /// of a published edition; a plan has no content to bind, and a missing folder cannot hold
        /// the file. Empty when there is nowhere to write it.
        /// </summary>
        public static string BindingPathOf(Book book, string folder)
        {
            ArgumentNullException.ThrowIfNull(book);

            if (book.Source is not (BookSource.Pipeline or BookSource.Published)
                || string.IsNullOrWhiteSpace(folder)
                || !Directory.Exists(folder))
            {
                return string.Empty;
            }

            var folderName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var name = Sanitize(FirstNonEmpty(book.Name, book.Title, folderName));
            return Path.Combine(folder, name + ".rtf");
        }

        /// <summary>
        /// Writes the reader to <see cref="BindingPath"/> and clears the edited mark, so the Save
        /// button goes away again. The focus tint is taken off first, because the RTF writer would
        /// otherwise put the highlight into the file. Returns false when the file could not be
        /// written; <paramref name="report"/> decides whether the user is told with a dialog or the
        /// status bar.
        /// </summary>
        private bool WriteBinding(bool report)
        {
            if (_bindingPath.Length == 0)
            {
                if (report)
                {
                    StatusText = "This book has no folder to keep its binding in.";
                }

                return false;
            }

            ClearSectionHighlight();
            try
            {
                RtfExport.Save(BookReader.Document, _bindingPath);
                SetEdited(false);
                UpdateEditStatus();
                return true;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                if (report)
                {
                    StatusText = "Save failed";
                    MessageBox.Show(
                        Window.GetWindow(this),
                        $"The binding could not be written.\n\n{exception.Message}",
                        "Save binding",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                else
                {
                    StatusText = $"The binding could not be written to {_bindingPath}: {exception.Message}";
                }

                return false;
            }
            finally
            {
                RestoreSectionHighlight();
            }
        }

        private void SaveBinding_Click(object sender, RoutedEventArgs e)
        {
            if (WriteBinding(report: true))
            {
                StatusText = $"Saved {_bindingPath}";
            }
        }

        /// <summary>Ctrl+S writes the binding, and is offered only while the reader has changes.</summary>
        private void SaveBindingCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e)
            => e.CanExecute = IsBindingDirty;

        private void SaveBindingCommand_Executed(object sender, ExecutedRoutedEventArgs e)
            => SaveBinding_Click(sender, e);

        private Brush SectionBorderBrush =>
            TryFindResource("PanelBorderBrush") as Brush ?? Brushes.LightGray;

        /// <summary>A light tint of the theme selection colour, so a selected run stays visible inside it.</summary>
        private Brush SectionFocusBrush => _sectionFocusBrush ??= ResolveSectionFocusBrush();

        private Brush ResolveSectionFocusBrush()
        {
            var color = (TryFindResource("SelectionBrush") as SolidColorBrush)?.Color
                ?? Color.FromRgb(0xAD, 0xD6, 0xFF);

            return new SolidColorBrush(Color.FromArgb(0x40, color.R, color.G, color.B));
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
                ClearSectionHighlight();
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
            finally
            {
                RestoreSectionHighlight();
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

            // An edited reader holds text the segments do not have, so it is exported as it is.
            var fromSegments = options.Layout == PdfLayout.ChapterPages && _book is not null && !_edited;

            _exporting = true;
            ShowProgress($"Generating {Path.GetFileName(path)}...");
            StatusText = $"Generating {Path.GetFileName(path)}...";
            Mouse.OverrideCursor = Cursors.Wait;

            try
            {
                ClearSectionHighlight();

                if (fromSegments)
                {
                    // The segment text is plain data, so the layout and rendering run off this thread.
                    var book = _book!;
                    var settings = options.Clone();
                    await Task.Run(() => PdfExport.Save(book, path, settings));
                }
                else
                {
                    // The reader's FlowDocument belongs to this thread, so it is rendered here.
                    // Yielding lets the progress bar paint before the rendering starts.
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
                RestoreSectionHighlight();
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
