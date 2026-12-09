using XZen.AI.Workflows.genai;
using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.reusable;
using XZen.AI.Workflows.Utility;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace XZen.AI.Agents.genai
{
    public class CopilotOptions
    {
        public string RootFolder { get; set; }
        public bool AllowFileRead { get; set; } = true;
        public bool AllowFileWrite { get; set; } = true;
        public bool AllowShell { get; set; } = false;
        public string Model { get; set; } = "gemma4:latest";
        public string Endpoint { get; set; } = "http://localhost:11434";
        public string ApiKey { get; set; } = "ollama";
        public bool EnableByod { get; set; } = false;
        public bool Offline { get; set; } = true;
        public bool UseFactoryMethod { get; set; } = true;
    }

    public class CopilotClient : GenAIClient
    {
        public CommandLine CommandLine { get; set; }
        public CopilotOptions Options { get; set; } = new CopilotOptions();
        private readonly GenAIClient _fallback;

        // Path to the Copilot CLI's Node.js loader when bypassing the npm shim.
        private string _copilotLoader;

        /// <summary>The underlying GenAI client used when not invoking the Copilot CLI.</summary>
        public GenAIClient Fallback => _fallback;

        public CopilotClient(GenAIClient fallback) : this(fallback?.Usecase ?? "copilot", fallback?.Credential)
        {   
                _fallback = fallback;
        }

        public CopilotClient(string usecase, GenAICredential credential = null) : base(usecase, credential)
        {
            Options = new CopilotOptions();
            ApplyOptions(credential);

            // Resolve correct binary name on Windows.
            string defaultCommand = OperatingSystem.IsWindows() ? "copilot.cmd" : "copilot";

            // The npm "copilot.cmd" shim re-expands arguments via `%*`, which drops
            // quoting on the prompt and breaks multi-word/multi-line input. Bypass it
            // by invoking the Node.js loader directly, which preserves quoting.
            if (OperatingSystem.IsWindows())
            {
                var cmdPath = FindOnPath("copilot.cmd");
                if (!string.IsNullOrEmpty(cmdPath))
                {
                    var loader = Path.Combine(Path.GetDirectoryName(cmdPath),
                        "node_modules", "@github", "copilot", "npm-loader.js");
                    if (File.Exists(loader))
                    {
                        defaultCommand = "node";
                        _copilotLoader = loader;
                    }
                }
            }

            CommandLine = new CommandLine
            {
                Command = defaultCommand,
                WorkDirectory = string.Empty,
                Argument = string.Empty,
                JsonFormat = string.Empty
            };
        }
        public override void Inject(string key, object value)
        {
            PayloadConfig[key] = value;
            if (Fallback != null)
            {
                _fallback.Inject(key, value);
            }
        }
        private void ApplyOptions(GenAICredential credential)
        {
            var cfg = credential?.Config;
            if (cfg != null)
            {
                Options.RootFolder =  Environment.CurrentDirectory;// GetCfg(cfg, "rootfolder", Options.RootFolder);
                Options.AllowFileRead = GetCfgBool(cfg, "allow_file_read", Options.AllowFileRead);
                Options.AllowFileWrite = GetCfgBool(cfg, "allow_file_write", Options.AllowFileWrite);
                Options.AllowShell = GetCfgBool(cfg, "allow_shell", Options.AllowShell);
                Options.Model = string.IsNullOrWhiteSpace(credential?.Model) ? Options.Model : credential.Model;
                Options.Endpoint = string.IsNullOrWhiteSpace(credential?.Url) ? Options.Endpoint : credential.Url;
                Options.ApiKey = string.IsNullOrWhiteSpace(credential?.ApiKey) ? Options.ApiKey : credential.ApiKey;
                Options.EnableByod = GetCfgBool(cfg, "byod", Options.EnableByod);
                Options.Offline = GetCfgBool(cfg, "offline", Options.Offline);
                Options.UseFactoryMethod = GetCfgBool(cfg, "use_factory_method", Options.UseFactoryMethod);
            }

            bool isOllama = credential != null &&
                (string.Equals(credential.SdkType, "ollama", StringComparison.OrdinalIgnoreCase)
                 || (credential.Url?.IndexOf("11434", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0);

            if (isOllama)
            {
                Options.EnableByod = true;
                Options.Model = string.IsNullOrWhiteSpace(Options.Model) ? credential.Model : Options.Model;
                Options.Endpoint = string.IsNullOrWhiteSpace(Options.Endpoint)
                    ? (credential.Url ?? "http://localhost:11434/v1")
                    : Options.Endpoint;
                Options.ApiKey = string.IsNullOrWhiteSpace(Options.ApiKey) ? (credential.ApiKey ?? "ollama") : Options.ApiKey;
            }
        }

        private static string GetCfg(Dictionary<string, string> cfg, string key, string fallback)
            => cfg.TryGetValue(key, out var v) ? v : fallback;

        private static bool GetCfgBool(Dictionary<string, string> cfg, string key, bool fallback)
            => cfg.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;

        private static string FindOnPath(string fileName)
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                var candidate = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
            return null;
        }

        public override void InitializeHistoryStorage(Storage diskStorage)
        {
            if (_fallback != null)
            {
                _fallback.InitializeHistoryStorage(diskStorage);
                History = _fallback.History;
                return;
            }

            History = new DiskHistory(diskStorage);
            History.Read();
        }

        public override async Task<string> SendMessageAsync(string activity, string message, string system = null)
        {
            if (_fallback != null && Options.UseFactoryMethod == false)
            {
                return await _fallback.SendMessageAsync(activity, message, system);
            }

            History?.Messages.Add(new ChatMessage { Role = "system", Content = system });
            History?.Messages.Add(new ChatMessage { Role = "user", Content = message });

            // Pass the raw message directly to avoid string-escaping edge cases
            string response = await ExecuteCopilotAsync(message, system);

            History?.Messages.Add(new ChatMessage { Role = "assistant", Content = response });
            History?.Save();

            return response;
        }

       

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
        {
            if (_fallback != null && Options.UseFactoryMethod==false)
            {
                return await _fallback.SendMessageAsync(activity, messages);
            }

            foreach (var m in messages)
            {
                History?.Messages.Add(new ChatMessage { Role = m.Role, Content = m.Content });
            }

            var sb = new StringBuilder();
            foreach (var m in messages)
            {
                sb.AppendLine($"[{m.Role}]: {m.Content}");
            }

            return await SendMessageAsync(activity, sb.ToString());
        }

        private async Task<string> ExecuteCopilotAsync(string prompt, string systemInstruction = null)
        {
            try
            {
                // 1. Resolve Root Directory (Root-folder / trusted workspace access)
                string workDir = !string.IsNullOrWhiteSpace(Options.RootFolder)
                    ? Options.RootFolder
                    : (!string.IsNullOrWhiteSpace(CommandLine.WorkDirectory)
                        ? CommandLine.WorkDirectory
                        : Environment.CurrentDirectory);

                var startInfo = new ProcessStartInfo
                {
                    FileName = CommandLine.Command,
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                // When bypassing the npm shim, pass the loader as the first argument.
                if (!string.IsNullOrEmpty(_copilotLoader))
                    startInfo.ArgumentList.Add(_copilotLoader);

                // 2. Set Tool Permissions
                if (Options.AllowFileWrite)
                {
                    startInfo.ArgumentList.Add("--allow-tool=write");
                }
                if (Options.AllowShell)
                {
                    startInfo.ArgumentList.Add("--allow-tool=shell");
                }

                // 3. Configure Headless Non-Interactive Execution
                startInfo.ArgumentList.Add("-p");
                startInfo.ArgumentList.Add("--output-format");
                startInfo.ArgumentList.Add("json");
                string finalPrompt = string.IsNullOrWhiteSpace(systemInstruction)
                    ? prompt
                    : $"[System Instruction: {systemInstruction}]\n\n{prompt}";
                // Flatten newlines so the prompt stays a single shell argument.
                finalPrompt = finalPrompt.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
                startInfo.ArgumentList.Add(finalPrompt);

                // 4. Set Correct Environment Variables for Ollama BYOD.
                //    The Copilot CLI only accepts openai/azure/anthropic provider types.
                //    Ollama exposes an OpenAI-compatible API, so drive it as "openai"
                //    pointed at Ollama's /v1 endpoint.
                if (Options.EnableByod)
                {
                    startInfo.Environment["COPILOT_PROVIDER_TYPE"] = "openai";

                    if (!string.IsNullOrWhiteSpace(Options.Endpoint))
                    {
                        var baseUrl = Options.Endpoint.TrimEnd('/');
                        if (!baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                            baseUrl += "/v1";
                        startInfo.Environment["COPILOT_PROVIDER_BASE_URL"] = baseUrl;
                    }

                    if (!string.IsNullOrWhiteSpace(Options.ApiKey))
                        startInfo.Environment["COPILOT_PROVIDER_API_KEY"] = Options.ApiKey;

                    if (!string.IsNullOrWhiteSpace(Options.Model))
                        startInfo.Environment["COPILOT_MODEL"] = Options.Model;

                    if (Options.Offline)
                        startInfo.Environment["COPILOT_OFFLINE"] = "true";
                }

                using var process = new Process { StartInfo = startInfo };
                if (!process.Start())
                {
                    Logger.LogError($"Failed to start process '{CommandLine.Command}'.", null, "CopilotClient.ExecuteCopilotAsync");
                    return "Error: Failed to start process.";
                }

                // Concurrent reading prevents deadlocks on full stdout/stderr buffers
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();

                await process.WaitForExitAsync();

                string output = await outputTask;
                string error = await errorTask;

                if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(output))
                {
                    Logger.LogError($"Copilot CLI exited with code {process.ExitCode}. Error: {error}", null, "CopilotClient.ExecuteCopilotAsync");
                    return $"Error: {error}";
                }

                // The Copilot CLI is an agent: it may auto-continue after the model
                // stops, producing hallucinated filler. Extract only the first assistant
                // message from the JSONL stream to return the actual answer.
                var answer = ExtractFirstAssistantMessage(output);
                if (!string.IsNullOrWhiteSpace(answer))
                    return answer;

                return output.Trim();
            }
            catch (Exception ex)
            {
                Logger.LogError($"Execution failed: {ex.Message}", ex, "CopilotClient.ExecuteCopilotAsync");
                return $"Exception: {ex.Message}";
            }
        }

        private static string ExtractFirstAssistantMessage(string jsonlOutput)
        {
            if (string.IsNullOrWhiteSpace(jsonlOutput))
                return null;

            foreach (var line in jsonlOutput.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] != '{')
                    continue;

                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("type", out var typeEl) &&
                        typeEl.GetString() == "assistant.message" &&
                        root.TryGetProperty("data", out var dataEl) &&
                        dataEl.TryGetProperty("content", out var contentEl))
                    {
                        var content = contentEl.GetString();
                        if (!string.IsNullOrWhiteSpace(content))
                            return content;
                    }
                }
                catch (JsonException)
                {
                    // Ignore lines that aren't valid JSON.
                }
            }

            return null;
        }
    }
}