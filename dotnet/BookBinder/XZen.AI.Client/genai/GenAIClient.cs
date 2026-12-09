using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.reusable;
using XZen.AI.Workflows.Utility;

using System.Diagnostics;

namespace XZen.AI.Workflows.genai
{
    public abstract class GenAIClient
    {
        public string Name { get; internal set; }
        public string InstanceName { get; internal set; }
        public string Usecase { get; }
        public IHistory History { get; set; }
        public GenAICredential Credential { get; set; }

        /// <summary>
        /// Optional per-call overrides. Callers may set <c>"model"</c>, <c>"temperature"</c>,
        /// <c>"top_p"</c> and <c>"num_ctx"</c> before a prompt; <see cref="OllamaGenAIClient"/>
        /// applies any present value when building the request payload.
        /// </summary>
        public Dictionary<string, object> PayloadConfig { get; set; } = new Dictionary<string, object>();

        public Action<string> OnWrite { get; set; }
        public GenAIClient(string usecase, GenAICredential credential = null)
        {
            this.Usecase = usecase;
            Credential = credential;
            InstanceName = credential.Name;
        }
        public abstract Task<string> SendMessageAsync(string activity, List<ChatMessage> messages);

        /// <summary>
        /// Enumerate the model names available from the underlying backend (e.g. Ollama
        /// <c>/api/tags</c>). Returns an empty list for backends that do not support model listing.
        /// </summary>
        public virtual Task<List<string>> ListModelsAsync() => Task.FromResult(new List<string>());

        /// <summary>
        /// Return the backend's runtime version string (e.g. Ollama <c>/api/version</c>). Returns an
        /// empty string for backends that do not expose a version endpoint.
        /// </summary>
        public virtual Task<string> GetVersionAsync() => Task.FromResult(string.Empty);

        public virtual void Inject(string key, object value)
        {
            PayloadConfig[key] = value;
        }
        public string GetToken()
        {
            return Credential?.ToString();
        }
        public virtual void InitializeHistoryStorage(Storage diskStorage)
        {
            History = new DiskHistory(diskStorage);
            if (History == null)
            {
                throw new InvalidOperationException($"Failed to initialize history storage for client '{Name}'. DiskHistory returned null.");
            }
            History.ReadSystemUser();

            if (History!.Messages.Where(x => x.Role == MessageRole.System.ToString().ToLower()).Any() == false)
            {
                ChatMessage messageSystem = new ChatMessage()
                {
                    Role = MessageRole.System.ToString().ToLower(),
                    Content = "You are a historical fiction content writer assistant. You do internal thought, reasoning steps, or <thought> tags. Give me the direct answer.",
                    Model = Credential?.Model,
                    Name = Credential?.Name,
                    SdkType = Credential?.SdkType
                };
                History!.Messages.Add(messageSystem);
                History.Save();
                History.ReadSystemUser();
            }
        }
        public async Task DrawSpinner(CancellationToken token)
        {
            char[] chars = new char[] { '-', '/', '-', '\\' };
            int i = 0;

            while (!token.IsCancellationRequested)
            {
                Console.Write($".");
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
            Console.WriteLine("");
        }

        private async Task EnsureHistory(string message)
        {
            History?.ReadSystemUser();
            var systemMessag = History?.Messages.Where(x => x.Role == "system").LastOrDefault();
            if(systemMessag == null)
            {
                systemMessag = new ChatMessage { Role = "system", Content = "You are a helpful author assistant for content writing. Reply with high quality content.", Model = Credential?.Model, Name = Credential?.Name, SdkType = Credential?.SdkType };
                History?.Messages.Add(systemMessag);
            }
            var lastMessage = History?.Messages.LastOrDefault();
            if (lastMessage == null || lastMessage.Role != "user")
            {
                History?.Messages.Add(new ChatMessage { Role = "user", Content = message, Model = Credential?.Model, Name = Credential?.Name, SdkType = Credential?.SdkType });
            }
            await Task.FromResult(History);
        }
        private async Task EnsureHistory(string message, string system)
        {
            History?.ReadSystemUser();
            if (string.IsNullOrEmpty(system)) {
                system = "You are a helpful assistant for content writing. Reply with high quality content.";
            }
            var systemMessag = new ChatMessage { Role = "system", Content = system, Model = Credential?.Model, Name = Credential?.Name, SdkType = Credential?.SdkType };
            History?.Messages.Add(systemMessag);
            var user = new ChatMessage { Role = "user", Content = message, Model = Credential?.Model, Name = Credential?.Name, SdkType = Credential?.SdkType };
            History?.Messages.Add(user);
            await Task.FromResult(History);
        }

        public virtual async Task<string> SendMessageAsync(string activity, string message, string system="")
        {
            await EnsureHistory(message, system);

            string result = string.Empty;
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                Logger.LogInformation($"GenAI call started — client: '{Name}', credential: '{InstanceName}', activity: '{activity}'", "GenAIClient");
                for (int i = 1; i <= 5; i++)
                {
                    using var cts = new CancellationTokenSource();
                    Task spinnerTask = DrawSpinner(cts.Token);
                    try
                    {
                        var response = await this.SendMessageAsync(activity, History.Messages);
                        if (OnWrite != null)
                        {
                            OnWrite($"[Attempt {i}] Response received from '{Name}'");
                        }
                        if (string.IsNullOrEmpty(response) || response.Contains("{\"error\":"))
                        {
                            Logger.LogWarning($"GenAI attempt {i}/5 returned an empty or error response from '{Name}'. Retrying.", "GenAIClient");
                            continue;
                        }
                        History?.Messages.Add(new ChatMessage
                        {
                            Role = "assistant",
                            Content = response,
                            Model = Credential?.Model,
                            Name = Credential?.Name,
                            SdkType = Credential?.SdkType
                        });
                        History.Save();
                        result = response;
                        return result;
                    }
                    finally
                    {
                        cts.Cancel();
                        await spinnerTask;
                    }
                }
                Logger.LogWarning($"All 5 GenAI attempts failed for client '{Name}', activity '{activity}'.", "GenAIClient");
            }
            catch (Exception ex)
            {
                Logger.LogError($"GenAI call threw an unexpected exception — client: '{Name}', activity: '{activity}': {ex.Message}", ex, "GenAIClient");
            }
            finally
            {
                stopwatch.Stop();
                Logger.LogInformation($"GenAI call finished — client: '{Name}', activity: '{activity}', elapsed: {stopwatch.Elapsed}", "GenAIClient");
                if (OnWrite != null)
                {
                    OnWrite($"GenAI call '{Name}' finished. Elapsed: {stopwatch.Elapsed}");
                }
            }
            return result;
        }
    }
}
