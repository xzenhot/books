using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WriterWorker.Assistant;

/// <summary>Who wrote a chat turn.</summary>
public enum ChatRole
{
    System,
    User,
    Assistant
}

/// <summary>
/// One turn of the conversation. <see cref="Text"/> is mutable because the assistant reply is filled in
/// chunk by chunk while the model is still writing.
/// </summary>
public sealed class ChatMessage : INotifyPropertyChanged
{
    private string _text;

    public ChatMessage(ChatRole role, string text)
    {
        Role = role;
        _text = text;
    }

    public ChatRole Role { get; }

    public DateTime CreatedAt { get; } = DateTime.Now;

    public string Text
    {
        get => _text;
        set
        {
            if (string.Equals(_text, value, StringComparison.Ordinal)) return;
            _text = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsUser => Role == ChatRole.User;

    public bool IsEmpty => _text.Length == 0;

    /// <summary>Label shown above the bubble.</summary>
    public string Author => Role switch
    {
        ChatRole.User => "You",
        ChatRole.Assistant => "Assistant",
        _ => "System"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
