using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;
using AvalonDock.Themes;
using LocalBookBinder.Infrastructure;
using ThemeManager = LocalBookBinder.Infrastructure.ThemeManager;
using LocalBookBinder.Models;
using LocalBookBinder.ViewModels;
using WriterWorker.Controller;
using WriterWorker.Models;
using WriterWorker.Views;

namespace LocalBookBinder;

public partial class MainWindow : Window, IBookPageHost, INewBookHost
{
    private const string ExplorerContentId = "explorer";
    private const string AssistantContentId = "assistant";

    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly AppState _state;
    private ExplorerNode? _contextNode;
    private string? _lastPageKey;
    private bool _syncingActiveDocument;
    private bool _bookCommandRunning;

    public MainViewModel ViewModel => _viewModel;

    public MainWindow(bool restoreLastSession = true)
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _state = AppState.Load();
        _viewModel.Documents.CollectionChanged += Documents_CollectionChanged;
        if (restoreLastSession)
            LoadStartFolder();
        ApplyState();
        if (restoreLastSession)
            RestoreLastPage();

        ClockText.Text = DateTime.Now.ToString("HH:mm");
        _clockTimer.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("HH:mm");
        _clockTimer.Start();

        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.BookListRequested += ViewModel_BookListRequested;
        ThemeManager.ThemeChanged += OnThemeChanged;
        ApplyDockTheme();
        AssistantView.ViewModel.SetWorkspace(_viewModel.FolderPath);
        Loaded += (_, _) =>
        {
            ApplyDarkTitleBar();
            RestoreFloatingPanes();
        };
        Closing += (_, _) => SaveState();
        Closed += (_, _) =>
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel.Documents.CollectionChanged -= Documents_CollectionChanged;
            _clockTimer.Stop();
        };
    }

    /// <summary>
    /// Opens the workspace the configuration states (<c>application.workspaceStartPath</c> of
    /// <c>writer\config.json</c>). The last folder of the previous session is only a fallback for a
    /// configuration that states no usable folder, so the workspace always starts where it was left
    /// configured to start.
    /// </summary>
    private void LoadStartFolder()
    {
        if (WorkspaceConfiguration.ReadStartPath() is { } configured && Directory.Exists(configured))
        {
            _viewModel.LoadFolder(configured);
            return;
        }

        if (_state.LastFolder is { } lastFolder && Directory.Exists(lastFolder))
        {
            _viewModel.LoadFolder(lastFolder);
        }
    }

    private void ApplyState()
    {
        _viewModel.ApplyState(_state);

        Width = _state.WindowWidth;
        Height = _state.WindowHeight;

        if (_state.WindowLeft is { } left
            && _state.WindowTop is { } top
            && IsOnScreen(left, top, _state.WindowWidth, _state.WindowHeight))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }

        if (_state.IsMaximized)
            WindowState = WindowState.Maximized;

        SetExplorerPaneVisible(_viewModel.IsSideBarVisible);
        ApplyDockedPaneWidths();
    }

    /// <summary>
    /// Shows or hides the Explorer pane by detaching it from the root panel. Detaching instead of toggling
    /// <see cref="LayoutAnchorable.IsVisible"/> keeps the pane instance alive: AvalonDock converts a hidden
    /// anchorable into an auto-hide tab strip, which a second toggle cannot turn back into a docked pane.
    /// </summary>
    private void SetExplorerPaneVisible(bool visible)
    {
        if (!visible)
        {
            if (ExplorerPane.Parent is LayoutGroup<ILayoutPanelElement> host)
                host.RemoveChild(ExplorerPane);
            return;
        }

        if (ExplorerPane.Parent is LayoutPanel) return;

        if (DockManager.Layout?.RootPanel is { } rootPanel)
            rootPanel.InsertChildAt(0, ExplorerPane);
    }

    /// <summary>Applies the persisted dock widths; floating state is restored after the window is loaded.</summary>
    private void ApplyDockedPaneWidths()
    {
        ApplyDockedPaneWidth(ExplorerPane, ExplorerContentId);
        ApplyDockedPaneWidth(AssistantPane, AssistantContentId);
    }

    private void ApplyDockedPaneWidth(LayoutAnchorablePane pane, string contentId)
    {
        var saved = FindPaneState(contentId);
        if (saved is not { DockWidth: > 40 }) return;
        pane.DockWidth = new GridLength(saved.DockWidth);
    }

    /// <summary>
    /// Re-floats the panes that were floating when the window closed. Deferred to <see cref="FrameworkElement.Loaded"/>
    /// because AvalonDock can only create floating windows once the manager is loaded.
    /// </summary>
    private void RestoreFloatingPanes()
    {
        if (ExplorerPane.Parent is not null)
            RestoreFloatingPane(ExplorerAnchorable, ExplorerContentId);
        if (AssistantPane.Parent is not null)
            RestoreFloatingPane(AssistantAnchorable, AssistantContentId);
    }

    private void RestoreFloatingPane(LayoutAnchorable anchorable, string contentId)
    {
        var saved = FindPaneState(contentId);
        if (saved is not { IsFloating: true }) return;
        if (saved.FloatingWidth < 120 || saved.FloatingHeight < 120) return;
        if (!IsOnScreen(saved.FloatingLeft, saved.FloatingTop, saved.FloatingWidth, saved.FloatingHeight)) return;

        anchorable.FloatingWidth = saved.FloatingWidth;
        anchorable.FloatingHeight = saved.FloatingHeight;
        anchorable.FloatingLeft = saved.FloatingLeft;
        anchorable.FloatingTop = saved.FloatingTop;
        anchorable.Float();
    }

    private DockPaneState? FindPaneState(string contentId)
        => _state.DockPanes.FirstOrDefault(candidate =>
            string.Equals(candidate.ContentId, contentId, StringComparison.Ordinal));

    public void PersistState() => SaveState();

    private void SaveState()
    {
        _state.Theme = ThemeManager.Current.Id;
        _state.LastFolder = _viewModel.FolderPath;
        _state.LastPage = CurrentPageKey();
        _state.IsSideBarVisible = _viewModel.IsSideBarVisible;
        _state.SideBarWidth = CurrentExplorerWidth();
        _state.IsMaximized = WindowState == WindowState.Maximized;
        _state.DockPanes = new List<DockPaneState>
        {
            CapturePaneState(ExplorerPane, ExplorerAnchorable, ExplorerContentId),
            CapturePaneState(AssistantPane, AssistantAnchorable, AssistantContentId)
        };

        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        _state.WindowWidth = bounds.Width;
        _state.WindowHeight = bounds.Height;
        _state.WindowLeft = bounds.Left;
        _state.WindowTop = bounds.Top;

        _state.Save();
    }

    private double CurrentExplorerWidth()
        => ExplorerPane.DockWidth.IsAbsolute && ExplorerPane.DockWidth.Value > 40
            ? ExplorerPane.DockWidth.Value
            : _viewModel.SideBarWidth;

    private static DockPaneState CapturePaneState(
        LayoutAnchorablePane pane, LayoutAnchorable anchorable, string contentId)
        => new()
        {
            ContentId = contentId,
            DockWidth = pane.DockWidth.IsAbsolute ? pane.DockWidth.Value : 0,
            IsFloating = anchorable.IsFloating,
            FloatingLeft = anchorable.FloatingLeft,
            FloatingTop = anchorable.FloatingTop,
            FloatingWidth = anchorable.FloatingWidth,
            FloatingHeight = anchorable.FloatingHeight
        };

    private static bool IsOnScreen(double left, double top, double width, double height)
    {
        var area = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        return area.IntersectsWith(new Rect(left, top, Math.Max(width, 120), Math.Max(height, 120)));
    }

    private void ViewModel_BookListRequested(object? sender, EventArgs e)
        => ShowBooksPage(_viewModel.FolderPath);

    private void ShowBooksPage(string? rootFolder)
        => OpenBookPage(BookGlyphs.BookList, $"books:{rootFolder}", new BookListPage(rootFolder, this));

    public void ShowPage(BookPageRequest request)
        => OpenBookPage(request.Glyph, request.Key, request.Content, request.Title);

    private DocumentTab OpenBookPage(string glyph, string? key, FrameworkElement page, string? title = null)
    {
        var tab = _viewModel.OpenPage(title ?? page.GetType().Name, glyph, page, key);
        if (page is IBookPage bookPage)
            _viewModel.UpdatePageTitle(page, bookPage.Title);
        if (key is not null && IsRestorablePageKey(key))
            _lastPageKey = key;
        return tab;
    }

    public void ClosePage(FrameworkElement page)
    {
        var closedKey = _viewModel.Documents.FirstOrDefault(document => ReferenceEquals(document.Page, page))?.PageKey;
        _viewModel.ClosePage(page);

        if (closedKey is not null && string.Equals(closedKey, _lastPageKey, StringComparison.Ordinal))
            _lastPageKey = CurrentPageKey(exclude: closedKey);
    }

    /// <summary>Reopens the book page that was active when the window was closed last time.</summary>
    private void RestoreLastPage()
    {
        if (_state.LastPage is not { } key || !IsRestorablePageKey(key))
            return;

        var separator = key.IndexOf(':');
        var kind = key[..separator];
        var folder = key[(separator + 1)..];

        // The book list stands for the workspace itself, so it reopens on the folder the workspace
        // started with - never on the folder the previous session happened to be reading.
        if (kind == "books")
        {
            if (_viewModel.FolderPath is { Length: > 0 } workspace)
                ShowBooksPage(workspace);
            else if (Directory.Exists(folder))
                ShowBooksPage(folder);
            return;
        }

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return;

        try
        {
            switch (kind)
            {
                case "book":
                    OpenBookPage(BookGlyphs.Book, key, new BookPage(folder, this));
                    break;
                case "bookview":
                    OpenBookPage(BookGlyphs.Book, key, new BookPipelinePage(folder));
                    break;
                case "published":
                    OpenBookPage(BookGlyphs.Book, key, new BookPublishedPage(folder));
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            _viewModel.StatusMessage = $"Could not restore {kind} page: {exception.Message}";
        }
    }

    private static bool IsRestorablePageKey(string key)
        => key.StartsWith("book:", StringComparison.Ordinal)
        || key.StartsWith("bookview:", StringComparison.Ordinal)
        || key.StartsWith("published:", StringComparison.Ordinal)
        || key.StartsWith("books:", StringComparison.Ordinal);

    /// <summary>Key of the book page to restore: the selected tab when it is a book page, else the last one opened.</summary>
    private string? CurrentPageKey(string? exclude = null)
    {
        if (_viewModel.SelectedDocument?.PageKey is { } selected
            && IsRestorablePageKey(selected)
            && !string.Equals(selected, exclude, StringComparison.Ordinal))
        {
            return selected;
        }

        return _lastPageKey is { } key
            && !string.Equals(key, exclude, StringComparison.Ordinal)
            && _viewModel.Documents.Any(document => string.Equals(document.PageKey, key, StringComparison.Ordinal))
            ? key
            : null;
    }

    public void UpdatePageTitle(FrameworkElement page, string title)
        => _viewModel.UpdatePageTitle(page, title);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSideBarVisible):
                SetExplorerPaneVisible(_viewModel.IsSideBarVisible);
                break;
            case nameof(MainViewModel.SelectedDocument):
                ActivateDocument(_viewModel.SelectedDocument);
                break;
            case nameof(MainViewModel.FolderPath):
                // The assistant answers about the folder in front of the user, never about a previous one.
                AssistantView.ViewModel.SetWorkspace(_viewModel.FolderPath);
                break;
        }
    }

    // ----- Docking shell -------------------------------------------------------------------

    /// <summary>Mirrors <see cref="MainViewModel.Documents"/> into AvalonDock's document pane.</summary>
    private void Documents_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var document in TabDocuments().ToList())
            {
                document.Content = null;
                DocumentPane.Children.Remove(document);
            }

            SyncWelcomeDocument();
            return;
        }

        foreach (var tab in e.OldItems?.OfType<DocumentTab>() ?? [])
            RemoveDocument(tab);

        foreach (var tab in e.NewItems?.OfType<DocumentTab>() ?? [])
            AddDocument(tab);

        SyncWelcomeDocument();
    }

    private IEnumerable<LayoutDocument> TabDocuments()
        => DocumentPane.Children.OfType<LayoutDocument>().Where(document => TabOf(document.Content) is not null);

    private void AddDocument(DocumentTab tab)
    {
        var document = new LayoutDocument
        {
            Title = tab.DisplayTitle,
            ContentId = tab.PageKey ?? Guid.NewGuid().ToString("N"),
            Content = new ContentControl
            {
                Content = tab,
                ContentTemplate = (DataTemplate)FindResource("DocumentContentTemplate"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            }
        };

        DocumentPane.Children.Add(document);
        document.IsSelected = true;
        document.IsActive = true;
        tab.PropertyChanged += DocumentTab_PropertyChanged;
    }

    private void RemoveDocument(DocumentTab tab)
    {
        var document = DocumentPane.Children.OfType<LayoutDocument>()
            .FirstOrDefault(candidate => ReferenceEquals(TabOf(candidate.Content), tab));
        if (document is null) return;

        tab.PropertyChanged -= DocumentTab_PropertyChanged;
        document.Content = null;
        DocumentPane.Children.Remove(document);
    }

    private void DocumentTab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DocumentTab.DisplayTitle)) return;
        if (sender is not DocumentTab tab) return;

        var document = DocumentPane.Children.OfType<LayoutDocument>()
            .FirstOrDefault(candidate => ReferenceEquals(TabOf(candidate.Content), tab));
        if (document is not null)
            document.Title = tab.DisplayTitle;
    }

    /// <summary>Shows the welcome document only while no real document is open.</summary>
    private void SyncWelcomeDocument()
    {
        var hasDocuments = _viewModel.Documents.Count > 0;
        var isAttached = DocumentPane.Children.Contains(WelcomeDocument);

        if (hasDocuments && isAttached)
            DocumentPane.Children.Remove(WelcomeDocument);
        else if (!hasDocuments && !isAttached)
            DocumentPane.Children.Insert(0, WelcomeDocument);
    }

    private void ActivateDocument(DocumentTab? tab)
    {
        if (tab is null || _syncingActiveDocument) return;

        var document = DocumentPane.Children.OfType<LayoutDocument>()
            .FirstOrDefault(candidate => ReferenceEquals(TabOf(candidate.Content), tab));
        if (document is null) return;

        _syncingActiveDocument = true;
        try
        {
            document.IsSelected = true;
            document.IsActive = true;
        }
        finally
        {
            _syncingActiveDocument = false;
        }
    }

    private void DockManager_ActiveContentChanged(object? sender, EventArgs e)
    {
        if (_syncingActiveDocument) return;
        if (TabOf(DockManager.ActiveContent) is not { } tab) return;
        if (ReferenceEquals(_viewModel.SelectedDocument, tab)) return;

        _syncingActiveDocument = true;
        try
        {
            _viewModel.SelectedDocument = tab;
        }
        finally
        {
            _syncingActiveDocument = false;
        }
    }

    /// <summary>AvalonDock closes the tab first; the view model owns the collection, so cancel and let it drive.</summary>
    private void DockManager_DocumentClosing(object? sender, DocumentClosingEventArgs e)
    {
        if (TabOf(e.Document.Content) is not { } tab) return;

        e.Cancel = true;
        // Closing is deferred: removing the document from the pane while AvalonDock is iterating it would throw.
        Dispatcher.BeginInvoke(() => _viewModel.CloseDocument(tab));
    }

    private void DockManager_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;

        var tabItem = FindAncestor<LayoutDocumentTabItem>(e.OriginalSource as DependencyObject);
        if (TabOf(tabItem?.Model?.Content) is not { } tab) return;

        _viewModel.CloseDocument(tab);
        e.Handled = true;
    }

    private static DocumentTab? TabOf(object? content) => content switch
    {
        DocumentTab tab => tab,
        ContentControl { Content: DocumentTab tab } => tab,
        _ => null
    };

    private void ExplorerTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is ExplorerNode { IsDirectory: false } node)
            _viewModel.OpenDocument(node.FullPath);
    }

    private void ExplorerTree_ItemExpanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem { DataContext: ExplorerNode node } && node.IsDirectory)
            node.EnsureChildren();
    }

    private void ExplorerTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _contextNode = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as ExplorerNode;

        if (_contextNode is null)
        {
            e.Handled = true;
            return;
        }

        // Every node has a path, so the path verb is always offered - a file keeps only that one.
        ShowMenuItem(RelativePathMenuItem, true);
        RelativePathSeparator.Visibility = Visibility.Visible;

        if (!_contextNode.IsDirectory)
        {
            HideBookVerbs();
            return;
        }

        // The verbs follow the tree the folder lives in: a pipeline book is enriched, written,
        // reviewed and published, while a backlog plan is laid out and then scaffolded into the
        // pipeline. "Bind Book" reads a finished edition, so it is offered only over a published book.
        var source = BookWorkspaces.Detect(_contextNode.FullPath);
        var pipeline = source == BookSource.Pipeline;
        var backlog = source == BookSource.Backlog;
        var published = BookParsers.IsBook(_contextNode.FullPath)
            && BookParsers.For(_contextNode.FullPath)?.Source == BookSource.Published;

        BindBookMenuItem.Header = $"Bind Book \"{_contextNode.Name}\"";
        ShowMenuItem(BindBookMenuItem, published);

        AuthorBookMenuItem.Header = $"Author Book \"{_contextNode.Name}\"";
        ShowMenuItem(AuthorBookMenuItem, pipeline);

        ShowMenuItem(EnrichBookMenuItem, pipeline);
        ShowMenuItem(WriteBookMenuItem, pipeline);
        ShowMenuItem(ReviewBookMenuItem, pipeline);
        ShowMenuItem(PublishBookMenuItem, pipeline);
        ShowMenuItem(LayoutBookMenuItem, backlog);
        ShowMenuItem(ScaffoldBookMenuItem, backlog);

        // The two folders that hold the books rather than a book offer the workspace verbs instead.
        var container = IsWorkspaceContainer(_contextNode.FullPath);
        ShowMenuItem(NewBookMenuItem, container);
        ShowMenuItem(BooksListMenuItem, container);

        BookCommandSeparator.Visibility = pipeline || backlog ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// True when the folder holds the books instead of being one: the <c>workspaces</c> folder and its
    /// <c>projects</c> folder. The book verbs mean nothing there, so they offer "New Book" and
    /// "Books List" instead.
    /// </summary>
    private static bool IsWorkspaceContainer(string folder)
    {
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);

        if (string.Equals(name, "workspaces", StringComparison.OrdinalIgnoreCase))
            return true;

        return string.Equals(name, "projects", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(trimmed) is { } parent
            && string.Equals(Path.GetFileName(parent), "workspaces", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opens the form that creates a book, the same one the toolbar button opens.</summary>
    private void NewBook_Click(object sender, RoutedEventArgs e) => NewBooks_Click(sender, e);

    /// <summary>Opens the book list on the workspace the menu was opened in.</summary>
    private void BooksList_Click(object sender, RoutedEventArgs e)
    {
        if (_contextNode is { IsDirectory: true } node)
            ShowBooksPage(node.FullPath);
    }

    private static void ShowMenuItem(MenuItem item, bool visible) =>
        item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Hides every book verb, for a node that is a file rather than a folder.</summary>
    private void HideBookVerbs()
    {
        ShowMenuItem(BindBookMenuItem, false);
        ShowMenuItem(AuthorBookMenuItem, false);
        ShowMenuItem(EnrichBookMenuItem, false);
        ShowMenuItem(WriteBookMenuItem, false);
        ShowMenuItem(ReviewBookMenuItem, false);
        ShowMenuItem(PublishBookMenuItem, false);
        ShowMenuItem(LayoutBookMenuItem, false);
        ShowMenuItem(ScaffoldBookMenuItem, false);
        ShowMenuItem(NewBookMenuItem, false);
        ShowMenuItem(BooksListMenuItem, false);
        BookCommandSeparator.Visibility = Visibility.Collapsed;
    }

    /// <summary>Copies the node's path relative to the workspace and inserts it into the composer.</summary>
    private void RelativePath_Click(object sender, RoutedEventArgs e)
    {
        if (_contextNode is { } node)
            CopyRelativePath(node.FullPath);
    }

    private async void EnrichBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("enrich", "Enriching");

    private async void WriteBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("write", "Writing");

    private async void ReviewBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("review", "Reviewing");

    private async void PublishBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("publish", "Publishing");

    private async void LayoutBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("layout", "Laying out");

    private async void ScaffoldBook_Click(object sender, RoutedEventArgs e) =>
        await RunBookCommandAsync("scaffold", "Scaffolding");

    /// <summary>
    /// Runs one verb of <c>writer\book.ps1</c> for the folder the menu was opened on. The window shows
    /// the command line, its progress and the console output; the status bar reports the outcome.
    /// </summary>
    private async Task RunBookCommandAsync(string verb, string label)
    {
        if (_contextNode is not { IsDirectory: true } node)
        {
            return;
        }

        var root = FindRootFor(node.FullPath);
        if (root is null)
        {
            _viewModel.StatusMessage = $"Writer command line not found for {node.FullPath}.";
            return;
        }

        // A folder of a project stands for the book the project is named after, because the scripts
        // take the book name and resolve its stages themselves.
        var book = BookProjects.BookNameOf(node.FullPath);
        var header = $"{char.ToUpperInvariant(verb[0])}{verb[1..]} Book";
        var job = new WriterCommandJob(root, verb, book, null, header, label);

        await RunJobAsync(job, book, label);
    }

    /// <summary>Runs an agentic writer command requested by a book page (see <see cref="IBookPageHost"/>).</summary>
    public async Task<int> RunWriterCommandAsync(string bookFolder, string verb, string? arguments, string header, string label)
    {
        var root = FindRootFor(bookFolder);
        if (root is null)
        {
            _viewModel.StatusMessage = $"Writer command line not found for {bookFolder}.";
            return -1;
        }

        var book = BookProjects.BookNameOf(bookFolder);
        var job = new WriterCommandJob(root, verb, book, arguments, header, label);
        return await RunJobAsync(job, book, label);
    }

    /// <summary>
    /// Puts the workspace-relative path of <paramref name="path"/> on the clipboard and into the
    /// assistant composer at the caret, so a path picked from a menu can be used in a prompt.
    /// </summary>
    public bool CopyRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var relative = RelativePathOf(path);
        try
        {
            Clipboard.SetText(relative);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException
            or ExternalException
            or ArgumentException)
        {
            _viewModel.StatusMessage = $"Could not copy {relative} to the clipboard.";
            return false;
        }

        AssistantView.InsertIntoComposer(relative);
        _viewModel.StatusMessage = $"Copied {relative}";
        return true;
    }

    /// <summary>
    /// Path of <paramref name="path"/> relative to the workspace folder, which is what the writer
    /// scripts and a prompt both expect; the absolute path when no workspace is open.
    /// </summary>
    private string RelativePathOf(string path)
    {
        var root = _viewModel.FolderPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            return path;
        }

        try
        {
            return Path.GetRelativePath(root, path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    /// <summary>Opens the form that creates a book by running <c>book.ps1 author</c>.</summary>
    private void NewBooks_Click(object sender, RoutedEventArgs e)
    {
        // The form opens even while another writer command runs: it can be filled now and started
        // when the command finishes, which CreateBookAsync checks again before it launches.
        var window = new NewBookWindow(this) { Owner = this };
        window.Show();
    }

    /// <summary>Root folder of the writer command line, found from the application folder.</summary>
    public string? FindWriterRoot() =>
        WriterCommandRunner.FindRoot(AppContext.BaseDirectory)
        ?? WriterCommandRunner.FindRoot(Environment.CurrentDirectory);

    /// <summary>
    /// Root of the writer command line for a book folder: the repository above the folder, or - for a
    /// workspace kept outside the repository (<c>workspaceStartPath</c>) - the repository the
    /// application itself runs from. The scripts take the book name and resolve the workspace from
    /// <c>writer\config.json</c>, so the book is found either way.
    /// </summary>
    private string? FindRootFor(string folder) =>
        WriterCommandRunner.FindRoot(folder) ?? FindWriterRoot();

    /// <summary>
    /// Folder a new book of that name would be created in: the configured workspace
    /// (<c>workspaceStartPath</c>), or the repository when the configuration states none.
    /// </summary>
    public string? BookFolderOf(string bookName)
    {
        var workspace = WorkspaceConfiguration.ReadStartPath() ?? FindWriterRoot();
        return workspace is null ? null : Path.Combine(workspace, "workspaces", "projects", bookName);
    }

    /// <summary>
    /// Runs <c>book.ps1 author</c> for the New Book window: every stage of the lifecycle in one
    /// process, with the console output streamed to the window and the explorer refreshed when the
    /// book exists.
    /// </summary>
    public async Task<NewBookResult> CreateBookAsync(NewBookRequest request, IProgress<string> output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var root = FindWriterRoot();
        if (root is null)
        {
            return new NewBookResult
            {
                ExitCode = -1,
                FailureMessage = "book.ps1 was not found above the application folder.",
            };
        }

        if (_bookCommandRunning)
        {
            return new NewBookResult
            {
                ExitCode = -1,
                FailureMessage = "A writer command is already running.",
            };
        }

        var folder = Path.Combine(root, "workspaces", "projects", request.BookName);
        var job = new WriterCommandJob(root, "author", request.BookName, request.Arguments, "Create Book", "Creating");
        job.OutputReceived += line => output.Report(line);

        _bookCommandRunning = true;
        _viewModel.StatusMessage = $"Creating {request.BookName}...";
        try
        {
            var exitCode = await job.RunAsync(cancellationToken);
            if (exitCode == 0)
            {
                _viewModel.StatusMessage = $"Book {request.BookName} created at {folder}.";
                _viewModel.RefreshExplorer();
            }
            else
            {
                _viewModel.StatusMessage = $"Creating {request.BookName} failed (exit code {exitCode})"
                    + (job.FailureMessage is { } reason ? $": {reason}" : ".");
            }

            return new NewBookResult
            {
                ExitCode = exitCode,
                FailureMessage = job.FailureMessage,
                BookFolder = folder,
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _viewModel.StatusMessage = $"Creating {request.BookName} failed: {exception.Message}";
            return new NewBookResult
            {
                ExitCode = -1,
                FailureMessage = exception.Message,
                BookFolder = folder,
            };
        }
        finally
        {
            _bookCommandRunning = false;
        }
    }

    /// <summary>Shows the command window, runs the job and reports the outcome on the status bar.</summary>
    private async Task<int> RunJobAsync(WriterCommandJob job, string book, string label)
    {
        if (_bookCommandRunning)
        {
            _viewModel.StatusMessage = "A writer command is already running.";
            return -1;
        }

        _viewModel.StatusMessage = $"{label} {book}...";

        _bookCommandRunning = true;
        try
        {
            var window = new Views.WriterCommandWindow(job) { Owner = this };
            window.Show();

            var exitCode = await window.RunAsync();
            _viewModel.StatusMessage = exitCode == 0
                ? $"{label} {book} finished."
                : $"{label} {book} failed (exit code {exitCode}){(job.FailureMessage is { } reason ? $": {reason}" : ".")}";

            // Every verb creates or rewrites folders and files, and the watcher cannot be trusted to
            // report a run that writes thousands of them: read the tree again once the run is over.
            _viewModel.RefreshExplorer(report: false);
            return exitCode;
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"{label} {book} failed: {ex.Message}";
            _viewModel.RefreshExplorer(report: false);
            return -1;
        }
        finally
        {
            _bookCommandRunning = false;
        }
    }

    /// <summary>
    /// Binds the folder selected in the explorer: <see cref="BookParsers"/> picks the parser,
    /// resolves the folder (a published book folder opens its newest version, a backlog folder is
    /// read as a plan) and returns the book model the page binds.
    /// </summary>
    private void BindBook_Click(object sender, RoutedEventArgs e)
    {
        if (_contextNode is not { IsDirectory: true } node)
            return;

        if (!OpenBookNode(node))
        {
            _viewModel.StatusMessage = BookParsers.Describe(node.FullPath);
        }
    }

    /// <summary>
    /// Opens the page of the book a double-clicked folder stands for - the same page "Bind Book"
    /// opens. A folder that is not a book keeps the tree's own double-click behaviour, so only a
    /// book opens a tab.
    /// </summary>
    private void ExplorerTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
            return;

        if (FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not ExplorerNode { IsDirectory: true } node)
            return;

        if (OpenBookNode(node))
        {
            e.Handled = true;
            return;
        }

        // A folder that was empty when it was read has no expander, so a double-click is the only way
        // to ask for its children: read them, and the tree's own toggle opens the folder.
        node.EnsureChildren();
    }

    /// <summary>
    /// Shows the page of the book <paramref name="node"/> stands for: a published edition opens the
    /// edition page, everything else the chapter list. False when the folder is not itself a book, so
    /// the caller can explain why - a folder that only holds books never opens one of them.
    /// </summary>
    private bool OpenBookNode(ExplorerNode node)
    {
        if (!BookParsers.IsBook(node.FullPath))
        {
            return false;
        }

        var parser = BookParsers.For(node.FullPath);
        var bookFolder = parser?.Resolve(node.FullPath);
        if (parser is null || string.IsNullOrWhiteSpace(bookFolder))
        {
            return false;
        }

        if (parser.Source == BookSource.Published)
        {
            // The edition the user selected opens itself: a version folder opens that version, while
            // a book folder opens its newest edition.
            _viewModel.StatusMessage = $"Binding published book {node.Name}";
            OpenBookPage(BookGlyphs.Book, $"published:{bookFolder}", new BookPublishedPage(bookFolder), node.Name);
            return true;
        }

        _viewModel.StatusMessage = $"Binding book {node.Name}";
        OpenBookPage(BookGlyphs.Book, $"book:{bookFolder}", new BookPage(bookFolder, this), node.Name);
        return true;
    }

    /// <summary>
    /// Opens the working copy of the pipeline book in the authoring view. The verb is offered only
    /// over a pipeline folder, where the book is written, edited and saved.
    /// </summary>
    private void AuthorBook_Click(object sender, RoutedEventArgs e)
    {
        if (_contextNode is not { IsDirectory: true } node)
            return;

        var bookFolder = BookParsers.For(node.FullPath)?.Resolve(node.FullPath);
        if (string.IsNullOrWhiteSpace(bookFolder))
        {
            _viewModel.StatusMessage = BookParsers.Describe(node.FullPath);
            return;
        }

        _viewModel.StatusMessage = $"Authoring book {node.Name}";
        OpenBookPage(BookGlyphs.Book, $"bookview:{bookFolder}", new BookPipelinePage(bookFolder), node.Name);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        var path = paths[0];
        if (Directory.Exists(path))
            _viewModel.LoadFolder(path);
        else if (File.Exists(path))
            _viewModel.OpenDocument(path);

        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match) return match;
            source = source is Visual
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ApplyDarkTitleBar();
        ApplyDockTheme();
    }

    /// <summary>AvalonDock has its own theme; keep it in step with the light/dark palette.</summary>
    private void ApplyDockTheme()
        => DockManager.Theme = ThemeManager.Current.IsDark ? new Vs2013DarkTheme() : new Vs2013LightTheme();

    private void ApplyDarkTitleBar()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            var enabled = ThemeManager.Current.IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
