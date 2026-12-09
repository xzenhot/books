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
        Unloaded += (_, _) => ViewModel.ContentChanged -= ViewModel_ContentChanged;
    }

    public ChatAssistantViewModel ViewModel { get; }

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
