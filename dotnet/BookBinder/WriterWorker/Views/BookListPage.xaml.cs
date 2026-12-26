using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Microsoft.Win32;

using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Parser.BacklogParser.Commands;
using WriterWorker.Parser.PipelineParser.Commands;
using WriterWorker.Parser.PublishedParser.Commands;
using WriterWorker.Themes;

namespace WriterWorker.Views
{
    /// <summary>
    /// Lists the books of a pipeline root (defaults to the pipeline folder of the current
    /// workspace) and opens the selected book in a <see cref="BookPage"/> tab, lists the books that
    /// are still only a plan in the backlog root, and lists the published editions of a published
    /// root and opens them in a <see cref="BookPipelinePage"/> tab. Right-clicking a row offers the
    /// same verbs the explorer menu offers over that kind of folder.
    /// </summary>
    public partial class BookListPage : UserControl, INotifyPropertyChanged, IBookPage
    {
        private readonly IBookPageHost? _host;
        private readonly BookReadCommand _reader = new();
        private readonly BacklogReadCommand _backlogReader = new();
        private readonly PublishedReadCommand _publishedReader = new();
        private string _rootFolderText = string.Empty;
        private string _backlogRootFolderText = string.Empty;
        private string _publishedRootFolderText = string.Empty;
        private string? _pipelineStatus;
        private string? _backlogStatus;
        private string? _publishedStatus;

        public BookListPage()
            : this(null, null)
        {
        }

        /// <param name="rootFolder">
        /// Folder of the main window. A book folder, a workspaces folder, or a pipeline, backlog or
        /// published folder are all accepted; when null the folders are located automatically.
        /// </param>
        /// <param name="host">Host that shows the book pages as tabs.</param>
        public BookListPage(string? rootFolder, IBookPageHost? host)
        {
            InitializeComponent();
            BookTheme.Ensure(this);
            _host = host;
            DataContext = this;

            _reader.BooksLoaded += (_, _) => UpdateTitle();
            _backlogReader.BooksLoaded += (_, _) => UpdateTitle();
            _publishedReader.EditionsLoaded += (_, _) => UpdateTitle();

            // The commands resolve the roots themselves (a selected book, a workspaces folder, a
            // pipeline/backlog/published folder, or the folder located automatically), so the page
            // only shows the folder that was actually read.
            _reader.Read(rootFolder);
            RootFolderText = _reader.RootFolder ?? rootFolder ?? string.Empty;

            _backlogReader.Read(rootFolder);
            BacklogRootFolderText = _backlogReader.RootFolder ?? string.Empty;

            // Every list is read from the folder the page was opened on - the workspace the
            // application started with - so no list ever locates a workspace of its own.
            _publishedReader.Read(rootFolder);
            PublishedRootFolderText = _publishedReader.RootFolder ?? string.Empty;
        }

        /// <summary>Reads the book plans of the pipeline root; the pipeline grid binds to it.</summary>
        public object Reader => _reader;

        /// <summary>Reads the plans of the backlog root; the backlog grid binds to it.</summary>
        public object BacklogReader => _backlogReader;

        /// <summary>Reads the editions of the published root; the published grid binds to it.</summary>
        public object PublishedReader => _publishedReader;

        public string TabTitle
        {
            get
            {
                var counts = new List<string>();
                if (_reader.BookCount > 0)
                {
                    counts.Add(_reader.BookCount.ToString(CultureInfo.InvariantCulture));
                }

                if (_backlogReader.BookCount > 0)
                {
                    counts.Add($"{_backlogReader.BookCount.ToString(CultureInfo.InvariantCulture)} backlog");
                }

                if (_publishedReader.EditionCount > 0)
                {
                    counts.Add($"{_publishedReader.EditionCount.ToString(CultureInfo.InvariantCulture)} published");
                }

                return counts.Count == 0 ? "Books" : $"Books ({string.Join(" + ", counts)})";
            }
        }

        string IBookPage.Title => TabTitle;

        public string HeaderTitle => TabTitle;

        /// <summary>Kind of page, shown in the header badge.</summary>
        public string WindowTitle => "Book List";

        /// <summary>The list itself is created by the current user when they open it.</summary>
        public string CreatedBy => BookMeta.CurrentUser;

        public string CreatedOn => BookMeta.FolderCreatedOn(RootFolderText);

        public string RootFolderText
        {
            get => _rootFolderText;
            set
            {
                if (string.Equals(_rootFolderText, value, StringComparison.Ordinal))
                {
                    return;
                }

                _rootFolderText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CreatedOn));
            }
        }

        /// <summary>Folder the backlog books are read from.</summary>
        public string BacklogRootFolderText
        {
            get => _backlogRootFolderText;
            set
            {
                if (string.Equals(_backlogRootFolderText, value, StringComparison.Ordinal))
                {
                    return;
                }

                _backlogRootFolderText = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Folder the published editions are read from.</summary>
        public string PublishedRootFolderText
        {
            get => _publishedRootFolderText;
            set
            {
                if (string.Equals(_publishedRootFolderText, value, StringComparison.Ordinal))
                {
                    return;
                }

                _publishedRootFolderText = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Status of the pipeline tab: the outcome of the last command, else the read status.</summary>
        public string PipelineStatus => _pipelineStatus ?? _reader.Status;

        /// <summary>Status of the backlog tab: the outcome of the last command, else the read status.</summary>
        public string BacklogStatus => _backlogStatus ?? _backlogReader.Status;

        /// <summary>Status of the published tab: the outcome of the last command, else the read status.</summary>
        public string PublishedStatus => _publishedStatus ?? _publishedReader.Status;

        private void UpdateTitle()
        {
            OnPropertyChanged(nameof(HeaderTitle));
            OnPropertyChanged(nameof(CreatedOn));
            OnPropertyChanged(nameof(PipelineStatus));
            OnPropertyChanged(nameof(BacklogStatus));
            OnPropertyChanged(nameof(PublishedStatus));
            _host?.UpdatePageTitle(this, TabTitle);
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select the pipeline folder",
                Multiselect = false,
                InitialDirectory = _reader.RootFolder ?? RootFolderText,
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            RootFolderText = dialog.FolderName;
            _pipelineStatus = null;
            _reader.Read(RootFolderText);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            _pipelineStatus = null;
            _reader.Read(RootFolderText);
        }

        /// <summary>The header refresh re-reads the three lists from the folders their tabs show.</summary>
        private void Header_RefreshRequested(object sender, RoutedEventArgs e)
        {
            Refresh_Click(sender, e);
            BacklogRefresh_Click(sender, e);
            PublishedRefresh_Click(sender, e);
        }

        /// <summary>
        /// Copies the folder of the row the menu was opened on, relative to the workspace. One handler
        /// serves the three grids because the item it acts on is the row the menu belongs to.
        /// </summary>
        private void RelativePath_Click(object sender, RoutedEventArgs e)
        {
            var grid = (sender as MenuItem)?.Parent as ContextMenu is { } menu
                ? menu.PlacementTarget as DataGrid
                : null;
            if (grid is null)
            {
                return;
            }

            var folder = grid.SelectedItem switch
            {
                BookListEntry book => book.FolderPath,
                PublishedListEntry edition => edition.FolderPath,
                _ => null,
            };

            _host?.CopyRelativePath(folder);
        }

        private void Open_Click(object sender, RoutedEventArgs e) => OpenSelectedBook();

        private void RootBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            _pipelineStatus = null;
            _reader.Read(RootFolderText);
            e.Handled = true;
        }

        private void BooksGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                OpenSelectedBook();
            }
        }

        private void OpenSelectedBook()
        {
            if (BooksGrid.SelectedItem is not BookListEntry book)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = book.DisplayName,
                Glyph = BookGlyphs.Book,
                Key = $"book:{book.FolderPath}",
                Content = new BookPage(book.FolderPath, _host),
            });
        }

        /// <summary>The pipeline book the commands of the context menu act on.</summary>
        private BookListEntry? SelectedPipelineBook => BooksGrid.SelectedItem as BookListEntry;

        /// <summary>Selects the row that was right-clicked, so the menu acts on it.</summary>
        private void BooksGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(BooksGrid, (DependencyObject)e.OriginalSource) is DataGridRow row)
            {
                row.IsSelected = true;
                BooksGrid.SelectedItem = row.Item;
            }
        }

        /// <summary>
        /// The pipeline verbs follow the explorer menu: a working copy is authored, enriched, written,
        /// reviewed and published, and every verb needs a book and a host to run.
        /// </summary>
        private void BooksGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var hasBook = SelectedPipelineBook is not null;
            var canRun = hasBook && _host is not null;

            AuthorBookMenuItem.Header = TitleOf("Author Book", SelectedPipelineBook);
            AuthorBookMenuItem.IsEnabled = hasBook;
            EnrichBookMenuItem.IsEnabled = canRun;
            WriteBookMenuItem.IsEnabled = canRun;
            ReviewBookMenuItem.IsEnabled = canRun;
            PublishBookMenuItem.IsEnabled = canRun;
            PipelineCommandSeparator.Visibility = canRun ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AuthorBook_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPipelineBook is not { } book)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = book.DisplayName,
                Glyph = BookGlyphs.Book,
                Key = $"bookview:{book.FolderPath}",
                Content = new BookPipelinePage(book.FolderPath),
            });
        }

        private async void EnrichBook_Click(object sender, RoutedEventArgs e) =>
            await RunBookCommandAsync(SelectedPipelineBook, "enrich", "Enriching");

        private async void WriteBook_Click(object sender, RoutedEventArgs e) =>
            await RunBookCommandAsync(SelectedPipelineBook, "write", "Writing");

        private async void ReviewBook_Click(object sender, RoutedEventArgs e) =>
            await RunBookCommandAsync(SelectedPipelineBook, "review", "Reviewing");

        private async void PublishBook_Click(object sender, RoutedEventArgs e) =>
            await RunBookCommandAsync(SelectedPipelineBook, "publish", "Publishing");

        /// <summary>
        /// Runs one verb of <c>book.ps1</c> for the pipeline book the menu was opened on and re-reads
        /// the list, keeping the row the user acted on selected.
        /// </summary>
        private async Task RunBookCommandAsync(BookListEntry? book, string verb, string label)
        {
            if (book is null || _host is null)
            {
                return;
            }

            _pipelineStatus = $"{label} {book.DisplayName}…";
            OnPropertyChanged(nameof(PipelineStatus));

            var header = $"{char.ToUpperInvariant(verb[0])}{verb[1..]} Book";
            var exitCode = await _host.RunWriterCommandAsync(book.FolderPath, verb, null, header, label);

            _pipelineStatus = exitCode == 0
                ? $"{label} {book.DisplayName} finished."
                : $"{label} {book.DisplayName} failed (exit code {exitCode}).";

            ReloadPipeline(book.FolderPath);
            OnPropertyChanged(nameof(PipelineStatus));
        }

        /// <summary>
        /// Re-reads the pipeline list after a command. Resetting the item source would cost the
        /// selection, so the row of the folder the command ran on is selected again.
        /// </summary>
        private void ReloadPipeline(string folderPath)
        {
            _reader.Reload();
            _reader.SelectedBook = _reader.Books.FirstOrDefault(book => book.FolderPath == folderPath)
                ?? _reader.Books.FirstOrDefault();
        }

        private static string TitleOf(string header, BookListEntry? book) =>
            book is null ? header : $"{header} \"{book.DisplayName}\"";

        private void BacklogBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select the backlog folder",
                Multiselect = false,
                InitialDirectory = _backlogReader.RootFolder ?? BacklogRootFolderText,
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            BacklogRootFolderText = dialog.FolderName;
            _backlogStatus = null;
            _backlogReader.Read(BacklogRootFolderText);
        }

        private void BacklogRefresh_Click(object sender, RoutedEventArgs e)
        {
            _backlogStatus = null;
            _backlogReader.Read(BacklogRootFolderText);
        }

        private void BacklogOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedBacklogBook();

        private void BacklogRootBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            _backlogStatus = null;
            _backlogReader.Read(BacklogRootFolderText);
            e.Handled = true;
        }

        private void BacklogGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                OpenSelectedBacklogBook();
            }
        }

        private void OpenSelectedBacklogBook()
        {
            if (BacklogGrid.SelectedItem is not BookListEntry book)
            {
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = book.DisplayName,
                Glyph = BookGlyphs.Book,
                Key = $"backlog:{book.FolderPath}",
                Content = new BookBacklogPage(book.FolderPath),
            });
        }

        /// <summary>The backlog book the commands of the context menu act on.</summary>
        private BookListEntry? SelectedBacklogBook => BacklogGrid.SelectedItem as BookListEntry;

        /// <summary>Selects the row that was right-clicked, so the menu acts on it.</summary>
        private void BacklogGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(BacklogGrid, (DependencyObject)e.OriginalSource) is DataGridRow row)
            {
                row.IsSelected = true;
                BacklogGrid.SelectedItem = row.Item;
            }
        }

        /// <summary>
        /// A backlog book is only a plan, so it is laid out and then scaffolded into the pipeline -
        /// the two verbs the explorer offers over a backlog folder.
        /// </summary>
        private void BacklogGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var canRun = SelectedBacklogBook is not null && _host is not null;

            LayoutBookMenuItem.Header = TitleOf("Layout Book", SelectedBacklogBook);
            LayoutBookMenuItem.IsEnabled = canRun;
            ScaffoldBookMenuItem.IsEnabled = canRun;
        }

        private async void LayoutBook_Click(object sender, RoutedEventArgs e) =>
            await RunBacklogCommandAsync(SelectedBacklogBook, "layout", "Laying out");

        private async void ScaffoldBook_Click(object sender, RoutedEventArgs e) =>
            await RunBacklogCommandAsync(SelectedBacklogBook, "scaffold", "Scaffolding");

        /// <summary>
        /// Runs one verb of <c>book.ps1</c> for the backlog book the menu was opened on and re-reads
        /// the list, keeping the row the user acted on selected.
        /// </summary>
        private async Task RunBacklogCommandAsync(BookListEntry? book, string verb, string label)
        {
            if (book is null || _host is null)
            {
                return;
            }

            _backlogStatus = $"{label} {book.DisplayName}…";
            OnPropertyChanged(nameof(BacklogStatus));

            var header = $"{char.ToUpperInvariant(verb[0])}{verb[1..]} Book";
            var exitCode = await _host.RunWriterCommandAsync(book.FolderPath, verb, null, header, label);

            _backlogStatus = exitCode == 0
                ? $"{label} {book.DisplayName} finished."
                : $"{label} {book.DisplayName} failed (exit code {exitCode}).";

            _backlogReader.Reload();
            _backlogReader.SelectedBook = _backlogReader.Books.FirstOrDefault(entry => entry.FolderPath == book.FolderPath)
                ?? _backlogReader.Books.FirstOrDefault();
            OnPropertyChanged(nameof(BacklogStatus));
        }

        private void PublishedBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select the published folder",
                Multiselect = false,
                InitialDirectory = _publishedReader.RootFolder ?? PublishedRootFolderText,
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            {
                return;
            }

            PublishedRootFolderText = dialog.FolderName;
            _publishedStatus = null;
            _publishedReader.Read(PublishedRootFolderText);
        }

        private void PublishedRefresh_Click(object sender, RoutedEventArgs e)
        {
            _publishedStatus = null;
            _publishedReader.Read(PublishedRootFolderText);
        }

        private void PublishedOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedEdition();

        private void PublishedRootBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            _publishedStatus = null;
            _publishedReader.Read(PublishedRootFolderText);
            e.Handled = true;
        }

        private void PublishedGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                OpenSelectedEdition();
            }
        }

        private void OpenSelectedEdition()
        {
            if (PublishedGrid.SelectedItem is not PublishedListEntry edition)
            {
                return;
            }

            Book book;
            try
            {
                book = BookParsers.Parse(edition.FolderPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidOperationException or System.Text.Json.JsonException)
            {
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"Could not read the published edition:\n{edition.FolderPath}\n\n{exception.Message}",
                    "Open published edition",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _host?.ShowPage(new BookPageRequest
            {
                Title = edition.DisplayName,
                Glyph = BookGlyphs.Book,
                Key = $"published:{edition.FolderPath}",
                Content = new BookPublishedPage(book, edition.FolderPath),
            });
        }

        /// <summary>The edition the commands of the context menu act on.</summary>
        private PublishedListEntry? SelectedEdition => PublishedGrid.SelectedItem as PublishedListEntry;

        /// <summary>Selects the row that was right-clicked, so the menu acts on it.</summary>
        private void PublishedGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(PublishedGrid, (DependencyObject)e.OriginalSource) is DataGridRow row)
            {
                row.IsSelected = true;
                PublishedGrid.SelectedItem = row.Item;
            }
        }

        /// <summary>
        /// An edition never changes, so the only verb of the explorer menu that applies is reading it
        /// back: "Bind Book" opens the edition the row stands for.
        /// </summary>
        private void PublishedGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            var edition = SelectedEdition;

            BindBookMenuItem.Header = edition is null
                ? "Bind Book"
                : $"Bind Book \"{edition.DisplayName}\"";
            BindBookMenuItem.IsEnabled = edition is not null;
        }

        private void BindBook_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEdition is { } edition)
            {
                _publishedStatus = $"Binding {edition.DisplayName}…";
                OnPropertyChanged(nameof(PublishedStatus));
            }

            OpenSelectedEdition();
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
