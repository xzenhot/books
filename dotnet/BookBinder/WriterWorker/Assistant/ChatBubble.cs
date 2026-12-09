using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WriterWorker.Assistant;

/// <summary>What a transcript row represents. Drives the bubble styling in the view.</summary>
public enum ChatBubbleKind
{
    User,
    Assistant,
    System,
    Thinking,
    Tool,
    Error
}

/// <summary>
/// A single row in the transcript. The model's turn is streamed into <see cref="Text"/>, so the class has
/// to notify while the request is still running; the payload itself lives in the XZen
/// <c>ChatMessage</c> history the view model keeps alongside.
/// </summary>
public sealed class ChatBubble : INotifyPropertyChanged
{
    private string _text;
    private string _detail = string.Empty;

    public ChatBubble(ChatBubbleKind kind, string text = "")
    {
        Kind = kind;
        _text = text ?? string.Empty;
    }

    public ChatBubbleKind Kind { get; }

    public DateTime CreatedAt { get; } = DateTime.Now;

    public string Text
    {
        get => _text;
        set
        {
            value ??= string.Empty;
            if (_text == value) return;
            _text = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Secondary line: reasoning text for <see cref="ChatBubbleKind.Thinking"/>, the raw
    /// arguments for <see cref="ChatBubbleKind.Tool"/>.</summary>
    public string Detail
    {
        get => _detail;
        set
        {
            value ??= string.Empty;
            if (_detail == value) return;
            _detail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDetail));
        }
    }

    public bool HasDetail => _detail.Length > 0;

    public bool IsEmpty => _text.Length == 0;

    public bool IsUser => Kind == ChatBubbleKind.User;

    public bool IsAssistant => Kind == ChatBubbleKind.Assistant;

    public bool IsTool => Kind == ChatBubbleKind.Tool;

    public bool IsThinking => Kind == ChatBubbleKind.Thinking;

    public bool IsError => Kind == ChatBubbleKind.Error;

    /// <summary>Tool and thinking rows render as a narrow, muted strip rather than a bubble.</summary>
    public bool IsAuxiliary => Kind is ChatBubbleKind.Tool or ChatBubbleKind.Thinking;

    public string Author => Kind switch
    {
        ChatBubbleKind.User => "You",
        ChatBubbleKind.Assistant => "Assistant",
        ChatBubbleKind.System => "System",
        ChatBubbleKind.Thinking => "Thinking",
        ChatBubbleKind.Tool => "Tool",
        _ => "Error"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
