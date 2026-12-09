using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace XZen.AI.Workflows.Utility
{
    /// <summary>
    /// Defines severity levels for application logging.
    /// </summary>
    public enum LogLevel
    {
        Verbose,
        Debug,
        Information,
        Warning,
        Error,
        Fatal
    }

    /// <summary>
    /// Represents a single recorded event within the logging system.
    /// </summary>
    public class LogEntry
    {
        public DateTime Timestamp { get; set; }
        public LogLevel Level { get; set; }
        public string Category { get; set; }
        public string Message { get; set; }
        public string? Exception { get; set; }
        public string? CorrelationId { get; set; }
        public object? Data { get; set; }
    }
    public class Message
    {
        public string Name { get; set; } = "Log";
        public string Content { get; set; }
        public LogLevel LogLevel = LogLevel.Warning;

        public Message() { }
        public Message(string content, LogLevel level)
        {
            LogLevel = level;
            Content = content;
        }
    }
    public class Subscriber
    {
        public string Key { get; set; }
        public string On { get; set; }
        public Action<Message> Action { get; set; }
        public Subscriber() { }
    }

    /// <summary>
    /// Provides thread-safe, background-queued application logging capabilities.
    /// </summary>
    public static class Logger
    {
        private static readonly object _sync = new object();
        private static bool _initialized = false;
        private static LogLevel _logLevel = LogLevel.Information;
        private static string _logFilePath = "./_logs/app.log";
        private static int _maxFileSizeMB = 10;
        private static int _maxFiles = 5;
        private static bool _compressFiles = true;
        private static bool _consoleEnabled = true;
        private static bool _fileEnabled = true;
        private static bool _jsonFormat = false;
        private static ConcurrentQueue<LogEntry> _logQueue = new ConcurrentQueue<LogEntry>();
        private static CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        private static Task? _backgroundTask;
        public static List<Subscriber> Subscribers = new List<Subscriber>();
        /// <summary>
        /// Initializes the application logger, loading configuration and starting the background processing queue.
        /// </summary>
        public static void SetLogLevel(LogLevel level)
        {
            _logLevel = level;
        }

        /// <summary>Suppresses console output (used by the MCP stdio server to keep stdout reserved for JSON-RPC).</summary>
        public static void DisableConsole() => _consoleEnabled = false;

        /// <summary>Re-enables console output.</summary>
        public static void EnableConsole() => _consoleEnabled = true;

        public static void Initialize()
        {
            if (_initialized) return;

            LoadConfiguration();
            EnsureLogDirectory();
            StartBackgroundLogging();

            _initialized = true;
        }

        private static void LoadConfiguration()
        {
            try
            {
                var config = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(
                    File.ReadAllText("appSettings.json"),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                );

                if (config != null && config.TryGetValue("Logging", out var loggingConfig))
                {
                    var loggingDict = loggingConfig as Dictionary<string, object>;
                    if (loggingDict != null)
                    {
                        if (loggingDict.TryGetValue("LogLevel", out var logLevel))
                        {
                            Enum.TryParse<LogLevel>(logLevel.ToString(), true, out _logLevel);
                        }

                        if (loggingDict.TryGetValue("File", out var fileConfig))
                        {
                            var fileDict = fileConfig as Dictionary<string, object>;
                            if (fileDict != null)
                            {
                                if (fileDict.TryGetValue("Path", out var path))
                                    _logFilePath = path.ToString();
                                if (fileDict.TryGetValue("MaxSizeMB", out var maxSize) && int.TryParse(maxSize.ToString(), out int size))
                                    _maxFileSizeMB = size;
                                if (fileDict.TryGetValue("MaxFiles", out var maxFiles) && int.TryParse(maxFiles.ToString(), out int files))
                                    _maxFiles = files;
                                if (fileDict.TryGetValue("Compress", out var compress))
                                    _compressFiles = bool.Parse(compress.ToString());
                            }
                        }

                        if (loggingDict.TryGetValue("Console", out var consoleConfig))
                        {
                            var consoleDict = consoleConfig as Dictionary<string, object>;
                            if (consoleDict != null)
                            {
                                if (consoleDict.TryGetValue("Enabled", out var enabled))
                                    _consoleEnabled = bool.Parse(enabled.ToString());
                                if (consoleDict.TryGetValue("Format", out var format) && format.ToString().Equals("json", StringComparison.OrdinalIgnoreCase))
                                    _jsonFormat = true;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Use defaults if configuration fails
            }
        }

        private static void EnsureLogDirectory()
        {
            try
            {
                var logDirectory = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(logDirectory) && !Directory.Exists(logDirectory))
                {
                    Directory.CreateDirectory(logDirectory);
                }
            }
            catch
            {
                // Log directory creation failed, will log to current directory
                _logFilePath = "app.log";
            }
        }

        private static void StartBackgroundLogging()
        {
            _backgroundTask = Task.Run(async () =>
            {
                while (!_cancellationTokenSource.Token.IsCancellationRequested)
                {
                    try
                    {
                        if (_logQueue.TryDequeue(out var logEntry))
                        {
                            WriteLogEntry(logEntry);
                        }
                        else
                        {
                            await Task.Delay(100, _cancellationTokenSource.Token);
                        }
                    }
                    catch
                    {
                        // Continue processing even if one log fails
                    }
                }
            }, _cancellationTokenSource.Token);
        }

        /// <summary>
        /// Gracefully shuts down the logger, cancelling background tasks and flushing pending logs.
        /// </summary>
        public static void Shutdown()
        {
            try
            {
                _cancellationTokenSource.Cancel();
                _backgroundTask?.Wait(TimeSpan.FromSeconds(5));
                Flush();
            }
            catch
            {
                // Ignore shutdown errors
            }
            finally
            {
                _initialized = false;
            }
        }

        /// <summary>
        /// Blocks and synchronously writes all currently queued log entries to their configured destinations.
        /// </summary>
        public static void Flush()
        {
            try
            {
                while (_logQueue.TryDequeue(out var logEntry))
                {
                    WriteLogEntry(logEntry);
                }
            }
            catch
            {
                // Ignore flush errors
            }
        }

        public static void Subscribe(string id, string on, Action<Message> action)
        {
            Subscribers.Add(new Subscriber()
            {
                Key = id,
                On = on,
                Action = action
            });
        }
        private static void InvokeActions(string message, LogLevel level)
        {
            var actions = Subscribers.Where(x => x.On == "log").ToList();
            foreach (var action in actions)
            {
                action.Action(new Message(message, level));
            }
        }

        /// <summary>
        /// Determines if the specified log level is currently enabled based on configuration.
        /// </summary>
        /// <param name="level">The <see cref="LogLevel"/> to check.</param>
        /// <returns>True if the level is enabled; otherwise, false.</returns>
        public static bool IsEnabled(LogLevel level)
        {
            return level >= _logLevel;
        }

        /// <summary>
        /// Begins a logical logging scope tracking a specific correlation ID.
        /// </summary>
        /// <param name="correlationId">The identifier to correlate subsequent log entries.</param>
        /// <returns>An <see cref="IDisposable"/> scope that restores the previous correlation ID when disposed.</returns>
        public static IDisposable BeginScope(string correlationId)
        {
            return new LoggerScope(correlationId);
        }

        /// <summary>
        /// Logs a message at the <see cref="LogLevel.Verbose"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogVerbose(string message, string category = "General", object? data = null)
        {
            Log(LogLevel.Verbose, message, category, data);
            InvokeActions(message, LogLevel.Verbose);
        }

        /// <summary>
        /// Logs a message at the <see cref="LogLevel.Debug"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogDebug(string message, string category = "General", object? data = null)
        {
            Log(LogLevel.Debug, message, category, data);
            InvokeActions(message, LogLevel.Debug);
        }

        /// <summary>
        /// Logs a message at the <see cref="LogLevel.Information"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogInformation(string message, string category = "General", object? data = null, ConsoleColor fcolor = ConsoleColor.Gray)
        {
            Log(LogLevel.Information, message, category, data);
            InvokeActions(message, LogLevel.Information);
        }

        /// <summary>
        /// Logs a message at the <see cref="LogLevel.Warning"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogWarning(string message, string category = "General", object? data = null)
        {
            Log(LogLevel.Warning, message, category, data);
            InvokeActions(message, LogLevel.Warning);
        }

        /// <summary>
        /// Logs a message and optionally an exception at the <see cref="LogLevel.Error"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="exception">The associated exception, if any.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogError(string message, Exception? exception = null, string category = "General", object? data = null)
        {
            Log(LogLevel.Error, message, category, data, exception);
            InvokeActions(message, LogLevel.Error);
        }

        /// <summary>
        /// Logs a message and optionally an exception at the <see cref="LogLevel.Fatal"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="exception">The associated exception, if any.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void LogFatal(string message, Exception? exception = null, string category = "General", object? data = null)
        {
            Log(LogLevel.Fatal, message, category, data, exception);
            InvokeActions(message, LogLevel.Fatal);
        }

        /// <summary>
        /// Alias for logging an error message. Logs at the <see cref="LogLevel.Error"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="exception">The associated exception, if any.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void Error(string message, Exception? exception = null, string category = "General", object? data = null)
        {
            Log(LogLevel.Error, message, category, data, exception);

        }

        /// <summary>
        /// Alias for logging an information message. Logs at the <see cref="LogLevel.Information"/> level.
        /// </summary>
        /// <param name="message">The log message.</param>
        /// <param name="category">The category of the log.</param>
        /// <param name="data">Additional context data.</param>
        public static void Info(string message, string category = "General", object? data = null)
        {
            Log(LogLevel.Information, message, category, data);
        }

        private static void Log(LogLevel level, string message, string category, object? data, Exception? exception = null)
        {
            if (!IsEnabled(level)) return;

            var logEntry = new LogEntry
            {
                Timestamp = DateTime.UtcNow,
                Level = level,
                Category = category,
                Message = message,
                Exception = exception?.ToString(),
                CorrelationId = LoggerScope.CurrentCorrelationId,
                Data = data
            };

            _logQueue.Enqueue(logEntry);
        }

        private static void WriteLogEntry(LogEntry logEntry)
        {
            try
            {
                string logMessage = _jsonFormat
                    ? JsonSerializer.Serialize(logEntry, new JsonSerializerOptions { WriteIndented = false })
                    : FormatLogEntry(logEntry);

                // Write to debug output for development purposes
                Debug.WriteLine(logMessage);
                
                if (_consoleEnabled)
                {
                    if (logEntry.Level == LogLevel.Error)
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                    }
                    else if (logEntry.Level == LogLevel.Information)
                    {
                        Console.ForegroundColor = ConsoleColor.Blue;
                    }
                    else if (logEntry.Level == LogLevel.Verbose)
                    {
                        Console.ForegroundColor = ConsoleColor.White;
                    }
                    else if (logEntry.Level == LogLevel.Warning)
                    {

                        Console.ForegroundColor = ConsoleColor.Yellow;

                    }
                    Console.WriteLine(logMessage);

                    Console.ResetColor();
                }

                if (_fileEnabled)
                {
                    WriteToFile(logMessage);
                }
            }
            catch
            {
                // Fallback to console if file writing fails
                Console.WriteLine(logEntry.Message);
            }
        }

        private static string FormatLogEntry(LogEntry logEntry)
        {
            var timestamp = logEntry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff");
            var level = logEntry.Level.ToString().ToUpper();
            var correlation = !string.IsNullOrEmpty(logEntry.CorrelationId) ? $"[{logEntry.CorrelationId}]" : "";
            var category = !string.IsNullOrEmpty(logEntry.Category) ? $"[{logEntry.Category}]" : "";

            var message = $"{timestamp} {level} {logEntry.Message}";

            if (!string.IsNullOrEmpty(logEntry.Exception))
            {
                message += $"\n{logEntry.Exception}";
            }

            return message;
        }

        private static void WriteToFile(string logMessage)
        {
            try
            {
                var fileInfo = new FileInfo(_logFilePath);
                if (fileInfo.Exists && fileInfo.Length > _maxFileSizeMB * 1024 * 1024)
                {
                    RotateLogs();
                }

                lock (_sync)
                {
                    File.AppendAllText(_logFilePath, logMessage + "\n", Encoding.UTF8);
                }
            }
            catch
            {
                // Ignore file write errors
            }
        }

        private static void RotateLogs()
        {
            try
            {
                var logDirectory = Path.GetDirectoryName(_logFilePath);
                var logName = Path.GetFileNameWithoutExtension(_logFilePath);
                var logExtension = Path.GetExtension(_logFilePath);

                var existingFiles = Directory.GetFiles(logDirectory, logName + ".*" + logExtension)
                    .OrderByDescending(f => f)
                    .ToList();

                // Delete oldest file if we have too many
                if (existingFiles.Count >= _maxFiles)
                {
                    var oldestFile = existingFiles.Last();
                    File.Delete(oldestFile);
                    existingFiles.RemoveAt(existingFiles.Count - 1);
                }

                // Rename existing files
                for (int i = existingFiles.Count - 1; i >= 0; i--)
                {
                    var newFileName = i == existingFiles.Count - 1
                        ? $"{logName}.{i + 1}{logExtension}"
                        : $"{logName}.{i + 1}{logExtension}";

                    File.Move(existingFiles[i], Path.Combine(logDirectory, newFileName));
                }

                // Compress the oldest file
                if (_compressFiles && existingFiles.Count > 0)
                {
                    var oldest = existingFiles.Last();
                    CompressFile(oldest);
                }
            }
            catch
            {
                // Ignore rotation errors
            }
        }

        private static void CompressFile(string filePath)
        {
            try
            {
                var compressedPath = filePath + ".gz";
                using (var sourceStream = File.OpenRead(filePath))
                using (var targetStream = File.Create(compressedPath))
                using (var compressionStream = new System.IO.Compression.GZipStream(targetStream, System.IO.Compression.CompressionMode.Compress))
                {
                    sourceStream.CopyTo(compressionStream);
                }
                File.Delete(filePath);
            }
            catch
            {
                // Ignore compression errors
            }
        }
        public static string GetMethod(int level = 1)
        {
            StackTrace stackTrace = new StackTrace();
            // Get the calling frame (1 = caller of current method)
            StackFrame frame = stackTrace.GetFrame(level);
            var method = frame.GetMethod();
            return method?.Name;
        }
        private class LoggerScope : IDisposable
        {
            public static string? CurrentCorrelationId { get; private set; }
            private string? _previousCorrelationId;

            public LoggerScope(string correlationId)
            {
                _previousCorrelationId = CurrentCorrelationId;
                CurrentCorrelationId = correlationId;
            }

            public void Dispose()
            {
                CurrentCorrelationId = _previousCorrelationId;
            }
        }
    }
}