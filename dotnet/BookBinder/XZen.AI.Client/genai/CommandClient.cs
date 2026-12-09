using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.reusable;
using XZen.AI.Workflows.Utility;

using System.Diagnostics;
using System.Text;

namespace XZen.AI.Workflows.genai
{
    public class CommandLine
    {
        public string Command { get; set; } = "CMD";
        public string WorkDirectory { get; set; } = string.Empty;
        public string Argument { get; set; } = "/C gemini -p \"{prompt}\"";
        public string JsonFormat { get; set; } = "[{ 'sl': 1, 'reason': 'some reasy' }]";
    }
    public class CommandLineClient : GenAIClient
    {
        public CommandLine CommandLine { get; set; }

        public CommandLineClient(string usecase, GenAICredential credential = null) : base(usecase, credential)
        {
            CommandLine = new CommandLine
            {
                Command = "CMD",
                WorkDirectory = string.Empty,
                Argument = "/C gemini -p \"{prompt}\"",
                JsonFormat = "[{ 'sl': 1, 'reason': 'some reason' }]"
            };
            this.Name = this.GetType().Name;
        }

        public override void InitializeHistoryStorage(Storage diskStorage)
        {
            History = new DiskHistory(diskStorage);
            History.Read();
        }

        public override async Task<string> SendMessageAsync(string activity, string message, string system=null)
        {
            History?.Messages.Add(new ChatMessage { Role = "system", Content = system });
            History?.Messages.Add(new ChatMessage { Role = "user", Content = message });

            message = message + CommandLine.JsonFormat;

            string args = CommandLine.Argument ?? string.Empty;
            string safeMessage = message.Replace("\"", "\\\"");

            if (args.Contains("{prompt}"))
            {
                args = args.Replace("{prompt}", safeMessage);
            }
            else
            {
                args = $"{args} \"{safeMessage}\"";
            }

            var response = ExecuteCommand(CommandLine.Command, args);

          
            History?.Messages.Add(new ChatMessage { Role = "assistant", Content = response });

            History?.Save();

            return await Task.FromResult(response);
        }

        public override async Task<string> SendMessageAsync(string activity, List<ChatMessage> messages)
        {
            foreach (var m in messages)
            {
                History?.Messages.Add(new ChatMessage { Role = m.Role, Content = m.Content });
            }

            var sb = new StringBuilder();
            foreach (var m in messages)
            {
                sb.AppendLine($"[{m.Role}] {m.Content}");
            }

            var prompt = sb.ToString();
            return await SendMessageAsync(activity, prompt);
        }

        private string ExecuteCommand(string command, string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo()
                {
                    FileName = command,
                    WorkingDirectory = string.IsNullOrEmpty(CommandLine.WorkDirectory) ? Environment.CurrentDirectory : CommandLine.WorkDirectory,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    Logger.LogError($"Failed to start process '{command}'. Process.Start returned null.", null, "CommandLineClient.ExecuteCommand");
                    return "Error: Failed to start process.";
                }

                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();

                process.WaitForExit();

                if (!string.IsNullOrWhiteSpace(error) && string.IsNullOrWhiteSpace(output))
                {
                    Logger.LogError($"Command '{command}' exited with stderr output and no stdout. Error: {error}", null, "CommandLineClient.ExecuteCommand");
                    return $"Error: {error}";
                }

                return output;
            }
            catch (Exception ex)
            {
                Logger.LogError($"Command execution failed for '{command}': {ex.Message}", ex, "CommandLineClient.ExecuteCommand");
                return $"Exception: {ex.Message}";
            }
        }
    }

}