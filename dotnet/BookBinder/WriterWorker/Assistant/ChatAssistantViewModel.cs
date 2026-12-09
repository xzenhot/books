using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;

namespace WriterWorker.Assistant;

/// <summary>
/// Drives the assistant pane: keeps the conversation, talks to the configured model host and streams the
/// reply into the last <see cref="ChatMessage"/> so the bubble grows while the model writes.
/// </summary>
public sealed class ChatAssistantViewModel : INotifyPropertyChanged
{
    private readonly ChatAssistantSettings _settings;
    private readonly IChatProvider _provider;

    private CancellationTokenSource? _cancellation;
    private string _input = string.Empty;
    private string? _selectedModel;
    private string _status = string.Empty;
    private bool _isBusy;

    public ChatAssistantViewModel()
        : this(ChatAssistantSettings.Load())
    {
    }

    public ChatAssistantViewModel(ChatAssistantSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _provider = ChatProviderRegistry.Create(settings.Provider, settings.Endpoint);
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

    public ObservableCollection<ChatMessage> Messages { get; } = [];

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
        Messages.Add(new ChatMessage(ChatRole.User, text));

        var reply = new ChatMessage(ChatRole.Assistant, string.Empty);
        Messages.Add(reply);
        ContentChanged?.Invoke(this, EventArgs.Empty);

        var history = new List<ChatMessage>(Messages.Count);
        foreach (var message in Messages)
        {
            if (!ReferenceEquals(message, reply))
            {
                history.Add(message);
            }
        }

        _cancellation = new CancellationTokenSource();
        IsBusy = true;
        Status = $"Waiting for {_selectedModel}…";

        var builder = new StringBuilder();

        try
        {
            var request = new ChatRequest(_selectedModel!, history, _settings.SystemPrompt);

            await foreach (var chunk in _provider.StreamAsync(request, _cancellation.Token))
            {
                builder.Append(chunk);
                reply.Text = builder.ToString();
                ContentChanged?.Invoke(this, EventArgs.Empty);
            }

            Status = builder.Length == 0
                ? "The model returned an empty reply."
                : $"{_selectedModel} · {builder.Length} characters";
        }
        catch (OperationCanceledException)
        {
            reply.Text = builder.Length == 0 ? "(cancelled)" : builder + Environment.NewLine + Environment.NewLine + "(cancelled)";
            Status = "Cancelled.";
        }
        catch (Exception ex)
        {
            var message = ex is ChatProviderException ? ex.Message : $"Request failed: {ex.Message}";
            reply.Text = builder.Length == 0
                ? message
                : builder + Environment.NewLine + Environment.NewLine + message;
            Status = "Request failed.";
        }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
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
        Status = Models.Count == 0
            ? Status
            : $"Connected to {_provider.DisplayName} at {_provider.Endpoint}";
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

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
