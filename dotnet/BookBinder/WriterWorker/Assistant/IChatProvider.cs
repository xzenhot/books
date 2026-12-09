using XZen.AI.Workflows.genai.agent;
using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Assistant;

/// <summary>
/// One turn of a conversation handed to a provider. The provider prepends
/// <see cref="SystemPrompt"/> and forwards the rest to the model backend.
/// </summary>
public sealed record ChatRequest(
    string Model,
    IReadOnlyList<ChatMessage> Messages,
    string? SystemPrompt = null);

/// <summary>
/// A model host the assistant pane can talk to. The implementation lives on top of
/// <c>XZen.AI.Client</c>, so the pane never parses a wire protocol itself.
/// </summary>
public interface IChatProvider : IDisposable
{
    /// <summary>Stable identifier used in settings, e.g. <c>ollama</c>.</summary>
    string Id { get; }

    /// <summary>Name shown in the pane header.</summary>
    string DisplayName { get; }

    /// <summary>Base address the provider is bound to.</summary>
    string Endpoint { get; }

    /// <summary>True when the backend accepts <see cref="ToolDefinition"/>s.</summary>
    bool SupportsTools { get; }

    /// <summary>Tools handed to the model when the agent loop is enabled. May be empty.</summary>
    IReadOnlyList<IAgentTool> Tools { get; }

    /// <summary>
    /// Swaps the tool set without rebuilding the client, which is how the pane follows the user into another
    /// workspace. Callers must not do this while a request is streaming.
    /// </summary>
    void ReplaceTools(IReadOnlyList<IAgentTool> tools);

    /// <summary>Lists the models installed on the host.</summary>
    Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>Streams a single model turn (no tool execution).</summary>
    IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);

    /// <summary>Streams a full agent loop: model turn, tool execution, follow-up turn.</summary>
    IAsyncEnumerable<ChatStreamEvent> StreamAgentAsync(ChatRequest request, int maxSteps, CancellationToken cancellationToken = default);
}

/// <summary>
/// A failure the user can act on. The message is shown verbatim in the transcript, so it must never
/// carry a stack trace or a raw payload.
/// </summary>
public sealed class ChatProviderException : Exception
{
    public ChatProviderException(string message)
        : base(message)
    {
    }

    public ChatProviderException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
