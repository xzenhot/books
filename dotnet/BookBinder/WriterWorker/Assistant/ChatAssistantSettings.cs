using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using WriterWorker.Ctl;

namespace WriterWorker.Assistant;

/// <summary>
/// Assistant preferences, persisted next to the other binder settings in <c>~\.binder\assistant.json</c>.
/// </summary>
public sealed class ChatAssistantSettings
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Model host id, e.g. <c>ollama</c>.</summary>
    public string Provider { get; set; } = ChatProviderRegistry.DefaultProviderId;

    /// <summary>Base address of the model host.</summary>
    public string Endpoint { get; set; } = ChatProviderRegistry.DefaultEndpoint(ChatProviderRegistry.DefaultProviderId);

    /// <summary>Last model used, empty until one is chosen.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Key for the hosted backends (OpenAI, OpenRouter, NVIDIA). Ignored by Ollama.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Optional instruction prepended to every conversation.</summary>
    public string SystemPrompt { get; set; } =
        "You are the writing assistant inside LocalBookBinder, a tool for laying out and printing books. " +
        "Answer concisely and help with the book's text, structure, page setup and PDF export.";

    /// <summary>Sampling temperature forwarded to the backend.</summary>
    public double Temperature { get; set; } = 0.7;

    /// <summary>Context window requested from Ollama.</summary>
    public int NumCtx { get; set; } = 8192;

    /// <summary>Upper bound on the reply length.</summary>
    public int MaxTokens { get; set; } = 2048;

    /// <summary>When true the assistant may call tools (read files, list the workspace, …).</summary>
    public bool ToolsEnabled { get; set; }

    /// <summary>When true the <c>write_file</c> tool is offered as well.</summary>
    public bool AllowFileWrite { get; set; }

    /// <summary>
    /// Folder the assistant is allowed to look at, normally the folder the shell has open. Empty means no
    /// workspace, in which case the file tools are not offered at all — the agent never reads outside it.
    /// </summary>
    public string WorkspaceRoot { get; set; } = string.Empty;

    /// <summary>How many model turns a single agent request may take.</summary>
    public int MaxAgentSteps { get; set; } = 6;

    public static string FilePath => AppStorage.PathFor(AppStorage.AssistantFileName);

    /// <summary>
    /// Absolute folder the tools operate in, or an empty string when no workspace is open. There is no
    /// fallback: without a workspace the assistant gets no file access rather than access to a guessed folder.
    /// </summary>
    public string ResolveWorkspaceRoot()
    {
        if (string.IsNullOrWhiteSpace(WorkspaceRoot))
        {
            return string.Empty;
        }

        try
        {
            var full = Path.GetFullPath(WorkspaceRoot.Trim());
            return Directory.Exists(full) ? full : string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return string.Empty;
        }
    }

    public static ChatAssistantSettings Load()
    {
        var path = FilePath;

        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(json) &&
                    JsonSerializer.Deserialize<ChatAssistantSettings>(json, SerializerOptions) is { } loaded)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Corrupt or unreadable settings must not stop the pane from opening.
        }

        return new ChatAssistantSettings();
    }

    public void Save()
    {
        try
        {
            Normalize();
            Directory.CreateDirectory(AppStorage.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SerializerOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Persisting preferences is best effort.
        }
    }

    private void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Provider))
        {
            Provider = ChatProviderRegistry.DefaultProviderId;
        }

        Provider = Provider.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            Endpoint = ChatProviderRegistry.DefaultEndpoint(Provider);
        }

        Model ??= string.Empty;
        SystemPrompt ??= string.Empty;
        ApiKey ??= string.Empty;
        WorkspaceRoot ??= string.Empty;

        if (double.IsNaN(Temperature) || Temperature < 0 || Temperature > 2)
        {
            Temperature = 0.7;
        }

        if (NumCtx < 512)
        {
            NumCtx = 8192;
        }

        if (MaxTokens < 64)
        {
            MaxTokens = 2048;
        }

        if (MaxAgentSteps < 1 || MaxAgentSteps > 24)
        {
            MaxAgentSteps = 6;
        }
    }
}
