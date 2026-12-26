using System.Windows;
using System.Windows.Controls;

namespace WriterWorker.Views
{
    /// <summary>
    /// Header shared by every book page: the title, who created the item and when, followed by a
    /// separator; the rest of the page is shown underneath.
    /// </summary>
    public partial class BookPageHeader : UserControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(BookPageHeader),
            new PropertyMetadata(string.Empty));

        /// <summary>Kind of page shown: "Book List", "Book", "Chapter" or "Segment".</summary>
        public static readonly DependencyProperty WindowTitleProperty = DependencyProperty.Register(
            nameof(WindowTitle),
            typeof(string),
            typeof(BookPageHeader),
            new PropertyMetadata("Page"));

        public static readonly DependencyProperty CreatedByProperty = DependencyProperty.Register(
            nameof(CreatedBy),
            typeof(string),
            typeof(BookPageHeader),
            new PropertyMetadata(BookMeta.Unknown));

        public static readonly DependencyProperty CreatedOnProperty = DependencyProperty.Register(
            nameof(CreatedOn),
            typeof(string),
            typeof(BookPageHeader),
            new PropertyMetadata(BookMeta.Unknown));

        /// <summary>Whether the header offers the refresh button of the page.</summary>
        public static readonly DependencyProperty ShowRefreshProperty = DependencyProperty.Register(
            nameof(ShowRefresh),
            typeof(bool),
            typeof(BookPageHeader),
            new PropertyMetadata(false));

        /// <summary>
        /// Stage the page has reached in the pipeline (backlog, enriched, written, published, ...),
        /// shown beside the kind badge. Empty hides the badge.
        /// </summary>
        public static readonly DependencyProperty StageProperty = DependencyProperty.Register(
            nameof(Stage),
            typeof(string),
            typeof(BookPageHeader),
            new PropertyMetadata(string.Empty));

        /// <summary>Raised when the reader asks the page to read its files again.</summary>
        public static readonly RoutedEvent RefreshRequestedEvent = EventManager.RegisterRoutedEvent(
            nameof(RefreshRequested),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(BookPageHeader));

        public BookPageHeader()
        {
            InitializeComponent();
        }

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string WindowTitle
        {
            get => (string)GetValue(WindowTitleProperty);
            set => SetValue(WindowTitleProperty, value);
        }

        public string CreatedBy
        {
            get => (string)GetValue(CreatedByProperty);
            set => SetValue(CreatedByProperty, value);
        }

        public string CreatedOn
        {
            get => (string)GetValue(CreatedOnProperty);
            set => SetValue(CreatedOnProperty, value);
        }

        /// <summary>Shows the refresh button, which asks the page to read its files again.</summary>
        public bool ShowRefresh
        {
            get => (bool)GetValue(ShowRefreshProperty);
            set => SetValue(ShowRefreshProperty, value);
        }

        /// <summary>Stage the page has reached in the pipeline, or empty when it is not known.</summary>
        public string Stage
        {
            get => (string)GetValue(StageProperty);
            set => SetValue(StageProperty, value);
        }

        /// <summary>
        /// Raised when the reader presses the refresh button. A page handles it to re-read what it
        /// shows, so the view follows files the writer scripts changed.
        /// </summary>
        public event RoutedEventHandler RefreshRequested
        {
            add => AddHandler(RefreshRequestedEvent, value);
            remove => RemoveHandler(RefreshRequestedEvent, value);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
            => RaiseEvent(new RoutedEventArgs(RefreshRequestedEvent, this));
    }
}
