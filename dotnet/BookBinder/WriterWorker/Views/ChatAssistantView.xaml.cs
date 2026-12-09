using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using WriterWorker.Assistant;

namespace WriterWorker.Views;

/// <summary>
/// Assistant pane: model picker, streaming transcript and composer. The control owns its own view model so
/// it can be dropped into any host window that provides the shared palette brushes.
/// </summary>
public partial class ChatAssistantView : UserControl
{
    public ChatAssistantView()
        : this(new ChatAssistantViewModel())
    {
    }

    public ChatAssistantView(ChatAssistantViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        DataContext = ViewModel;

        ViewModel.ContentChanged += ViewModel_ContentChanged;
        Unloaded += OnUnloaded;
        Loaded += OnLoaded;
        Dispatcher.ShutdownStarted += OnShutdownStarted;
    }

    public ChatAssistantViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // AvalonDock unloads a pane when its tab is detached; re-subscribe so auto-scroll keeps working.
        ViewModel.ContentChanged -= ViewModel_ContentChanged;
        ViewModel.ContentChanged += ViewModel_ContentChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
        => ViewModel.ContentChanged -= ViewModel_ContentChanged;

    private void OnShutdownStarted(object? sender, EventArgs e)
    {
        ViewModel.ContentChanged -= ViewModel_ContentChanged;
        ViewModel.Dispose();
    }

    /// <summary>Puts the caret in the composer, e.g. when the pane is activated from the activity bar.</summary>
    public void FocusComposer()
    {
        Composer.Focus();
        Composer.CaretIndex = Composer.Text.Length;
    }

    private void ViewModel_ContentChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(new Action(ScrollToEnd), DispatcherPriority.Background);

    private void ScrollToEnd() => Transcript.ScrollToEnd();

    private void Composer_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0)
        {
            return;
        }

        e.Handled = true;

        if (ViewModel.SendCommand.CanExecute(null))
        {
            ViewModel.SendCommand.Execute(null);
        }
    }
}
