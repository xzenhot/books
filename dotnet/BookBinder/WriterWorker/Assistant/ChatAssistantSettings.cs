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
    public string Endpoint { get; set; } = OllamaChatProvider.DefaultEndpoint;

    /// <summary>Last model used, empty until one is chosen.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Optional instruction prepended to every conversation.</summary>
    public string SystemPrompt { get; set; } =
        "You are the writing assistant inside LocalBookBinder, a tool for laying out and printing books. " +
        "Answer concisely and help with the book's text, structure, page setup and PDF export.";

    public static string FilePath => AppStorage.PathFor(AppStorage.AssistantFileName);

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

        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            Endpoint = ChatProviderRegistry.DefaultEndpoint(Provider);
        }

        Model ??= string.Empty;
        SystemPrompt ??= string.Empty;
    }
}
