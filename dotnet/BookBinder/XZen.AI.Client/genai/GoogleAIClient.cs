//using XZen.AI.Workflows.genai.models;
//using XZen.AI.Workflows.reusable;
//using XZen.AI.Workflows.Utility;

//using Newtonsoft.Json;

//using System.Text;
//using System.Text.Json;
//using System.Text.RegularExpressions;

//namespace XZen.AI.Workflows.genai
//{
//    public class GoogleAIClient : GenAIClient
//    {
//        private static HttpClient? _httpClient;
//        public string ApiKey { get; }
//        public string Model { get; }

//        public GoogleAIClient(string usecase, GenAICredential credential) : base(usecase, credential)
//        {
//            this.Name = this.GetType().Name;
//            this.ApiKey = credential.ApiKey ?? throw new ArgumentNullException(nameof(credential.ApiKey));
//            this.Model = string.IsNullOrEmpty(credential.Model) ? "gemini-1.5-pro" : credential.Model;
//        }
//        private HttpClient HttpClient
//        {
//            get
//            {
//                if (_httpClient == null)
//                {
//                    _httpClient = new HttpClient();
//                    _httpClient.Timeout = TimeSpan.FromSeconds(300);
//                }
//                return _httpClient;
//            }
//        }


//        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
//        {
//            string reply = "";
//            string apiUrl = $"https://generativelanguage.googleapis.com/v1beta/models/{Model}:generateContent?key={ApiKey}";

//            var data = new
//            {
//                contents = messages.Select(x => new { parts = new { text = x.Content } }),
//                generationConfig = new { maxOutputTokens = 8192, temperature = 0.7 }
//            };

//            string payload = JsonConvert.SerializeObject(data);
//            var content = new StringContent(payload, Encoding.UTF8, "application/json");

//            Exception lastError = null;
//            for (int attempt = 1; attempt <= 3; attempt++)
//            {
//                try
//                {
//                    using var resp = await HttpClient.PostAsync(apiUrl, content);
//                    var respText = await resp.Content.ReadAsStringAsync();
//                    if (!resp.IsSuccessStatusCode)
//                    {
//                        lastError = new Exception($"Google AI API returned HTTP {(int)resp.StatusCode} ({resp.StatusCode}) for model '{Model}' on attempt {attempt}: {respText}");
//                        Logger.LogWarning($"Google AI API call failed on attempt {attempt}/3: {lastError.Message}", "GoogleAIClient");
//                        continue;
//                    }

//                    try
//                    {
//                        using var doc = JsonDocument.Parse(respText);
//                        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
//                        {
//                            var first = candidates[0];
//                            if (first.TryGetProperty("content", out var contentElem))
//                            {
//                                if (contentElem.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array && parts.GetArrayLength() > 0)
//                                {
//                                    var text = parts[0].GetProperty("text").GetString();
//                                    History!.Messages.Add(new ChatMessage { Role = "assistant", Content = text });
//                                    History?.Save();
//                                    reply = text ?? string.Empty;
//                                    return reply;
//                                }
//                            }
//                        }
//                        // Fallback: return raw response
//                        Logger.LogWarning($"Google AI response on attempt {attempt} did not contain expected 'candidates' structure. Using raw response.", "GoogleAIClient");
//                        History!.Messages.Add(new ChatMessage { Role = "assistant", Content = respText });
//                        History?.Save();
//                        Thread.Sleep(4000);
//                        reply = respText;
//                        return reply;
//                    }
//                    catch (Exception je)
//                    {
//                        lastError = je;
//                        Logger.LogWarning($"Failed to parse Google AI response on attempt {attempt}: {je.Message}", "GoogleAIClient");
//                        Thread.Sleep(4000);
//                        continue;
//                    }
//                }
//                catch (Exception ex)
//                {
//                    lastError = ex;
//                    Logger.LogError($"Google AI HTTP call threw an exception on attempt {attempt} for model '{Model}', activity '{activity}': {ex.Message}", ex, "GoogleAIClient");
//                    Thread.Sleep(4000);
//                    continue;
//                }
//            }

//            // All attempts failed
//            Logger.LogError($"All 3 Google AI attempts failed for model '{Model}', activity '{activity}'. Last error: {lastError?.Message}", lastError, "GoogleAIClient");
//            var fallback = JsonConvert.SerializeObject(new { placeholder = true, error = lastError?.Message ?? "unknown" });
//            History!.Messages.Add(new ChatMessage { Role = "assistant", Content = fallback });
//            History?.Save();

//            return reply;
//        }
//    }

//    public class LocalAIGenAIClient : GenAIClient
//    {
//        private static HttpClient? _httpClient;

//        public LocalAIGenAIClient(string name, GenAICredential credential = null) : base(name, credential)
//        {
//            this.Name = this.GetType().Name;
//        }

//        public override void InitializeHistoryStorage(Storage diskStorage)
//        {
//            History = new DiskHistory(diskStorage);
//            History.ReadSystemUser();
//        }


//        public override async Task<string> SendMessageAsync(string activity, string message, string system = null)
//        {
//            History?.Messages.Add(new ChatMessage { Role = "system", Content = system });
//            History?.Messages.Add(new ChatMessage { Role = "user", Content = message });
//            return await SendMessageAsync(activity, History.Messages);
//        }

//        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
//        {
//            if (string.IsNullOrEmpty(Credential?.Model))
//                throw new InvalidOperationException("LocalAI model is not configured. Set the 'model' field in the credential configuration.");

//            var openAIMessages = new List<object>();

//            openAIMessages.Add(new
//            {
//                role = "system",
//                content = "Respond directly and concisely. Do not provide internal reasoning or thought process."
//            });

//            foreach (var m in messages)
//            {
//                openAIMessages.Add(new { role = m.Role.ToLower(), content = m.Content });
//            }

//            var payload = new
//            {
//                model = Credential.Model,
//                messages = openAIMessages,
//                stream = false,
//                temperature = 0.2,
//                reasoning_effort = "none"
//            };

//            string jsonPayload = JsonConvert.SerializeObject(payload);

//            try
//            {
//                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
//                using var resp = await HttpClient.PostAsync("/v1/chat/completions", content);

//                if (!resp.IsSuccessStatusCode)
//                {
//                    string err = await resp.Content.ReadAsStringAsync();
//                    var errorMsg = $"LocalAI API returned HTTP {(int)resp.StatusCode} ({resp.StatusCode}) for model '{Credential.Model}': {err}";
//                    Logger.LogError(errorMsg, null, "LocalAIGenAIClient");
//                    return JsonConvert.SerializeObject(new { error = errorMsg });
//                }

//                string respText = await resp.Content.ReadAsStringAsync();
//                var responseData = JsonConvert.DeserializeObject<dynamic>(respText);
//                string rawContent = responseData?.choices?[0]?.message?.content ?? "";

//                string cleanedContent = CleanOutput(rawContent);

//                History!.Messages.Add(new ChatMessage { Role = "assistant", Content = cleanedContent });
//                History?.Save();

//                return cleanedContent;
//            }
//            catch (Exception ex)
//            {
//                Logger.LogError($"LocalAI API call threw an exception for model '{Credential.Model}', activity '{activity}': {ex.Message}", ex, "LocalAIGenAIClient");
//                return JsonConvert.SerializeObject(new { error = ex.Message });
//            }
//        }

//        private string CleanOutput(string input)
//        {
//            if (string.IsNullOrWhiteSpace(input)) return input;

//            // Strip <thought>, <reasoning>, and <thinking> tags
//            input = Regex.Replace(input, @"<(thought|reasoning|thinking)>.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);

//            // Handle unclosed tags
//            if (input.Contains("<thought", StringComparison.OrdinalIgnoreCase))
//                input = input.Split(new[] { "<thought" }, StringSplitOptions.None)[0];

//            return input.Trim();
//        }

//        private HttpClient HttpClient
//        {
//            get
//            {
//                if (_httpClient == null)
//                {
//                    _httpClient = new HttpClient();
//                    _httpClient.BaseAddress = new Uri(Credential.Url);
//                    _httpClient.Timeout = TimeSpan.FromSeconds((double)Credential.TimeoutSeconds);

//                    // If a token/password is supplied in the credentials, pass it as a Bearer token
//                    if (!string.IsNullOrEmpty(Credential.ApiKey))
//                    {
//                        _httpClient.DefaultRequestHeaders.Authorization =
//                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Credential.ApiKey);
//                    }
//                    else if (!string.IsNullOrEmpty(Credential.Email))
//                    {
//                        // Alternative: If your custom Credential object uses a specific field like .User or a custom token field
//                        _httpClient.DefaultRequestHeaders.Authorization =
//                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Credential.Email);
//                    }
//                }
//                return _httpClient;
//            }
//        }
//    }
//}
