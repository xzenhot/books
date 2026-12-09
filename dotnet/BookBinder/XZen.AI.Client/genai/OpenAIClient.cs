using System.Collections.Generic;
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
    /// OpenAI-compatible client (OpenRouter, OpenAI, LM Studio, vLLM, …). Supports streaming over
    /// server-sent events, tool calling and per-instance transports, so several credentials can point at
    /// different hosts in the same process.
    /// </summary>
    public class OpenRouterClient : GenAIClient
    {
        public const string DefaultUrl = "https://openrouter.ai";
        private const string DefaultPath = "/api/v1/chat/completions";

        private HttpClient _http;
        private readonly object _transportLock = new object();

        public override bool SupportsStreaming => true;

        public override bool SupportsTools => true;

        public OpenRouterClient(string name, GenAICredential credential = null) : base(name, credential)
        {
            this.Name = this.GetType().Name;
        }

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
            => await SendMessageAsync(activity, messages, CancellationToken.None).ConfigureAwait(false);

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages, CancellationToken cancellationToken)
        {
            EnsureModel();

            var payload = BuildPayload(messages, stream: false, tools: null);
            var text = await SendBufferedAsync(payload, activity, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(text))
            {
                History?.Messages.Add(new ChatMessage
                {
                    Role = MessageRole.Assistant.ToString().ToLowerInvariant(),
                    Content = text,
                    Model = Credential?.Model
                });
                History?.Save();
                return text;
            }

            Logger.LogWarning($"OpenRouter returned a successful response but no content was found in choices. Model: '{Credential?.Model}', activity: '{activity}'", "OpenRouterClient");
            throw new GenAIClientException($"'{Credential?.Model}' returned an empty reply.");
        }

        public override async IAsyncEnumerable<ChatStreamEvent> StreamMessageAsync(
            string activity,
            List<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            EnsureModel();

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

                var toolAccumulator = new Dictionary<int, ToolCall>();
                var finished = false;

                while (!finished)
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
                        yield return ChatStreamEvent.FromError($"The response stream broke: {readError}");
                        yield break;
                    }

                    if (line == null)
                    {
                        break;
                    }

                    if (line.Length == 0 || !line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var data = line.Substring(5).Trim();
                    if (data.Length == 0)
                    {
                        continue;
                    }

                    if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
                    {
                        finished = true;
                        break;
                    }

                    var chunk = ParseChunk(data, toolAccumulator);

                    foreach (var evt in chunk.Events)
                    {
                        yield return evt;
                    }

                    if (chunk.Error != null)
                    {
                        yield return ChatStreamEvent.FromError(chunk.Error);
                        yield break;
                    }

                    if (chunk.Finished)
                    {
                        finished = true;
                    }
                }

                foreach (var call in toolAccumulator.OrderBy(x => x.Key).Select(x => x.Value))
                {
                    yield return ChatStreamEvent.ForToolCall(call);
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
            var payload = new JObject
            {
                ["model"] = ResolveModel(),
                ["messages"] = new JArray(messages.Select(ToWireMessage)),
                ["max_tokens"] = ResolveMaxTokens(),
                ["stream"] = stream
            };

            if (stream)
            {
                payload["stream_options"] = new JObject { ["include_usage"] = true };
            }

            if (PayloadConfig != null)
            {
                if (PayloadConfig.TryGetValue("temperature", out var t) && double.TryParse(t?.ToString(), out var tv))
                    payload["temperature"] = tv;
                if (PayloadConfig.TryGetValue("top_p", out var tp) && double.TryParse(tp?.ToString(), out var tpv))
                    payload["top_p"] = tpv;
            }

            if (tools != null && tools.Count > 0)
            {
                payload["tools"] = new JArray(tools.Select(tool => new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = ParseSchema(tool.ParametersJsonSchema)
                    }
                }));
            }

            return payload;
        }

        private static JToken ParseSchema(string schema)
        {
            try
            {
                return string.IsNullOrWhiteSpace(schema)
                    ? new JObject { ["type"] = "object", ["properties"] = new JObject() }
                    : JToken.Parse(schema);
            }
            catch (JsonException)
            {
                return new JObject { ["type"] = "object", ["properties"] = new JObject() };
            }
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
                wire["tool_call_id"] = message.ToolCallId ?? string.Empty;
                return wire;
            }

            if (message.ToolCalls != null && message.ToolCalls.Count > 0)
            {
                wire["tool_calls"] = new JArray(message.ToolCalls.Select((call, index) => new JObject
                {
                    ["id"] = string.IsNullOrEmpty(call.Id) ? $"call_{index}" : call.Id,
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = call.Name,
                        ["arguments"] = string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments
                    }
                }));
            }

            return wire;
        }

        private sealed class Chunk
        {
            public List<ChatStreamEvent> Events { get; } = new List<ChatStreamEvent>();
            public bool Finished { get; set; }
            public string Error { get; set; }
        }

        private Chunk ParseChunk(string data, Dictionary<int, ToolCall> toolAccumulator)
        {
            var result = new Chunk();

            JObject root;
            try
            {
                root = JObject.Parse(data);
            }
            catch (JsonException)
            {
                return result;
            }

            if (root["error"] is JObject error)
            {
                result.Error = error["message"]?.ToString() ?? "The provider reported an error.";
                return result;
            }

            if (root["usage"] is JObject usage)
            {
                var prompt = usage["prompt_tokens"]?.Value<int>() ?? 0;
                var completion = usage["completion_tokens"]?.Value<int>() ?? 0;
                if (prompt > 0 || completion > 0)
                {
                    result.Events.Add(ChatStreamEvent.FromUsage(new ChatUsage
                    {
                        PromptTokens = prompt,
                        CompletionTokens = completion,
                        TotalTokens = usage["total_tokens"]?.Value<int>() ?? prompt + completion
                    }));
                }
            }

            if (root["choices"] is not JArray choices || choices.Count == 0)
            {
                return result;
            }

            var choice = choices[0];
            var delta = choice["delta"] as JObject ?? choice["message"] as JObject;

            var content = delta?["content"]?.ToString();
            if (!string.IsNullOrEmpty(content))
            {
                result.Events.Add(ChatStreamEvent.Delta(content));
            }

            var reasoning = delta?["reasoning"]?.ToString();
            if (!string.IsNullOrEmpty(reasoning))
            {
                result.Events.Add(ChatStreamEvent.ThinkingDelta(reasoning));
            }

            if (delta?["tool_calls"] is JArray toolCalls)
            {
                foreach (var entry in toolCalls.OfType<JObject>())
                {
                    var index = entry["index"]?.Value<int>() ?? toolAccumulator.Count;
                    if (!toolAccumulator.TryGetValue(index, out var call))
                    {
                        call = new ToolCall { Arguments = string.Empty };
                        toolAccumulator[index] = call;
                    }

                    var id = entry["id"]?.ToString();
                    if (!string.IsNullOrEmpty(id)) call.Id = id;

                    var function = entry["function"] as JObject;
                    if (function == null) continue;

                    var name = function["name"]?.ToString();
                    if (!string.IsNullOrEmpty(name)) call.Name = name;

                    var arguments = function["arguments"]?.ToString();
                    if (!string.IsNullOrEmpty(arguments)) call.Arguments += arguments;
                }
            }

            var finish = choice["finish_reason"]?.ToString();
            if (!string.IsNullOrWhiteSpace(finish))
            {
                result.Finished = true;

                if (string.Equals(finish, "length", StringComparison.OrdinalIgnoreCase))
                {
                    Logger.LogWarning($"OpenRouter truncated the response at max_tokens ({ResolveMaxTokens()}) for model '{Credential?.Model}'.", "OpenRouterClient");
                }
            }

            return result;
        }

        private async Task<HttpResponseMessage> SendStreamRequestAsync(JObject payload, CancellationToken cancellationToken)
        {
            using var request = BuildRequest(payload);
            request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw WrapTransport(ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                response.Dispose();
                throw new GenAIClientException(DescribeFailure(status, body), status);
            }

            return response;
        }

        private async Task<string> SendBufferedAsync(JObject payload, string activity, CancellationToken cancellationToken)
        {
            using var request = BuildRequest(payload);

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
                    Logger.LogError($"OpenRouter API call failed: {error.Message}", error, "OpenRouterClient");
                    throw error;
                }

                var parsed = JsonConvert.DeserializeObject<OpenRouterChatResponse>(text);
                var choice = parsed?.Choices?.FirstOrDefault();

                if (string.Equals(choice?.FinishReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    Logger.LogWarning($"OpenRouter truncated the response at the configured max_tokens ({ResolveMaxTokens()}) for model '{Credential?.Model}', activity '{activity}'.", "OpenRouterClient");
                }

                return choice?.Message?.Content;
            }
        }

        private HttpRequestMessage BuildRequest(JObject payload)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, ResolvePath())
            {
                Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };

            if (!string.IsNullOrEmpty(Credential?.ApiKey))
            {
                request.Headers.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Credential.ApiKey);
            }

            return request;
        }

        private string ResolvePath()
        {
            if (Credential?.Config != null
                && Credential.Config.TryGetValue("path", out var configured)
                && !string.IsNullOrWhiteSpace(configured))
            {
                return configured;
            }

            return DefaultPath;
        }

        /// <summary>Resolves the output token budget for a request. Without an explicit
        /// <c>max_tokens</c>, OpenRouter falls back to the model's own (often small) default,
        /// truncating large layout/write responses. The budget can be overridden per credential
        /// via <c>config.max_tokens</c>.</summary>
        private int ResolveMaxTokens()
        {
            if (Credential?.Config != null
                && Credential.Config.TryGetValue("max_tokens", out var configured)
                && int.TryParse(configured, out var value) && value > 0)
                return value;
            return 8192;
        }

        /// <summary>
        /// Model for this turn: <c>PayloadConfig["model"]</c> wins so a host can switch models on one
        /// client instance, otherwise the credential's configured model.
        /// </summary>
        private string ResolveModel()
        {
            if (PayloadConfig != null
                && PayloadConfig.TryGetValue("model", out var injected)
                && injected is string model
                && !string.IsNullOrWhiteSpace(model))
            {
                return model;
            }

            return Credential?.Model;
        }

        private void EnsureModel()
        {
            if (string.IsNullOrWhiteSpace(ResolveModel()))
            {
                throw new GenAIClientException("OpenRouter model is not configured. Set the 'model' field in the credential configuration.");
            }
        }

        private string DescribeFailure(int statusCode, string body)
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    var error = JObject.Parse(body)["error"];
                    var message = error is JObject obj ? obj["message"]?.ToString() : error?.ToString();
                    if (!string.IsNullOrWhiteSpace(message))
                    {
                        return $"OpenRouter: {message}";
                    }
                }
                catch (JsonException)
                {
                    // Not JSON: fall through to the status line.
                }
            }

            return $"OpenRouter returned HTTP {statusCode} for model '{Credential?.Model}'.";
        }

        private GenAIClientException WrapTransport(Exception ex)
        {
            return ex switch
            {
                GenAIClientException clientException => clientException,
                HttpRequestException or System.Net.Sockets.SocketException => new GenAIClientException(
                    $"Cannot reach {BaseUrl}.", 0, ex),
                TaskCanceledException => new GenAIClientException(
                    $"{BaseUrl} did not respond in time.", 0, ex),
                _ => new GenAIClientException($"OpenRouter request failed: {ex.Message}", 0, ex)
            };
        }

        public override void ResetTransport()
        {
            lock (_transportLock)
            {
                _http?.Dispose();
                _http = null;
            }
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

                    _http = new HttpClient
                    {
                        BaseAddress = new Uri(BaseUrl, UriKind.Absolute),
                        Timeout = TimeSpan.FromSeconds(Credential?.TimeoutSeconds ?? 900)
                    };

                    return _http;
                }
            }
        }

        // Response structure for OpenRouter
        public class OpenRouterChatResponse
        {
            [JsonProperty("choices")]
            public List<OpenRouterChoice> Choices { get; set; }
        }

        public class OpenRouterChoice
        {
            [JsonProperty("message")]
            public OpenRouterMessage Message { get; set; }

            [JsonProperty("finish_reason")]
            public string FinishReason { get; set; }
        }

        public class OpenRouterMessage
        {
            [JsonProperty("role")]
            public string Role { get; set; }

            [JsonProperty("content")]
            public string Content { get; set; }
        }
    }
}
