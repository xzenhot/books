using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;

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

    // A local model can emit hundreds of chunks per second. Re-laying out a wrapping TextBlock per chunk is
    // what froze the pane, so the loop only appends to these buffers and the render timer pushes them to the
    // bound bubbles at a rate the UI can actually keep up with.
    private readonly StringBuilder _turnText = new();
    private readonly StringBuilder _turnThinking = new();
    private readonly StringBuilder _replyText = new();
    private readonly StringBuilder _thinkingText = new();
    private readonly DispatcherTimer _renderTimer;

    private IChatProvider _provider;

    private ChatSession _session;
    private CancellationTokenSource? _cancellation;
    private ChatBubble? _reply;
    private bool _replyTextDirty;
    private bool _thinkingDirty;
    private string _input = string.Empty;
    private string? _selectedModel;
    private string? _workspace;
    private bool _toolsStale;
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
        _workspace = NormalizeWorkspace(settings.WorkspaceRoot);
        _selectedModel = string.IsNullOrWhiteSpace(settings.Model) ? null : settings.Model;
        _status = $"Connecting to {_provider.DisplayName}…";

        // Every launch starts its own session, so a conversation is never mixed into an earlier one.
        _session = new ChatSession { Name = ChatHistoryStore.CreateSession() };

        // Background priority means the flush only runs once input and rendering have been serviced.
        _renderTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _renderTimer.Tick += (_, _) => FlushStreaming();

        SendCommand = new RelayCommand(() => _ = SendAsync(), () => CanSend);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        ClearCommand = new RelayCommand(Clear, () => HasMessages);
        NewSessionCommand = new RelayCommand(NewSession, () => !IsBusy);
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

    public ICommand NewSessionCommand { get; }

    public ICommand RefreshModelsCommand { get; }

    /// <summary>Name of the current session, which is also the name of its folder under the history root.</summary>
    public string SessionName => _session.Name;

    /// <summary>Folder the current session is written to.</summary>
    public string SessionFolder => ChatHistoryStore.FolderOf(_session.Name);

    /// <summary>
    /// Folder the shell has open. The assistant is confined to it: its file tools refuse anything outside,
    /// and the model is told about it in the system prompt.
    /// </summary>
    public string? Workspace
    {
        get => _workspace;
        private set
        {
            if (!Set(ref _workspace, value)) return;
            OnPropertyChanged(nameof(HasWorkspace));
            OnPropertyChanged(nameof(WorkspaceLabel));
            OnPropertyChanged(nameof(WorkspaceHint));
            OnPropertyChanged(nameof(CanUseTools));
        }
    }

    /// <summary>False when no folder is open, in which case the assistant gets no file access at all.</summary>
    public bool HasWorkspace => _workspace is not null;

    /// <summary>Short name of the workspace for the status bar.</summary>
    public string WorkspaceLabel => _workspace is null
        ? "no workspace"
        : Path.GetFileName(_workspace.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name
            ? name
            : _workspace;

    public string WorkspaceHint => _workspace is null
        ? "Open a folder to let the assistant read it"
        : $"The assistant may only read files under {_workspace}";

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
            ApplyWorkspaceTools();
            OnPropertyChanged();
        }
    }

    /// <summary>True when the bound backend can run tools and there is a folder to confine them to.</summary>
    public bool CanUseTools => _provider.SupportsTools && HasWorkspace;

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

            if (_selectedModel is null || !Models.Contains(_selectedModel) || ShouldUpgradeGemma(_selectedModel))
            {
                SelectedModel = PreferredModel();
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

    /// <summary>The newest gemma generation installed, falling back to the first model the host lists.</summary>
    private string PreferredModel() => NewestGemma() ?? Models[0];

    /// <summary>True when the saved model is a gemma that is not the newest gemma the host offers.</summary>
    private bool ShouldUpgradeGemma(string model)
    {
        var newest = NewestGemma();
        return newest is not null && GemmaVersion(model) > 0 && !string.Equals(model, newest, StringComparison.Ordinal);
    }

    /// <summary>
    /// Highest gemma generation in <see cref="Models"/>. Within a generation a local tag wins over a
    /// <c>:cloud</c> one and the <c>:latest</c> tag wins over a sized variant, so <c>gemma4:latest</c> beats
    /// <c>gemma4:12b</c>.
    /// </summary>
    private string? NewestGemma() => Models
        .Where(m => GemmaVersion(m) > 0)
        .OrderByDescending(GemmaVersion)
        .ThenBy(m => m.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
        .ThenBy(m => m.EndsWith(":latest", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(m => m, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault();

    /// <summary>Generation parsed from a tag such as <c>gemma4:12b</c>; 0 when the name is not a gemma model.</summary>
    private static int GemmaVersion(string model)
    {
        const string prefix = "gemma";

        if (!model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return 0;

        var start = prefix.Length;
        var end = start;
        while (end < model.Length && char.IsAsciiDigit(model[end])) end++;

        if (end == start) return 0;
        if (end < model.Length && model[end] is not (':' or '-' or '.')) return 0;

        return int.TryParse(model.AsSpan(start, end - start), out var version) ? version : 0;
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

        _turnText.Clear();
        _turnThinking.Clear();
        _replyText.Clear();
        _thinkingText.Clear();
        _replyTextDirty = false;
        _thinkingDirty = false;
        SaveSession();
        ContentChanged?.Invoke(this, EventArgs.Empty);

        _cancellation = new CancellationTokenSource();
        IsBusy = true;
        Status = $"Waiting for {_selectedModel}…";
        _renderTimer.Start();

        var usage = new ChatUsage();
        var steps = 0;

        try
        {
            var request = new ChatRequest(_selectedModel!, _conversation.ToList(), BuildSystemPrompt());
            var stream = _settings.ToolsEnabled && _provider.SupportsTools && _provider.Tools.Count > 0
                ? _provider.StreamAgentAsync(request, _settings.MaxAgentSteps, _cancellation.Token)
                : _provider.StreamAsync(request, _cancellation.Token);

            await foreach (var evt in stream.ConfigureAwait(true))
            {
                if (evt is null) continue;

                switch (evt.Kind)
                {
                    case ChatStreamKind.Delta:
                        AppendDelta(evt.Text);
                        break;

                    case ChatStreamKind.Thinking:
                        AppendThinking(evt.Thinking);
                        break;

                    case ChatStreamKind.ToolCall:
                        FlushStreaming();
                        AppendToolCall(evt.ToolCall, evt.Step);
                        // The next step's prose belongs in its own bubble.
                        _reply = null;
                        _replyText.Clear();
                        _thinkingText.Clear();
                        _replyTextDirty = false;
                        _thinkingDirty = false;
                        ContentChanged?.Invoke(this, EventArgs.Empty);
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
                        FlushStreaming();
                        Messages.Add(new ChatBubble(ChatBubbleKind.Error, evt.Error ?? "The model returned an error."));
                        Status = "Request failed.";
                        ContentChanged?.Invoke(this, EventArgs.Empty);
                        break;
                }
            }

            FlushStreaming();

            if (_turnText.Length > 0)
            {
                _conversation.Add(new ChatMessage
                {
                    Role = "assistant",
                    Content = _turnText.ToString(),
                    Thinking = _turnThinking.Length > 0 ? _turnThinking.ToString() : null
                });
            }

            Status = _turnText.Length == 0
                ? "The model returned an empty reply."
                : DescribeUsage(_selectedModel!, _turnText.Length, steps, usage);
        }
        catch (OperationCanceledException)
        {
            FinishInterrupted("(cancelled)");
            Status = "Cancelled.";
        }
        catch (ChatProviderException ex)
        {
            FinishInterrupted(ex.Message);
            Status = "Request failed.";
        }
        catch (Exception ex)
        {
            FinishInterrupted($"Request failed: {ex.Message}");
            Status = "Request failed.";
        }
        finally
        {
            _renderTimer.Stop();
            FlushStreaming();

            _cancellation?.Dispose();
            _cancellation = null;
            _reply = null;
            IsBusy = false;

            if (_toolsStale)
            {
                _toolsStale = false;
                ApplyWorkspaceTools();
            }

            SaveSession();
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

    /// <summary>Empties the transcript of the current session and rewrites it on disk; the model selection is kept.</summary>
    public void Clear()
    {
        if (IsBusy)
        {
            Stop();
        }

        ResetTranscript();

        Status = Models.Count == 0
            ? Status
            : $"Connected to {_provider.DisplayName} at {_provider.Endpoint}";

        SaveSession();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Archives the current session and starts a new one. The previous conversation keeps its folder, so
    /// starting over never loses what was already stored.
    /// </summary>
    public void NewSession()
    {
        if (IsBusy) return;

        ResetTranscript();

        _session = new ChatSession { Name = ChatHistoryStore.CreateSession() };
        OnPropertyChanged(nameof(SessionName));
        OnPropertyChanged(nameof(SessionFolder));

        Status = Models.Count == 0
            ? Status
            : $"New session {SessionName}";

        SaveSession();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Points the assistant at the folder the shell has open. Called whenever the user opens another folder,
    /// so the agent always answers about the folder in front of them and never about a stale one.
    /// </summary>
    public void SetWorkspace(string? path)
    {
        var normalized = NormalizeWorkspace(path);
        if (string.Equals(_workspace, normalized, StringComparison.OrdinalIgnoreCase)) return;

        Workspace = normalized;
        _settings.WorkspaceRoot = normalized ?? string.Empty;
        _settings.Save();

        if (IsBusy)
        {
            // The running request keeps the root it started with; swap the tools in as soon as it finishes.
            _toolsStale = true;
        }
        else
        {
            ApplyWorkspaceTools();
        }

        Status = normalized is null
            ? "No folder is open, so the assistant has no file access."
            : $"Workspace: {normalized}";
    }

    /// <summary>Repoints the sandbox at the current workspace without recreating the model client.</summary>
    private void ApplyWorkspaceTools()
    {
        _provider.ReplaceTools(ChatProviderRegistry.BuildTools(_settings));
        OnPropertyChanged(nameof(CanUseTools));
    }

    private void ResetTranscript()
    {
        Messages.Clear();
        _conversation.Clear();
        _turnText.Clear();
        _turnThinking.Clear();
        _replyText.Clear();
        _thinkingText.Clear();
        _replyTextDirty = false;
        _thinkingDirty = false;
        _reply = null;
    }

    /// <summary>Snapshots the current state of the pane into the session folder.</summary>
    private void SaveSession()
    {
        _session.Provider = _provider.DisplayName;
        _session.Endpoint = _provider.Endpoint;
        _session.Model = _selectedModel ?? string.Empty;
        _session.SystemPrompt = BuildSystemPrompt();
        _session.Workspace = _workspace ?? string.Empty;
        _session.Messages = [.. _conversation];
        _session.Transcript =
        [
            .. Messages.Select(row => new ChatSessionRow
            {
                Kind = row.Kind.ToString(),
                Text = row.Text,
                Detail = row.Detail,
                Created = row.CreatedAt
            })
        ];

        ChatHistoryStore.Save(_session);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();
        _renderTimer.Stop();
        _provider.Dispose();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void AppendDelta(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        _turnText.Append(chunk);

        // The first delta after a tool call opens a fresh bubble.
        var bubble = EnsureReply();
        _replyText.Append(chunk);
        _replyTextDirty = true;

        if (bubble is not null)
        {
            ContentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void AppendThinking(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        _turnThinking.Append(chunk);

        var bubble = EnsureReply();
        _thinkingText.Append(chunk);
        _thinkingDirty = true;

        if (bubble is not null)
        {
            ContentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Creates the reply bubble when there is none and reports it so the view can realise the row.</summary>
    private ChatBubble? EnsureReply()
    {
        if (_reply is not null) return null;

        _reply = new ChatBubble(ChatBubbleKind.Assistant);
        _replyText.Clear();
        _thinkingText.Clear();
        Messages.Add(_reply);
        return _reply;
    }

    /// <summary>Copies the streaming buffers onto the bound bubble. Called by the render timer and on completion.</summary>
    private void FlushStreaming()
    {
        if (!_replyTextDirty && !_thinkingDirty) return;

        var bubble = _reply;
        if (bubble is null)
        {
            _replyTextDirty = false;
            _thinkingDirty = false;
            return;
        }

        if (_replyTextDirty)
        {
            _replyTextDirty = false;
            bubble.Text = _replyText.ToString();
        }

        if (_thinkingDirty)
        {
            _thinkingDirty = false;
            bubble.Detail = _thinkingText.ToString();
        }

        ContentChanged?.Invoke(this, EventArgs.Empty);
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

    private void FinishInterrupted(string note)
    {
        if (_reply is null)
        {
            Messages.Add(new ChatBubble(ChatBubbleKind.Error, note));
            return;
        }

        var text = _replyText.Length == 0
            ? note
            : _replyText + Environment.NewLine + Environment.NewLine + note;

        _replyText.Clear();
        _replyText.Append(text);
        _replyTextDirty = false;
        _reply.Text = text;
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

    /// <summary>
    /// The configured prompt plus a paragraph that pins the model to the open folder. Without it a local model
    /// happily invents absolute paths; with it, "read the manuscript" means the manuscript in the workspace.
    /// </summary>
    private string BuildSystemPrompt()
    {
        var prompt = _settings.SystemPrompt?.Trim() ?? string.Empty;

        if (_workspace is null)
        {
            return prompt +
                "\n\nNo workspace folder is open, so you have no file access. Ask the user to open a folder " +
                "before discussing the contents of any file.";
        }

        return prompt +
            $"\n\nThe workspace is the folder the user has open: {_workspace}" +
            "\nAll file paths you list, read or write are relative to that folder. You cannot see anything " +
            "outside it and you must not try: if a request needs a file elsewhere, say so and ask the user " +
            "to open that folder instead.";
    }

    /// <summary>Absolute existing folder for <paramref name="path"/>, or null when there is no usable workspace.</summary>
    private static string? NormalizeWorkspace(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var full = Path.GetFullPath(path.Trim());
            return Directory.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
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
