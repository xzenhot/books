using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.Utility;

using Newtonsoft.Json;

using System.Text;

namespace XZen.AI.Workflows.genai
{
    /// <summary>
    /// OpenRouter AI client. This client interacts with the OpenRouter API to send messages and receive responses.
    /// It manages the history of interactions using disk storage.
    /// </summary>
    public class OpenRouterClient : GenAIClient
    {
        private static HttpClient? _httpClient;

        public OpenRouterClient(string name, GenAICredential credential = null) : base(name, credential)
        {
            this.Name = this.GetType().Name;
        }

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
        {
            if (string.IsNullOrEmpty(Credential?.Model))
            {
                throw new InvalidOperationException("OpenRouter model is not configured. Set the 'model' field in the credential configuration.");
            }

            var payload = new
            {
                model = Credential.Model,
                messages = messages.Select(m => new { role = m.Role.ToLower(), content = m.Content }).ToArray(),
                max_tokens = ResolveMaxTokens()
            };

            string jsonPayload = JsonConvert.SerializeObject(payload);

            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/chat/completions");
            req.Content = content;
            req.Headers.Add("Authorization", $"Bearer {Credential.ApiKey}");

            using var resp = await HttpClient.SendAsync(req);
            var respText = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode)
            {
                var error = new Exception($"OpenRouter API returned HTTP {(int)resp.StatusCode} ({resp.StatusCode}) for model '{Credential.Model}': {respText}");
                Logger.LogError($"OpenRouter API call failed: {error.Message}", error, "OpenRouterClient");
                return JsonConvert.SerializeObject(new { error = error.Message });
            }

            var responseObj = JsonConvert.DeserializeObject<OpenRouterChatResponse>(respText);
            string text = responseObj?.Choices?.FirstOrDefault()?.Message?.Content;

            if (string.Equals(responseObj?.Choices?.FirstOrDefault()?.FinishReason, "length", StringComparison.OrdinalIgnoreCase))
                Logger.LogWarning($"OpenRouter truncated the response at the configured max_tokens ({ResolveMaxTokens()}) for model '{Credential.Model}', activity '{activity}'. The output may be incomplete.", "OpenRouterClient");

            if (!string.IsNullOrEmpty(text))
            {
                History?.Messages.Add(new ChatMessage { Role = "assistant", Content = text });
                History?.Save();
                return text;
            }

            Logger.LogWarning($"OpenRouter API returned a successful response but no content was found in choices. Model: '{Credential.Model}', activity: '{activity}'", "OpenRouterClient");
            return JsonConvert.SerializeObject(new { error = "No content in response" });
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

        private HttpClient HttpClient
        {
            get
            {
                if (_httpClient == null)
                {
                    _httpClient = new HttpClient();
                    _httpClient.BaseAddress = new Uri(Credential.Url);
                    _httpClient.Timeout = TimeSpan.FromSeconds(Credential.TimeoutSeconds ?? 900);
                }
                return _httpClient;
            }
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

        static async Task DrawSpinner(CancellationToken token)
        {
            char[] chars = new char[] { '-', '/', '-', '\\' };
            int i = 0;

            while (!token.IsCancellationRequested)
            {
                Console.Write(".");
                i++;
                if (i == chars.Length) i = 0;

                try
                {
                    await Task.Delay(500, token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }
    }
}
