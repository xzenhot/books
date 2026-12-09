using XZen.AI.Agents.genai;
using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.reusable;
using XZen.AI.Workflows.Utility;

using System.Diagnostics;

namespace XZen.AI.Workflows.genai
{
    public class GenAIFactory
    {
        public static Dictionary<string, RoundRobinPool<string>> Pools = new Dictionary<string, RoundRobinPool<string>>();
        public static List<GenAICredential> ConfiguredCredentials { get; set; } = new List<GenAICredential>();
        private static readonly Random _rand = new Random();
        private GenAIFactory()
        {

        }

        public GenAIFactory(ApplicationConfiguration appConfig)
        {
            EnsureReadConfig(appConfig);
        }

        private void EnsureReadConfig(ApplicationConfiguration appConfig)
        {
            if (!ConfiguredCredentials.Any())
            {
                var credential = appConfig.GenAI.Credentials.Select(x => new GenAICredential()
                {
                    ApiKey = x.ApiKey ?? x.Key,
                    Model = x.Model,
                    Name = x.Name,
                    SdkType = x.SdkType ?? x.Type,
                    Url = x.Url,
                    Email = x.Email,
                    TimeoutSeconds = x.TimeoutSeconds,
                    Config = x.Config
                }).ToList();
                ConfiguredCredentials = credential;
                foreach (var kv in appConfig.GenAI.Pools)
                {
                    Pools[kv.Key] = new RoundRobinPool<string>(kv.Value);
                }
                Logger.LogInformation($"GenAI configuration loaded: {ConfiguredCredentials.Count} credential(s), {Pools.Count} pool(s)", "GenAIFactory");
            }
        }

        /// <summary>
        /// Create a GenAI client for the given use case. The factory will use the provided
        /// AppConfiguration (expected to contain a top-level "genai" section) and use the
        /// pools/usecase mapping to select a credential in a round-robin fashion.
        /// </summary>
        public GenAIClient CreateGenAIClientByUsecase(ApplicationConfiguration appConfig, string useCase, bool random = false)
        {
            EnsureReadConfig(appConfig);
            var usecaseMap = appConfig.GenAI.Usecase.ContainsKey(useCase) ? appConfig.GenAI.Usecase[useCase] : "default";
            var pool = appConfig.GenAI.Pools.Where(x => x.Key.ToLower() == usecaseMap.ToLower()).FirstOrDefault();

            if (pool.Value == null || !pool.Value.Any())
            {
                throw new InvalidOperationException($"No pool configured for use case '{useCase}' (mapped to '{usecaseMap}'). Check GenAI pools configuration.");
            }

            var cred = pool.Value.FirstOrDefault();
            if (random)
            {
                cred = pool.Value.OrderBy(x => _rand.Next(pool.Value.Count)).First();
            }
            var chosenCred = ConfiguredCredentials.Where(x => x.Name == cred).FirstOrDefault();
            if (chosenCred == null)
            {
                throw new ArgumentException($"No credential found for pool entry '{cred}' (use case: '{useCase}'). Verify credential names in configuration.");
            }
            Logger.LogInformation($"GenAI client selected for use case '{useCase}': credential='{chosenCred.Name}', sdk='{chosenCred.SdkType}', model='{chosenCred.Model}'", "GenAIFactory");
            return CreateClient(chosenCred, useCase);
        }
        public GenAICredential GetNextCredential(string poolName)
        {
            var roundrobin = Pools.ContainsKey(poolName) ? Pools[poolName] : null;
            if (roundrobin == null)
            {
                return null;
            }
            var credname = roundrobin.GetNextConnection();
            var chosenCred = ConfiguredCredentials.Where(x => x.Name == credname).FirstOrDefault();
            return chosenCred;
        }
        public GenAIClient CreateRoundRobin(ApplicationConfiguration appConfig, string useCase)
        {
            var usecaseMap = appConfig.GenAI.Usecase.ContainsKey(useCase) ? appConfig.GenAI.Usecase[useCase] : "default";
            var pool = appConfig.GenAI.Pools.Where(x => x.Key.ToLower() == usecaseMap.ToLower()).FirstOrDefault();
            var chosenCred = GetNextCredential(pool.Key);
            var client = CreateClient(chosenCred, useCase);
            return client;
        }

        public GenAIClient CreateClient(GenAICredential chosenCred, string friendlyName)
        {
            if (chosenCred == null)
            {
                chosenCred = ConfiguredCredentials.Where(x => x.SdkType == "ollama").FirstOrDefault();
                if (chosenCred == null)
                {
                    throw new InvalidOperationException("No credential provided and no fallback Ollama credential found in configuration.");
                }
                Logger.LogWarning($"No credential specified for '{friendlyName}'. Falling back to Ollama credential '{chosenCred.Name}'.", "GenAIFactory");
            }

            var sdk = (chosenCred.SdkType ?? "ollama").Trim();
            Logger.LogInformation($"Creating GenAI client: sdk='{sdk}', credential='{chosenCred.Name}', friendlyName='{friendlyName}'", "GenAIFactory");
            return CreateForSdk(chosenCred, sdk, friendlyName);
        }

        /// <summary>
        /// Creates a client straight from a credential, without a loaded configuration. This is how
        /// in-process hosts (the writer assistant pane, tooling) bind to a model they configured themselves.
        /// </summary>
        public static GenAIClient CreateClientFromCredential(GenAICredential credential, string friendlyName)
        {
            if (credential == null)
            {
                throw new ArgumentNullException(nameof(credential));
            }

            var sdk = (credential.SdkType ?? "ollama").Trim();
            return CreateForSdk(credential, sdk, friendlyName);
        }

        private static GenAIClient CreateForSdk(GenAICredential chosenCred, string sdk, string friendlyName)
        {
            switch (sdk.ToLowerInvariant())
            {
                case "ollama":
                    return new OllamaGenAIClient(friendlyName, chosenCred);
                case "groq":
                    throw new NotSupportedException("Groq GenAI client is not implemented in this runtime.");
                case "openai":
                case "openrouter":
                    return new OpenRouterClient(friendlyName, chosenCred);
                case "nvidia":
                    return new NvidiaGenAIClient(friendlyName, chosenCred);
                case "localai":
                    return new OllamaGenAIClient(friendlyName, chosenCred);
                case "geminicli":
                    return new CommandLineClient(friendlyName, chosenCred);
                case "copilot":
                case "copilotcli":
                    return new CopilotClient(friendlyName, chosenCred);
                default:
                    throw new NotSupportedException($"GenAI SDK type '{sdk}' is not supported. Supported types: ollama, openai, openrouter, nvidia, localai, geminicli, copilot, google, gemini.");
            }
        }
        /// <summary>
        /// Create a client bound to a local LLM endpoint using an explicit model and base URL.
        /// Free-form output is enabled so the model emits plain text (e.g. Markdown).
        /// </summary>
        public static GenAIClient CreateLocalClient(string model, string url, string friendlyName = "content-generation")
        {
            var credential = new GenAICredential
            {
                Name = "local",
                SdkType = "localai",
                Model = model,
                Url = url,
                TimeoutSeconds = 900,
            };
            return new OllamaGenAIClient(friendlyName, credential) { OutputFormat = "" };
        }

        public GenAIClient CreateGenByPoolName(ApplicationConfiguration appConfig, string poolName)
        {
            EnsureReadConfig(appConfig);
            var credential = GetNextCredential(poolName);
            var client = CreateClient(credential, poolName);
            client.InitializeHistoryStorage(new DiskStorage("disk", "./_history"));
            return client;
        }
    } 

}
