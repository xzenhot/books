using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.Utility;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System.Diagnostics;
using System.Text;

namespace XZen.AI.Workflows.genai
{
    /// <summary>
    /// Local LLM client using Ollama. This client will interact with a local instance of Ollama to send messages and receive responses. It will also manage the history of interactions using disk storage.
    /// </summary>
    public class OllamaGenAIClient : GenAIClient
    {
        private static HttpClient? _httpClient;
        public int DelayAfterResponseMs { get; set; } = 100;

        /// <summary>
        /// Ollama <c>format</c> hint for generated output. Defaults to <c>"json"</c> (the
        /// legacy behaviour); set to <c>null</c>/empty to let the model emit free-form
        /// text (e.g. Markdown). Applied on the next <see cref="SendMessageAsync(string, List{ChatMessage})"/>.
        /// </summary>
        public string OutputFormat { get; set; } = "json";

        public OllamaGenAIClient(string name, GenAICredential credential = null) : base(name, credential)
        {
            this.Name = this.GetType().Name;
        }

        //public override void InitializeHistoryStorage(Storage diskStorage)
        //{
        //    History = new DiskHistory(diskStorage);
        //    History.Read();

        //    if (History!.Messages.Count <= 0)
        //    {
        //        ChatMessage messageSystem = new ChatMessage()
        //        {
        //            Role = "system",
        //            Content = "You are a historical fiction writer specializing in ancient Bengal , write story immediately and concisely. Do not use internal thought, reasoning steps, or <thought> tags. Give me the direct answer."
        //        };
        //        History!.Messages.Add(messageSystem);
        //        History.Save();
        //    }
        //}

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
        {
            if (string.IsNullOrEmpty(Credential?.Model))
            {
                throw new InvalidOperationException("Ollama model is not configured. Set the 'model' field in the credential configuration.");
            }

            var sysmessages = messages.Where(x => x.Role == "system").LastOrDefault();
            if (sysmessages == null)
            {
                sysmessages = new ChatMessage()
                {
                    Role = "system",
                    Content = "You are a renowned author and novelist. Your task is to write a book content. Dont think or wait, provide a quick answer"
                };
                messages.Add(sysmessages);  
            }

            // Apply injected per-call overrides (model / temperature / top_p / num_ctx)
            // before building the request payload.
            string model = Credential.Model;
            double temperature = 0.8;
            double topP = 0.9;
            int numCtx = 16384;

            if (PayloadConfig != null)
            {
                if (PayloadConfig.TryGetValue("model", out var m) && !string.IsNullOrWhiteSpace(m?.ToString()))
                    model = m?.ToString();
                if (PayloadConfig.TryGetValue("temperature", out var t) && double.TryParse(t?.ToString(), out var tv))
                    temperature = tv;
                if (PayloadConfig.TryGetValue("top_p", out var tp) && double.TryParse(tp?.ToString(), out var tpv))
                    topP = tpv;
                if (PayloadConfig.TryGetValue("num_ctx", out var c) && int.TryParse(c?.ToString(), out var cv))
                    numCtx = cv;
            }

            var payload = new JObject
            {
                ["model"] = model,
                ["messages"] = JArray.FromObject(messages.Select(m => new { role = m.Role.ToLower(), content = m.Content })),
                ["stream"] = false,
                ["keep_alive"] = -1,
                ["options"] = new JObject
                {
                    ["num_predict"] = 10000,
                    ["num_ctx"] = numCtx,
                    ["temperature"] = temperature,
                    ["top_p"] = topP,
                    ["top_k"] = 40,
                    ["repeat_penalty"] = 1.15,
                    ["num_thread"] = 8,
                },
            };
            if (!string.IsNullOrWhiteSpace(OutputFormat))
                payload["format"] = OutputFormat;

            string jsonPayload = payload.ToString(Formatting.None);
            Debug.WriteLine($"OllamaGenAIClient sending payload size: {jsonPayload.Length}");
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var resp = await HttpClient.PostAsync("/api/chat", content);

            var respText = await resp.Content.ReadAsStringAsync();
            Debug.WriteLine($"OllamaGenAIClient sending response size: {respText.Length}");
            await Task.Delay(DelayAfterResponseMs);

            if (!resp.IsSuccessStatusCode)
            {
                var error = new Exception($"Ollama API returned HTTP {(int)resp.StatusCode} ({resp.StatusCode}) for model '{Credential.Model}': {respText}");
                Logger.LogError($"Ollama API call failed: {error.Message}", error, "OllamaGenAIClient");
                return JsonConvert.SerializeObject(new { error = error.Message });
            }

            var responseObj = JsonConvert.DeserializeObject<OllamaChatResponse>(respText);
            string text = responseObj?.Message?.Content;

            if (!string.IsNullOrEmpty(text))
            {
                History?.Messages.Add(new ChatMessage { Role = "assistant", Content = text });
                History?.Save();
                return text;
            }

            Logger.LogWarning($"Ollama API returned a successful response but message content was empty. Model: '{Credential.Model}', activity: '{activity}'", "OllamaGenAIClient");
            return JsonConvert.SerializeObject(new { error = "Empty response content from Ollama" });
        }
        // Helper class for clean deserialization
        public class OllamaChatResponse
        {
            public OllamaChatMessage Message { get; set; }
        }

        public class OllamaChatMessage
        {
            public string Role { get; set; }
            public string Content { get; set; }
        }

        public override async Task<List<string>> ListModelsAsync()
        {
            var models = new List<string>();
            try
            {
                using var resp = await HttpClient.GetAsync("/api/tags");
                if (!resp.IsSuccessStatusCode)
                    return models;

                var body = await resp.Content.ReadAsStringAsync();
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
                using var resp = await HttpClient.GetAsync("/api/version");
                if (!resp.IsSuccessStatusCode)
                    return "0.0";

                var body = await resp.Content.ReadAsStringAsync();
                var json = JObject.Parse(body);
                return json["version"]?.ToString() ?? "0.0";
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Failed to get version: {ex.Message}", "OllamaGenAIClient");
                return "0.0";
            }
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

                    // If a token/password is supplied in the credentials, pass it as a Bearer token
                    if (!string.IsNullOrEmpty(Credential.ApiKey))
                    {
                        _httpClient.DefaultRequestHeaders.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Credential.ApiKey);
                    }
                    else if (!string.IsNullOrEmpty(Credential.Email))
                    {
                        // Alternative: If your custom Credential object uses a specific field like .User or a custom token field
                        _httpClient.DefaultRequestHeaders.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Credential.Email);
                    }
                }
                return _httpClient;
            }
        }
    }
}
