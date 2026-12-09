using XZen.AI.Workflows.genai;
using XZen.AI.Workflows.genai.agent;
using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Assistant;

/// <summary>
/// Maps the provider ids the pane understands onto <c>XZen.AI.Client</c> SDK types and builds the
/// matching <see cref="GenAIChatProvider"/>. Adding a backend means adding one entry here, nothing else.
/// </summary>
public static class ChatProviderRegistry
{
    public const string DefaultProviderId = "ollama";

    private static readonly string[] Ids = ["ollama", "openai", "openrouter", "nvidia", "localai"];

    public static IReadOnlyList<string> KnownProviders => Ids;

    public static string DisplayName(string? providerId) => Normalize(providerId) switch
    {
        "openai" => "OpenAI",
        "openrouter" => "OpenRouter",
        "nvidia" => "NVIDIA NIM",
        "localai" => "LocalAI",
        _ => "Ollama"
    };

    public static string DefaultEndpoint(string? providerId) => Normalize(providerId) switch
    {
        "openai" => "https://api.openai.com",
        "openrouter" => "https://openrouter.ai/api",
        "nvidia" => "https://integrate.api.nvidia.com",
        _ => "http://localhost:11434"
    };

    public static bool RequiresApiKey(string? providerId)
        => Normalize(providerId) is "openai" or "openrouter" or "nvidia";

    /// <summary>Builds the provider described by <paramref name="settings"/>.</summary>
    public static GenAIChatProvider Create(ChatAssistantSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var id = Normalize(settings.Provider);
        var endpoint = string.IsNullOrWhiteSpace(settings.Endpoint)
            ? DefaultEndpoint(id)
            : settings.Endpoint.Trim();

        var credential = new GenAICredential
        {
            Name = $"writer-assistant-{id}",
            SdkType = id,
            Model = settings.Model,
            Url = endpoint,
            ApiKey = string.IsNullOrWhiteSpace(settings.ApiKey) ? null : settings.ApiKey.Trim(),
            TimeoutSeconds = 900,
            Config = BuildConfig(id, settings)
        };

        GenAIClient client;
        try
        {
            client = GenAIFactory.CreateClientFromCredential(credential, $"assistant-{id}");
        }
        catch (Exception ex)
        {
            throw new ChatProviderException($"{DisplayName(id)} is not available: {ex.Message}", ex);
        }

        return new GenAIChatProvider(
            client,
            id,
            DisplayName(id),
            endpoint,
            settings.Model,
            BuildTools(settings));
    }

    private static Dictionary<string, string> BuildConfig(string id, ChatAssistantSettings settings)
    {
        var config = new Dictionary<string, string>
        {
            ["temperature"] = settings.Temperature.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            ["num_ctx"] = settings.NumCtx.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["num_predict"] = settings.MaxTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["max_tokens"] = settings.MaxTokens.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        if (id == "openai")
        {
            config["path"] = "/v1/chat/completions";
        }
        else if (id == "openrouter")
        {
            config["path"] = "/v1/chat/completions";
        }

        return config;
    }

    /// <summary>
    /// The tool set for <paramref name="settings"/>, or an empty list when tools are off or no workspace is
    /// open. Public so the pane can retarget the sandbox when the user opens another folder.
    /// </summary>
    public static IReadOnlyList<IAgentTool> BuildTools(ChatAssistantSettings settings)
    {
        if (!settings.ToolsEnabled)
        {
            return [];
        }

        // No workspace means no file access. The tools are confined to this root, so offering them without
        // one would let the model guess at paths anywhere on the machine.
        var root = settings.ResolveWorkspaceRoot();
        if (root.Length == 0)
        {
            return [];
        }

        try
        {
            return new FileSystemTools(root, settings.AllowFileWrite).Create();
        }
        catch (Exception)
        {
            // A missing workspace must not take the whole pane down; the assistant simply runs without tools.
            return [];
        }
    }

    private static string Normalize(string? providerId)
        => string.IsNullOrWhiteSpace(providerId) ? DefaultProviderId : providerId.Trim().ToLowerInvariant();
}
