using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WriterWorker.Assistant;

/// <summary>
/// Talks to an <see href="https://ollama.com">Ollama</see> host over its local HTTP API.
/// Models come from <c>GET /api/tags</c>; replies stream from <c>POST /api/chat</c> as newline delimited JSON.
/// </summary>
public sealed class OllamaChatProvider : IChatProvider
{
    public const string ProviderId = "ollama";
    public const string DefaultEndpoint = "http://localhost:11434";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;

    public OllamaChatProvider(string? endpoint = null)
    {
        Endpoint = Normalize(endpoint);
        _http = new HttpClient
        {
            BaseAddress = new Uri(Endpoint, UriKind.Absolute),
            // Streaming replies can legitimately take minutes; cancellation is handled by the caller.
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));
    }

    public string Id => ProviderId;

    public string DisplayName => "Ollama";

    public string Endpoint { get; }

    public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http
                .GetAsync("api/tags", HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new ChatProviderException(DescribeFailure(response, body));
            }

            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var document = await JsonDocument
                .ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (!document.RootElement.TryGetProperty("models", out var models) ||
                models.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var names = new List<string>();
            foreach (var model in models.EnumerateArray())
            {
                if (model.TryGetProperty("name", out var name) &&
                    name.ValueKind == JsonValueKind.String &&
                    name.GetString() is { Length: > 0 } value)
                {
                    names.Add(value);
                }
            }

            return names;
        }
        catch (ChatProviderException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Wrap(ex);
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = new OllamaChatRequest
        {
            Model = request.Model,
            Stream = true,
            Messages = BuildMessages(request)
        };

        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        HttpResponseMessage? response = null;
        StreamReader? reader = null;

        try
        {
            try
            {
                response = await _http
                    .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw Wrap(ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new ChatProviderException(DescribeFailure(response, body));
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            reader = new StreamReader(stream, Encoding.UTF8);

            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length == 0)
                {
                    continue;
                }

                var chunk = ParseLine(line, out var isDone);
                if (chunk.Length > 0)
                {
                    yield return chunk;
                }

                if (isDone)
                {
                    break;
                }
            }
        }
        finally
        {
            reader?.Dispose();
            response?.Dispose();
        }
    }

    private static List<OllamaChatMessage> BuildMessages(ChatRequest request)
    {
        var messages = new List<OllamaChatMessage>(request.Messages.Count + 1);

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new OllamaChatMessage { Role = "system", Content = request.SystemPrompt });
        }

        foreach (var message in request.Messages)
        {
            var role = message.Role switch
            {
                ChatRole.User => "user",
                ChatRole.System => "system",
                _ => "assistant"
            };

            messages.Add(new OllamaChatMessage { Role = role, Content = message.Text });
        }

        return messages;
    }

    private static string ParseLine(string line, out bool isDone)
    {
        isDone = false;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            {
                throw new ChatProviderException(error.GetString() is { Length: > 0 } text
                    ? text
                    : "The model host reported an error.");
            }

            if (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
            {
                isDone = true;
            }

            if (root.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.Object &&
                message.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
            {
                return content.GetString() ?? string.Empty;
            }

            return string.Empty;
        }
        catch (JsonException)
        {
            // Keep-alive or diagnostic noise on the stream: nothing to render.
            return string.Empty;
        }
    }

    private static string DescribeFailure(HttpResponseMessage response, string body)
    {
        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".Trim();

        if (body.Length > 0)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.TryGetProperty("error", out var error) &&
                    error.ValueKind == JsonValueKind.String &&
                    error.GetString() is { Length: > 0 } text)
                {
                    return $"Ollama: {text}";
                }
            }
            catch (JsonException)
            {
                // Not JSON: fall through and show the status line only.
            }
        }

        return $"Ollama returned {status}.";
    }

    private ChatProviderException Wrap(Exception ex) => ex switch
    {
        ChatProviderException providerException => providerException,
        HttpRequestException or System.Net.Sockets.SocketException => new ChatProviderException(
            $"Cannot reach Ollama at {Endpoint}. Start it with \"ollama serve\".", ex),
        TaskCanceledException => new ChatProviderException(
            $"Ollama at {Endpoint} did not respond in time.", ex),
        _ => new ChatProviderException($"Ollama request failed: {ex.Message}", ex)
    };

    private static string Normalize(string? endpoint)
    {
        var value = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        return value.EndsWith('/') ? value : value + "/";
    }

    private sealed class OllamaChatRequest
    {
        [JsonPropertyName("model")]
        public string Model { get; set; } = string.Empty;

        [JsonPropertyName("messages")]
        public List<OllamaChatMessage> Messages { get; set; } = [];

        [JsonPropertyName("stream")]
        public bool Stream { get; set; }
    }

    private sealed class OllamaChatMessage
    {
        [JsonPropertyName("role")]
        public string Role { get; set; } = string.Empty;

        [JsonPropertyName("content")]
        public string Content { get; set; } = string.Empty;
    }
}
