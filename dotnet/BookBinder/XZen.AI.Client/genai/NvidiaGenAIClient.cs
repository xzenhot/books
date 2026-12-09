using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.Utility;

using Newtonsoft.Json;

using System.Net.Http.Headers;
using System.Text;

namespace XZen.AI.Workflows.genai
{
    /// <summary>
    /// GenAI client for Nvidia Integrated APIs (OpenAI Compatible).
    /// </summary>
    public class NvidiaGenAIClient : GenAIClient
    {
        private static HttpClient? _httpClient;

        public NvidiaGenAIClient(string name, GenAICredential credential = null) : base(name, credential)
        {
            this.Name = this.GetType().Name;
        }

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
        {
            if (string.IsNullOrEmpty(Credential?.Model))
            {
                throw new InvalidOperationException("Nvidia model is not configured. Set the 'model' field in the credential configuration.");
            }

            var sysmessages = messages.Where(x => x.Role == "system").LastOrDefault();
            if (sysmessages == null)
            {
                sysmessages = new ChatMessage()
                {
                    Role = "system",
                    Content = "You are a helpful assistant."
                };
            }

            var usermessage = messages.Where(x => x.Role == "user").TakeLast(6).ToList();
            usermessage.Insert(0, sysmessages);

            var payload = new
            {
                model = Credential.Model,
                messages = usermessage.Select(m => new { role = m.Role.ToLower(), content = m.Content }).ToArray(),
                temperature = 0.7,
                top_p = 0.8,
                max_tokens = 4096,
                stream = false
            };

            string jsonPayload = JsonConvert.SerializeObject(payload);

            try
            {
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using var resp = await HttpClient.PostAsync("chat/completions", content);

                var respText = await resp.Content.ReadAsStringAsync();

                if (!resp.IsSuccessStatusCode)
                {
                    var error = new Exception($"Nvidia API returned HTTP {(int)resp.StatusCode} ({resp.StatusCode}) for model '{Credential.Model}': {respText}");
                    Logger.LogError($"Nvidia API call failed: {error.Message}", error, "NvidiaGenAIClient");
                    return JsonConvert.SerializeObject(new { error = error.Message });
                }

                var responseObj = JsonConvert.DeserializeObject<NvidiaChatResponse>(respText);
                string text = responseObj?.Choices?[0]?.Message?.Content;

                if (!string.IsNullOrEmpty(text))
                {
                    History?.Messages.Add(new ChatMessage { Role = "assistant", Content = text });
                    History?.Save();
                    return text;
                }

                Logger.LogWarning($"Nvidia API returned a successful response but message content was empty. Model: '{Credential.Model}', activity: '{activity}'", "NvidiaGenAIClient");
            }
            catch (Exception ex)
            {
                Logger.LogError($"Nvidia API call threw an exception for model '{Credential.Model}', activity '{activity}': {ex.Message}", ex, "NvidiaGenAIClient");
                return JsonConvert.SerializeObject(new { error = ex.Message });
            }

            return JsonConvert.SerializeObject(new { error = "Empty response content from Nvidia API" });
        }

        // Helper classes for OpenAI/Nvidia JSON structure
        public class NvidiaChatResponse
        {
            public List<NvidiaChoice> Choices { get; set; }
        }

        public class NvidiaChoice
        {
            public NvidiaChatMessage Message { get; set; }
        }

        public class NvidiaChatMessage
        {
            public string Role { get; set; }
            public string Content { get; set; }
        }

        private HttpClient HttpClient
        {
            get
            {
                if (_httpClient == null)
                {
                    _httpClient = new HttpClient();
                    // Base URL from your script: "https://integrate.api.nvidia.com/v1/"
                    _httpClient.BaseAddress = new Uri(Credential.Url.EndsWith("/") ? Credential.Url : Credential.Url + "/");
                    _httpClient.Timeout = TimeSpan.FromSeconds(Credential.TimeoutSeconds ?? 900);

                    // Add the API Key header
                    if (!string.IsNullOrEmpty(Credential.ApiKey))
                    {
                        _httpClient.DefaultRequestHeaders.Authorization =
                            new AuthenticationHeaderValue("Bearer", Credential.ApiKey);
                    }
                }
                return _httpClient;
            }
        }
    }
}