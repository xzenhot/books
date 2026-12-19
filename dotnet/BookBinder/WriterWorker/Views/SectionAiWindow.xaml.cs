using System;
using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Windows;
using WriterWorker.Assistant;
using WriterWorker.Themes;
using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Views
{
    /// <summary>
    /// Runs one assistant request over the text of a reader section - rephrase it, translate it,
    /// rewrite it - and shows the answer for review. Nothing reaches the section until the user
    /// applies the text, so a model that rambles or fails cannot damage the book.
    /// </summary>
    public partial class SectionAiWindow : Window
    {
        private readonly string _sourceText;
        private CancellationTokenSource? _cancellation;
        private bool _running;

        public SectionAiWindow(string operation, string tag, string sourceText, string instruction)
        {
            InitializeComponent();
            BookTheme.Ensure(this);

            _sourceText = sourceText ?? string.Empty;

            Title = $"{operation} — {tag}";
            HintText.Text =
                $"{operation} · {tag} · {CountWords(_sourceText):N0} words. "
                + "Edit the instruction if needed, then Run; Apply replaces the section with the text above.";
            InstructionBox.Text = instruction;

            Loaded += (_, _) => InstructionBox.Focus();
            Closing += SectionAiWindow_Closing;
        }

        /// <summary>Text the user accepted; only meaningful when the dialog returned true.</summary>
        public string ResultText => ResultBox.Text;

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            if (_running)
            {
                return;
            }

            var settings = ChatAssistantSettings.Load();
            if (string.IsNullOrWhiteSpace(settings.Model))
            {
                StatusText.Text = "Choose a model in the assistant pane first.";
                return;
            }

            _running = true;
            _cancellation = new CancellationTokenSource();
            RunButton.IsEnabled = false;
            ApplyButton.IsEnabled = false;
            ResultBox.Text = string.Empty;
            StatusText.Text = $"Asking {settings.Model}…";

            var builder = new StringBuilder();

            try
            {
                using var provider = ChatProviderRegistry.Create(settings);

                var request = new ChatRequest(
                    settings.Model,
                    [new ChatMessage { Role = "user", Content = BuildPrompt() }],
                    settings.SystemPrompt);

                await foreach (var evt in provider.StreamAsync(request, _cancellation.Token))
                {
                    if (evt is null)
                    {
                        continue;
                    }

                    switch (evt.Kind)
                    {
                        case ChatStreamKind.Delta:
                            builder.Append(evt.Text);
                            ResultBox.Text = builder.ToString();
                            ResultBox.ScrollToEnd();
                            break;

                        case ChatStreamKind.Error:
                            StatusText.Text = evt.Error ?? "The model returned an error.";
                            break;
                    }
                }

                if (builder.Length > 0)
                {
                    StatusText.Text = $"{CountWords(builder.ToString()):N0} words returned. Review the text, then Apply.";
                    ApplyButton.IsEnabled = true;
                }
                else if (string.IsNullOrEmpty(StatusText.Text))
                {
                    StatusText.Text = "The model returned an empty reply.";
                }
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Cancelled.";
            }
            catch (ChatProviderException exception)
            {
                StatusText.Text = exception.Message;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                StatusText.Text = "The request failed: " + exception.Message;
            }
            finally
            {
                _cancellation?.Dispose();
                _cancellation = null;
                _running = false;
                RunButton.IsEnabled = true;
            }
        }

        private string BuildPrompt()
        {
            var instruction = InstructionBox.Text.Trim();
            return instruction.Length == 0
                ? _sourceText
                : instruction + "\n\n" + _sourceText;
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ResultBox.Text))
            {
                StatusText.Text = "Run the model first, or type the text to apply.";
                return;
            }

            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        private void SectionAiWindow_Closing(object? sender, CancelEventArgs e) => _cancellation?.Cancel();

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
    }
}
