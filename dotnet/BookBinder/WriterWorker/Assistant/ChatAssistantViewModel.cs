using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;

using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Assistant;

/// <summary>
/// Drives the assistant pane. The transcript is a list of <see cref="ChatBubble"/> rows the view can render,
/// while the conversation actually sent back to the model is the XZen <see cref="ChatMessage"/> list kept
/// alongside it — the two are appended together so a bubble can be restyled without losing protocol fidelity.
/// </summary>
public sealed class ChatAssistantViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ChatAssistantSettings _settings;
    private readonly List<ChatMessage> _conversation = [];
    private readonly StringBuilder _pendingThinking = new();

    private IChatProvider _provider;

    private CancellationTokenSource? _cancellation;
    private ChatBubble? _reply;
    private string _input = string.Empty;
    private string? _selectedModel;
    private string _status = string.Empty;
    private bool _isBusy;
    private bool _disposed;

    public ChatAssistantViewModel()
        : this(ChatAssistantSettings.Load())
    {
    }

    public ChatAssistantViewModel(ChatAssistantSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _provider = ChatProviderRegistry.Create(settings);
        _selectedModel = string.IsNullOrWhiteSpace(settings.Model) ? null : settings.Model;
        _status = $"Connecting to {_provider.DisplayName}…";

        SendCommand = new RelayCommand(() => _ = SendAsync(), () => CanSend);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        ClearCommand = new RelayCommand(Clear, () => HasMessages);
        RefreshModelsCommand = new RelayCommand(() => _ = RefreshModelsAsync(), () => !IsBusy);

        Messages.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasMessages));
            RelayCommand.RaiseCanExecuteChanged();
        };

        _ = RefreshModelsAsync();
    }

    /// <summary>Raised whenever the conversation grows, so the view can keep the newest turn in sight.</summary>
    public event EventHandler? ContentChanged;

    public ObservableCollection<ChatBubble> Messages { get; } = [];

    /// <summary>Models installed on the host, in host order.</summary>
    public ObservableCollection<string> Models { get; } = [];

    public ICommand SendCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand ClearCommand { get; }

    public ICommand RefreshModelsCommand { get; }

    public string ProviderName => _provider.DisplayName;

    public string Endpoint => _provider.Endpoint;

    /// <summary>Text of the composer.</summary>
    public string Input
    {
        get => _input;
        set
        {
            if (!Set(ref _input, value)) return;
            OnPropertyChanged(nameof(CanSend));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (!Set(ref _selectedModel, value)) return;
            _settings.Model = value ?? string.Empty;
            _settings.Save();
            OnPropertyChanged(nameof(CanSend));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Lets the model read the workspace while answering.</summary>
    public bool ToolsEnabled
    {
        get => _settings.ToolsEnabled;
        set
        {
            if (_settings.ToolsEnabled == value) return;
            _settings.ToolsEnabled = value;
            _settings.Save();
            RebuildProvider();
            OnPropertyChanged();
        }
    }

    /// <summary>True when the bound backend can actually run tools, so the toggle can be disabled.</summary>
    public bool CanUseTools => _provider.SupportsTools;

    /// <summary>One line describing what the pane is doing or why it is idle.</summary>
    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanSend));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool HasMessages => Messages.Count > 0;

    public bool CanSend => !IsBusy && !string.IsNullOrWhiteSpace(_input) && !string.IsNullOrWhiteSpace(_selectedModel);

    /// <summary>Loads the model list from the host, degrading to a status message when it is unreachable.</summary>
    public async Task RefreshModelsAsync()
    {
        if (IsBusy) return;

        try
        {
            Status = $"Connecting to {_provider.DisplayName}…";
            var models = await _provider.GetModelsAsync().ConfigureAwait(true);

            Models.Clear();
            foreach (var model in models)
            {
                Models.Add(model);
            }

            if (Models.Count == 0)
            {
                Status = $"{_provider.DisplayName} is running but has no models. Pull one with: ollama pull llama3.2";
                return;
            }

            if (_selectedModel is null || !Models.Contains(_selectedModel))
            {
                SelectedModel = Models[0];
            }

            Status = $"Connected to {_provider.DisplayName} at {_provider.Endpoint}";
        }
        catch (ChatProviderException ex)
        {
            Models.Clear();
            Status = ex.Message;
        }
        catch (Exception ex)
        {
            Models.Clear();
            Status = $"{_provider.DisplayName} unavailable: {ex.Message}";
        }
    }

    /// <summary>Sends the composer text and streams the reply into the transcript.</summary>
    public async Task SendAsync()
    {
        var text = _input.Trim();
        if (text.Length == 0 || IsBusy) return;

        if (string.IsNullOrWhiteSpace(_selectedModel))
        {
            Status = "Choose a model before sending a message.";
            return;
        }

        Input = string.Empty;

        Messages.Add(new ChatBubble(ChatBubbleKind.User, text));
        _conversation.Add(new ChatMessage { Role = "user", Content = text });

        _reply = new ChatBubble(ChatBubbleKind.Assistant);
        Messages.Add(_reply);
        _pendingThinking.Clear();
        ContentChanged?.Invoke(this, EventArgs.Empty);

        _cancellation = new CancellationTokenSource();
        IsBusy = true;
        Status = $"Waiting for {_selectedModel}…";

        var builder = new StringBuilder();
        var usage = new ChatUsage();
        var steps = 0;

        try
        {
            var request = new ChatRequest(_selectedModel!, _conversation.ToList(), _settings.SystemPrompt);
            var stream = _settings.ToolsEnabled && _provider.SupportsTools && _provider.Tools.Count > 0
                ? _provider.StreamAgentAsync(request, _settings.MaxAgentSteps, _cancellation.Token)
                : _provider.StreamAsync(request, _cancellation.Token);

            await foreach (var evt in stream.ConfigureAwait(true))
            {
                if (evt is null) continue;

                switch (evt.Kind)
                {
                    case ChatStreamKind.Delta:
                        AppendReply(builder, evt.Text);
                        break;

                    case ChatStreamKind.Thinking:
                        if (!string.IsNullOrEmpty(evt.Thinking))
                        {
                            _pendingThinking.Append(evt.Thinking);
                            if (_reply is not null)
                            {
                                _reply.Detail = _pendingThinking.ToString();
                            }
                        }

                        break;

                    case ChatStreamKind.ToolCall:
                        AppendToolCall(evt.ToolCall, evt.Step);
                        // The next step's prose belongs in its own bubble.
                        _reply = null;
                        break;

                    case ChatStreamKind.Usage:
                        if (evt.Usage is not null)
                        {
                            usage = evt.Usage;
                        }

                        break;

                    case ChatStreamKind.Done:
                        steps = evt.Step;
                        if (evt.Usage is not null)
                        {
                            usage = evt.Usage;
                        }

                        break;

                    case ChatStreamKind.Error:
                        Messages.Add(new ChatBubble(ChatBubbleKind.Error, evt.Error ?? "The model returned an error."));
                        Status = "Request failed.";
                        break;
                }

                ContentChanged?.Invoke(this, EventArgs.Empty);
            }

            if (builder.Length > 0)
            {
                _conversation.Add(new ChatMessage
                {
                    Role = "assistant",
                    Content = builder.ToString(),
                    Thinking = _pendingThinking.Length > 0 ? _pendingThinking.ToString() : null
                });
            }

            Status = builder.Length == 0
                ? "The model returned an empty reply."
                : DescribeUsage(_selectedModel!, builder.Length, steps, usage);
        }
        catch (OperationCanceledException)
        {
            FinishInterrupted(builder, "(cancelled)");
            Status = "Cancelled.";
        }
        catch (ChatProviderException ex)
        {
            FinishInterrupted(builder, ex.Message);
            Status = "Request failed.";
        }
        catch (Exception ex)
        {
            FinishInterrupted(builder, $"Request failed: {ex.Message}");
            Status = "Request failed.";
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            _reply = null;
            IsBusy = false;
            ContentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Aborts the running request, keeping whatever the model already produced.</summary>
    public void Stop()
    {
        try
        {
            _cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The request finished between the click and the cancel.
        }
    }

    /// <summary>Empties the transcript; the model selection is kept.</summary>
    public void Clear()
    {
        if (IsBusy)
        {
            Stop();
        }

        Messages.Clear();
        _conversation.Clear();
        _pendingThinking.Clear();
        _reply = null;

        Status = Models.Count == 0
            ? Status
            : $"Connected to {_provider.DisplayName} at {_provider.Endpoint}";

        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();
        _provider.Dispose();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void AppendReply(StringBuilder builder, string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        builder.Append(chunk);

        // The first delta after a tool call opens a fresh bubble.
        if (_reply is null)
        {
            _reply = new ChatBubble(ChatBubbleKind.Assistant);
            Messages.Add(_reply);
        }

        _reply.Text = builder.ToString();
    }

    private void AppendToolCall(ToolCall? call, int step)
    {
        if (call is null) return;

        var bubble = new ChatBubble(ChatBubbleKind.Tool, call.ToString())
        {
            Detail = string.IsNullOrWhiteSpace(call.Arguments) ? string.Empty : call.Arguments
        };

        if (step > 0)
        {
            bubble.Detail = bubble.Detail.Length == 0
                ? $"step {step}"
                : $"step {step} · {bubble.Detail}";
        }

        Messages.Add(bubble);
    }

    private void FinishInterrupted(StringBuilder builder, string note)
    {
        if (_reply is null)
        {
            Messages.Add(new ChatBubble(ChatBubbleKind.Error, note));
            return;
        }

        _reply.Text = builder.Length == 0
            ? note
            : builder + Environment.NewLine + Environment.NewLine + note;
    }

    private static string DescribeUsage(string model, int characters, int steps, ChatUsage usage)
    {
        var builder = new StringBuilder();
        builder.Append(model).Append(" · ").Append(characters).Append(" characters");

        if (usage is not null && usage.TotalTokens > 0)
        {
            builder.Append(" · ").Append(usage.TotalTokens).Append(" tokens");
        }

        if (steps > 1)
        {
            builder.Append(" · ").Append(steps).Append(" steps");
        }

        return builder.ToString();
    }

    private void RebuildProvider()
    {
        if (IsBusy) return;

        try
        {
            _provider.Dispose();
        }
        catch (Exception)
        {
            // Disposal is best effort; a new provider replaces this one either way.
        }

        try
        {
            _provider = ChatProviderRegistry.Create(_settings);
        }
        catch (ChatProviderException ex)
        {
            Status = ex.Message;
            OnPropertyChanged(nameof(ProviderName));
            OnPropertyChanged(nameof(Endpoint));
            OnPropertyChanged(nameof(CanUseTools));
            return;
        }

        OnPropertyChanged(nameof(ProviderName));
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(CanUseTools));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
