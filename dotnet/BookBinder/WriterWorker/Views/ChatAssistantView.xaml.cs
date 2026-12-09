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

    private bool _scrollQueued;
    private bool _stickToBottom = true;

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
    {
        // Streaming fires this many times a second; queue at most one scroll and only while the reader is
        // still at the bottom of the transcript.
        if (!_stickToBottom || _scrollQueued) return;

        _scrollQueued = true;
        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                _scrollQueued = false;

                if (_stickToBottom)
                {
                    Transcript.ScrollToEnd();
                }
            }),
            DispatcherPriority.Background);
    }

    private void Transcript_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Extent and viewport changes come from streaming, not from the reader; ignore them so a scroll
        // upwards is not undone by the next chunk.
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) return;

        _stickToBottom = Transcript.VerticalOffset + Transcript.ViewportHeight >= Transcript.ExtentHeight - 24;
    }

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
