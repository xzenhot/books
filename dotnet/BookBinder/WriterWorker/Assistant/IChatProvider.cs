namespace WriterWorker.Assistant;

/// <summary>One request to a model host.</summary>
/// <param name="Model">Model name as the host knows it, e.g. <c>llama3.2:latest</c>.</param>
/// <param name="Messages">Conversation so far, oldest first.</param>
/// <param name="SystemPrompt">Optional instruction prepended to the conversation.</param>
public sealed record ChatRequest(string Model, IReadOnlyList<ChatMessage> Messages, string? SystemPrompt = null);

/// <summary>
/// A model host the assistant can talk to. Implementations translate <see cref="ChatRequest"/> into the
/// host's wire format; the view model only sees text chunks.
/// </summary>
public interface IChatProvider
{
    /// <summary>Stable identifier used in settings, e.g. <c>ollama</c>.</summary>
    string Id { get; }

    /// <summary>Name shown in the UI, e.g. <c>Ollama</c>.</summary>
    string DisplayName { get; }

    /// <summary>Base address the provider talks to.</summary>
    string Endpoint { get; }

    /// <summary>Models currently installed on the host, in host order.</summary>
    Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams the reply as text deltas. The enumerable completes when the model stops writing; cancelling
    /// <paramref name="cancellationToken"/> aborts the HTTP request.
    /// </summary>
    IAsyncEnumerable<string> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);
}

/// <summary>A provider failure whose message is safe and useful to show to the user.</summary>
public sealed class ChatProviderException : Exception
{
    public ChatProviderException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
