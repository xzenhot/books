using System.Text.Json;
using System.Text.Json.Serialization;

namespace WriterWorker.Parser.PipelineParser.Models;

internal sealed class ProgressChapterModel
{
    [JsonPropertyName("chapter_number")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? ChapterNumber { get; set; }

    [JsonPropertyName("topic")]
    public string? Topic { get; set; }

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("file_path")]
    public string? FilePath { get; set; }

    [JsonPropertyName("completed_date")]
    public string? CompletedDate { get; set; }

    [JsonPropertyName("written")]
    public bool? Written { get; set; }

    [JsonPropertyName("validated")]
    public bool? Validated { get; set; }

    [JsonPropertyName("published")]
    public bool? Published { get; set; }

    /// <summary>Version folder the chapter was published in (<c>3</c> or <c>"version3"</c>).</summary>
    [JsonPropertyName("published_version")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string? PublishedVersion { get; set; }

    [JsonPropertyName("published_sha256")]
    public string? PublishedSha256 { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; set; }
}
