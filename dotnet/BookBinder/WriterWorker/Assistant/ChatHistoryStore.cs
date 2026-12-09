using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using WriterWorker.Ctl;

using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Assistant;

/// <summary>One transcript row as written to disk, so a session can be replayed exactly as it was seen.</summary>
public sealed class ChatSessionRow
{
    public string Kind { get; set; } = nameof(ChatBubbleKind.Assistant);

    public string Text { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;

    public DateTime Created { get; set; }
}

/// <summary>
/// One assistant session: the rows the user saw and the conversation that was actually sent to the
/// model, plus the host, model and system prompt that produced it.
/// </summary>
public sealed class ChatSession
{
    public string Name { get; set; } = string.Empty;

    public DateTime Created { get; set; } = DateTime.Now;

    public DateTime Updated { get; set; } = DateTime.Now;

    public string Provider { get; set; } = string.Empty;

    public string Endpoint { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string SystemPrompt { get; set; } = string.Empty;

    /// <summary>Folder the assistant was confined to for this session, empty when none was open.</summary>
    public string Workspace { get; set; } = string.Empty;

    /// <summary>The protocol history, including tool calls and their results.</summary>
    public List<ChatMessage> Messages { get; set; } = [];

    /// <summary>The visible transcript, including reasoning and tool rows.</summary>
    public List<ChatSessionRow> Transcript { get; set; } = [];
}

/// <summary>
/// Owns <c>~/.binder/_history</c>: every session gets a folder named after itself, and the whole
/// conversation of that session lives inside it. Starting a new session only ever adds a folder, so an
/// earlier conversation is never overwritten by a later one.
/// </summary>
public static class ChatHistoryStore
{
    /// <summary>File written inside each session folder.</summary>
    public const string SessionFileName = "session.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Root folder of every stored session.</summary>
    public static string Root => AppStorage.HistoryFolder;

    /// <summary>Folder holding the session named <paramref name="session"/>.</summary>
    public static string FolderOf(string session) => Path.Combine(Root, session);

    /// <summary>
    /// Allocates a folder named after the current time and returns the session name, which is also the
    /// folder name the pane displays. A second session in the same second gets a numeric suffix.
    /// </summary>
    public static string CreateSession()
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var name = stamp;

        for (var suffix = 2; Directory.Exists(FolderOf(name)); suffix++)
        {
            name = $"{stamp}-{suffix}";
        }

        Directory.CreateDirectory(FolderOf(name));
        return name;
    }

    /// <summary>Replaces the session snapshot on disk. A failed write leaves the previous one intact.</summary>
    public static bool Save(ChatSession session)
    {
        session.Updated = DateTime.Now;

        try
        {
            var folder = FolderOf(session.Name);
            Directory.CreateDirectory(folder);

            var path = Path.Combine(folder, SessionFileName);
            var temporary = path + ".tmp";

            File.WriteAllText(temporary, JsonSerializer.Serialize(session, SerializerOptions));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
