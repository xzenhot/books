namespace WriterWorker.Assistant;

/// <summary>
/// Creates the provider named in the assistant settings. New hosts (OpenAI-compatible endpoints, a local
/// Codex CLI bridge, …) plug in here without touching the view or the view model.
/// </summary>
public static class ChatProviderRegistry
{
    public const string DefaultProviderId = OllamaChatProvider.ProviderId;

    /// <summary>Provider ids the settings file may contain, in menu order.</summary>
    public static IReadOnlyList<string> KnownProviders { get; } = [OllamaChatProvider.ProviderId];

    /// <summary>Default endpoint used when the settings file does not name one.</summary>
    public static string DefaultEndpoint(string providerId) => providerId switch
    {
        OllamaChatProvider.ProviderId => OllamaChatProvider.DefaultEndpoint,
        _ => OllamaChatProvider.DefaultEndpoint
    };

    public static IChatProvider Create(string? providerId, string? endpoint)
    {
        var id = string.IsNullOrWhiteSpace(providerId) ? DefaultProviderId : providerId.Trim();
        var address = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint(id) : endpoint.Trim();

        return id.ToLowerInvariant() switch
        {
            OllamaChatProvider.ProviderId => new OllamaChatProvider(address),
            _ => new OllamaChatProvider(address)
        };
    }
}
