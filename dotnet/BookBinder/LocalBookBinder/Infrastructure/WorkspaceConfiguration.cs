using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalBookBinder.Infrastructure;

/// <summary>
/// The workspace configuration of the repository, <c>writer\config.json</c>: the file that states
/// where the workspace starts. The file belongs to the writer pipeline and holds far more than this
/// application reads, so only the <c>application.workspaceStartPath</c> node is ever written and
/// every other node is left exactly as it was found. A configuration that does not exist is never
/// created here, because a stub without the pipeline sections would be worse than no file at all.
/// </summary>
internal static class WorkspaceConfiguration
{
    /// <summary>Section and node that hold the folder the workspace opens on.</summary>
    private const string ApplicationSection = "application";
    private const string StartPathNode = "workspaceStartPath";

    private const string FileName = "config.json";

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// The configuration file of the writer command line: the <c>writer\config.json</c> of the
    /// repository, or the <c>config.json</c> beside <c>book.ps1</c> when the writer folder itself was
    /// found. Null when no writer command line sits above the application.
    /// </summary>
    public static string? FilePath
    {
        get
        {
            var root = WriterCommandRunner.FindRoot(AppContext.BaseDirectory)
                ?? WriterCommandRunner.FindRoot(Environment.CurrentDirectory);

            if (root is null)
            {
                return null;
            }

            var beside = Path.Combine(root, FileName);
            var nested = Path.Combine(root, "writer", FileName);

            if (File.Exists(beside))
            {
                return beside;
            }

            if (File.Exists(nested))
            {
                return nested;
            }

            return string.Equals(Path.GetFileName(root), "writer", StringComparison.OrdinalIgnoreCase)
                ? beside
                : nested;
        }
    }

    /// <summary>
    /// The folder the workspace opens on, or null when the configuration is missing, unreadable or
    /// states no folder.
    /// </summary>
    public static string? ReadStartPath()
    {
        if (FilePath is not { } path)
        {
            return null;
        }

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var configuration = JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions);
            return Text(configuration?[ApplicationSection]?[StartPathNode]);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Stores <paramref name="folder"/> as the folder the workspace opens on. Returns false when the
    /// configuration is missing or cannot be written, in which case the file is left untouched.
    /// </summary>
    public static bool WriteStartPath(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || FilePath is not { } path || !File.Exists(path))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is not JsonObject configuration)
            {
                return false;
            }

            if (configuration[ApplicationSection] is not JsonObject application)
            {
                application = new JsonObject();
                configuration[ApplicationSection] = application;
            }

            if (string.Equals(Text(application[StartPathNode]), folder, StringComparison.Ordinal))
            {
                return true;
            }

            application[StartPathNode] = folder;
            File.WriteAllText(path, configuration.ToJsonString(WriteOptions) + Environment.NewLine);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The text of a node, or null when the node is missing or does not hold text.</summary>
    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;
}
