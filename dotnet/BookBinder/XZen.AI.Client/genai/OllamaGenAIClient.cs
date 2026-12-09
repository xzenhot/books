using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.Utility;

namespace XZen.AI.Workflows.genai
{
    /// <summary>
    /// Local LLM client using Ollama. Talks to <c>/api/chat</c> both buffered and streaming, understands
    /// Ollama tool calling, and keeps one transport per instance so two credentials pointing at different
    /// hosts cannot share a base address.
    /// </summary>
    public class OllamaGenAIClient : GenAIClient
    {
        public const string DefaultUrl = "http://localhost:11434";

        private HttpClient _http;
        private readonly object _transportLock = new object();

        public int DelayAfterResponseMs { get; set; } = 0;

        /// <summary>
        /// Ollama <c>format</c> hint for generated output. Defaults to empty (free-form text, correct for
        /// chat). Set to <c>"json"</c> only for structured-output workloads.
        /// </summary>
        public string OutputFormat { get; set; } = "";

        public override bool SupportsStreaming => true;

        public override bool SupportsTools => true;

        public OllamaGenAIClient(string name, GenAICredential credential = null) : base(name, credential)
        {
            this.Name = this.GetType().Name;
        }

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
            => await SendMessageAsync(activity, messages, CancellationToken.None).ConfigureAwait(false);

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages, CancellationToken cancellationToken)
        {
            EnsureModel();
            EnsureSystem(messages);

            var payload = BuildPayload(messages, stream: false, tools: null);
            var response = await SendBufferedAsync(payload, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(response.Text))
            {
                History?.Messages.Add(new ChatMessage
                {
                    Role = MessageRole.Assistant.ToString().ToLowerInvariant(),
                    Content = response.Text,
                    ToolCalls = response.ToolCalls,
                    Model = ResolveModel()
                });
                History?.Save();
                return response.Text;
            }

            if (response.ToolCalls != null && response.ToolCalls.Count > 0)
            {
                return string.Empty;
            }

            Logger.LogWarning($"Ollama returned a successful response but message content was empty. Model: '{ResolveModel()}', activity: '{activity}'", "OllamaGenAIClient");
            throw new GenAIClientException($"Ollama returned an empty reply from model '{ResolveModel()}'.");
        }

        public override async IAsyncEnumerable<ChatStreamEvent> StreamMessageAsync(
            string activity,
            List<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            EnsureModel();
            EnsureSystem(messages);

            var payload = BuildPayload(messages, stream: true, tools: tools);

            HttpResponseMessage response = null;
            StreamReader reader = null;
            string requestError = null;

            try
            {
                try
                {
                    response = await SendStreamRequestAsync(payload, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    requestError = Describe(ex);
                }

                if (requestError != null)
                {
                    yield return ChatStreamEvent.FromError(requestError);
                    yield break;
                }

                var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                reader = new StreamReader(body, Encoding.UTF8);

                while (true)
                {
                    string line = null;
                    string readError = null;

                    try
                    {
                        line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        readError = ex.Message;
                    }

                    if (readError != null)
                    {
                        yield return ChatStreamEvent.FromError($"The Ollama stream broke: {readError}");
                        yield break;
                    }

                    if (line == null)
                    {
                        break;
                    }

                    if (line.Length == 0)
                    {
                        continue;
                    }

                    var chunk = ParseChunk(line);

                    foreach (var evt in chunk.Events)
                    {
                        yield return evt;
                    }

                    if (chunk.Error != null)
                    {
                        yield return ChatStreamEvent.FromError(chunk.Error);
                        yield break;
                    }

                    if (chunk.Done)
                    {
                        yield return ChatStreamEvent.Done(0, chunk.Usage);
                        yield break;
                    }
                }

                yield return ChatStreamEvent.Done();
            }
            finally
            {
                reader?.Dispose();
                response?.Dispose();
            }
        }

        private JObject BuildPayload(List<ChatMessage> messages, bool stream, IReadOnlyList<ToolDefinition> tools)
        {
            var model = ResolveModel();
            double temperature = 0.8;
            double topP = 0.9;
            int numCtx = 16384;
            int numPredict = 10000;

            if (PayloadConfig != null)
            {
                if (PayloadConfig.TryGetValue("temperature", out var t) && double.TryParse(t?.ToString(), out var tv))
                    temperature = tv;
                if (PayloadConfig.TryGetValue("top_p", out var tp) && double.TryParse(tp?.ToString(), out var tpv))
                    topP = tpv;
                if (PayloadConfig.TryGetValue("num_ctx", out var c) && int.TryParse(c?.ToString(), out var cv))
                    numCtx = cv;
                if (PayloadConfig.TryGetValue("num_predict", out var np) && int.TryParse(np?.ToString(), out var npv))
                    numPredict = npv;
            }

            var payload = new JObject
            {
                ["model"] = model,
                ["messages"] = new JArray(messages.Select(ToWireMessage)),
                ["stream"] = stream,
                ["keep_alive"] = -1,
                ["options"] = new JObject
                {
                    ["num_predict"] = numPredict,
                    ["num_ctx"] = numCtx,
                    ["temperature"] = temperature,
                    ["top_p"] = topP,
                    ["top_k"] = 40,
                    ["repeat_penalty"] = 1.15,
                    ["num_thread"] = 8
                }
            };

            if (!string.IsNullOrWhiteSpace(OutputFormat))
            {
                payload["format"] = OutputFormat;
            }

            if (tools != null && tools.Count > 0)
            {
                payload["tools"] = new JArray(tools.Select(ToWireTool));
            }

            return payload;
        }

        private static JObject ToWireTool(ToolDefinition tool)
        {
            JToken parameters;
            try
            {
                parameters = string.IsNullOrWhiteSpace(tool.ParametersJsonSchema)
                    ? new JObject { ["type"] = "object", ["properties"] = new JObject() }
                    : JToken.Parse(tool.ParametersJsonSchema);
            }
            catch (JsonException)
            {
                parameters = new JObject { ["type"] = "object", ["properties"] = new JObject() };
            }

            return new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = parameters
                }
            };
        }

        private static JObject ToWireMessage(ChatMessage message)
        {
            var role = string.IsNullOrWhiteSpace(message.Role)
                ? MessageRole.User.ToString().ToLowerInvariant()
                : message.Role.ToLowerInvariant();

            var wire = new JObject
            {
                ["role"] = role,
                ["content"] = message.Content ?? string.Empty
            };

            if (role == MessageRole.Tool.ToString().ToLowerInvariant())
            {
                // Ollama matches tool results by position, not by id.
                wire.Remove("content");
                wire["content"] = message.Content ?? string.Empty;
                return wire;
            }

            if (message.ToolCalls != null && message.ToolCalls.Count > 0)
            {
                wire["tool_calls"] = new JArray(message.ToolCalls.Select(call =>
                {
                    JToken arguments;
                    try
                    {
                        arguments = string.IsNullOrWhiteSpace(call.Arguments)
                            ? new JObject()
                            : JToken.Parse(call.Arguments);
                    }
                    catch (JsonException)
                    {
                        arguments = new JObject();
                    }

                    return new JObject
                    {
                        ["function"] = new JObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = arguments
                        }
                    };
                }));
            }

            return wire;
        }

        private async Task<HttpResponseMessage> SendStreamRequestAsync(JObject payload, CancellationToken cancellationToken)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };

            request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/x-ndjson"));

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                request.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                request.Dispose();
                throw WrapTransport(ex);
            }

            request.Dispose();

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                response.Dispose();
                throw new GenAIClientException(DescribeFailure(status, body), status);
            }

            return response;
        }

        private async Task<OllamaChatResponse> SendBufferedAsync(JObject payload, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw WrapTransport(ex);
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    var error = new GenAIClientException(DescribeFailure(status, text), status);
                    Logger.LogError($"Ollama API call failed: {error.Message}", error, "OllamaGenAIClient");
                    throw error;
                }

                var parsed = JsonConvert.DeserializeObject<OllamaChatResponse>(text);
                if (parsed == null)
                {
                    throw new GenAIClientException("Ollama returned a response that could not be parsed.");
                }

                if (DelayAfterResponseMs > 0)
                {
                    await Task.Delay(DelayAfterResponseMs, cancellationToken).ConfigureAwait(false);
                }

                return parsed;
            }
        }

        private Chunk ParseChunk(string line)
        {
            var result = new Chunk();

            JObject root;
            try
            {
                root = JObject.Parse(line);
            }
            catch (JsonException)
            {
                // Keep-alive or diagnostic noise on the stream: nothing to render.
                return result;
            }

            var error = root["error"]?.ToString();
            if (!string.IsNullOrWhiteSpace(error))
            {
                result.Error = error;
                return result;
            }

            if (root["message"] is JObject message)
            {
                var thinking = message["thinking"]?.ToString();
                if (!string.IsNullOrEmpty(thinking))
                {
                    result.Events.Add(ChatStreamEvent.ThinkingDelta(thinking));
                }

                var content = message["content"]?.ToString();
                if (!string.IsNullOrEmpty(content))
                {
                    result.Events.Add(ChatStreamEvent.Delta(content));
                }

                if (message["tool_calls"] is JArray toolCalls)
                {
                    foreach (var call in toolCalls.OfType<JObject>())
                    {
                        var function = call["function"] as JObject;
                        if (function == null) continue;

                        result.Events.Add(ChatStreamEvent.ForToolCall(new ToolCall
                        {
                            Id = call["id"]?.ToString() ?? Guid.NewGuid().ToString("N"),
                            Name = function["name"]?.ToString(),
                            Arguments = function["arguments"] is JObject args ? args.ToString(Formatting.None) : function["arguments"]?.ToString()
                        }));
                    }
                }
            }

            if (root["done"]?.Value<bool>() == true)
            {
                result.Done = true;
                var prompt = root["prompt_eval_count"]?.Value<int>() ?? 0;
                var completion = root["eval_count"]?.Value<int>() ?? 0;
                if (prompt > 0 || completion > 0)
                {
                    result.Usage = new ChatUsage
                    {
                        PromptTokens = prompt,
                        CompletionTokens = completion,
                        TotalTokens = prompt + completion
                    };
                }
            }

            return result;
        }

        private sealed class Chunk
        {
            public List<ChatStreamEvent> Events { get; } = new List<ChatStreamEvent>();
            public bool Done { get; set; }
            public string Error { get; set; }
            public ChatUsage Usage { get; set; }
        }

        public override async Task<List<string>> ListModelsAsync()
        {
            var models = new List<string>();
            try
            {
                using var resp = await Http.GetAsync("api/tags").ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return models;

                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var json = JObject.Parse(body);
                foreach (var model in json["models"] ?? new JArray())
                {
                    var name = (string)model["name"];
                    if (!string.IsNullOrEmpty(name))
                        models.Add(name);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to list models: {ex.Message}", "OllamaGenAIClient");
            }
            return models;
        }

        public override async Task<string> GetVersionAsync()
        {
            try
            {
                using var resp = await Http.GetAsync("api/version").ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return "0.0";

                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var json = JObject.Parse(body);
                return json["version"]?.ToString() ?? "0.0";
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to get version: {ex.Message}", "OllamaGenAIClient");
                return "0.0";
            }
        }

        public override void ResetTransport()
        {
            lock (_transportLock)
            {
                _http?.Dispose();
                _http = null;
            }
        }

        private string ResolveModel()
        {
            if (PayloadConfig != null
                && PayloadConfig.TryGetValue("model", out var overrideModel)
                && !string.IsNullOrWhiteSpace(overrideModel?.ToString()))
            {
                return overrideModel.ToString();
            }

            return Credential?.Model;
        }

        private void EnsureModel()
        {
            if (string.IsNullOrWhiteSpace(ResolveModel()))
            {
                throw new GenAIClientException("Ollama model is not configured. Set the 'model' field in the credential configuration.");
            }
        }

        private static void EnsureSystem(List<ChatMessage> messages)
        {
            if (messages == null) return;

            var systemRole = MessageRole.System.ToString().ToLowerInvariant();
            if (messages.Any(x => string.Equals(x.Role, systemRole, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            messages.Insert(0, new ChatMessage
            {
                Role = systemRole,
                Content = "You are a renowned author and novelist. Your task is to write a book content. Dont think or wait, provide a quick answer"
            });
        }

        private string DescribeFailure(int statusCode, string body)
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    var error = JObject.Parse(body)["error"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        return $"Ollama: {error}";
                    }
                }
                catch (JsonException)
                {
                    // Not JSON: fall through to the status line.
                }
            }

            return $"Ollama returned HTTP {statusCode} for model '{ResolveModel()}'.";
        }

        private GenAIClientException WrapTransport(Exception ex)
        {
            return ex switch
            {
                GenAIClientException clientException => clientException,
                HttpRequestException or System.Net.Sockets.SocketException => new GenAIClientException(
                    $"Cannot reach Ollama at {BaseUrl}. Start it with \"ollama serve\".", 0, ex),
                TaskCanceledException => new GenAIClientException(
                    $"Ollama at {BaseUrl} did not respond in time.", 0, ex),
                _ => new GenAIClientException($"Ollama request failed: {ex.Message}", 0, ex)
            };
        }

        private string BaseUrl =>
            string.IsNullOrWhiteSpace(Credential?.Url) ? DefaultUrl : Credential.Url.Trim();

        private HttpClient Http
        {
            get
            {
                if (_http != null) return _http;

                lock (_transportLock)
                {
                    if (_http != null) return _http;

                    var client = new HttpClient
                    {
                        BaseAddress = new Uri(BaseUrl, UriKind.Absolute),
                        Timeout = TimeSpan.FromSeconds(Credential?.TimeoutSeconds ?? 900)
                    };

                    var key = string.IsNullOrEmpty(Credential?.ApiKey) ? Credential?.Email : Credential.ApiKey;
                    if (!string.IsNullOrEmpty(key))
                    {
                        client.DefaultRequestHeaders.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                    }

                    _http = client;
                    return _http;
                }
            }
        }

        /// <summary>Buffered <c>/api/chat</c> reply, kept for callers that deserialize it directly.</summary>
        public class OllamaChatResponse
        {
            [JsonProperty("message")]
            public OllamaChatMessage Message { get; set; }

            [JsonProperty("done")]
            public bool Done { get; set; }

            [JsonProperty("prompt_eval_count")]
            public int PromptEvalCount { get; set; }

            [JsonProperty("eval_count")]
            public int EvalCount { get; set; }

            public string Text => Message?.Content;

            public List<ToolCall> ToolCalls => Message?.ToolCalls?
                .Select(x => new ToolCall
                {
                    Name = x.Function?.Name,
                    Arguments = x.Function?.Arguments?.ToString(Formatting.None)
                })
                .ToList();
        }

        public class OllamaChatMessage
        {
            [JsonProperty("role")]
            public string Role { get; set; }

            [JsonProperty("content")]
            public string Content { get; set; }

            [JsonProperty("thinking")]
            public string Thinking { get; set; }

            [JsonProperty("tool_calls")]
            public List<OllamaToolCall> ToolCalls { get; set; }
        }

        public class OllamaToolCall
        {
            [JsonProperty("function")]
            public OllamaToolFunction Function { get; set; }
        }

        public class OllamaToolFunction
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("arguments")]
            public JToken Arguments { get; set; }
        }
    }
}
