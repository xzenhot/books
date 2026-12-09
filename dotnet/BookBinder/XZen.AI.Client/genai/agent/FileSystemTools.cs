using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using XZen.AI.Workflows.genai.models;

namespace XZen.AI.Workflows.genai.agent
{
    /// <summary>
    /// File tools for an agent working inside a single directory tree. Every path is resolved against
    /// <see cref="_root"/> and rejected if it escapes, so the model can never touch anything outside the
    /// configured workspace.
    /// </summary>
    public sealed class FileSystemTools
    {
        private readonly string _root;
        private readonly bool _allowWrite;
        private readonly long _maxReadBytes;

        public FileSystemTools(string root, bool allowWrite = false, long maxReadBytes = 256 * 1024)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new ArgumentException("A workspace root is required.", nameof(root));
            }

            _root = TrimTrailingSeparator(Path.GetFullPath(root));
            _allowWrite = allowWrite;
            _maxReadBytes = maxReadBytes <= 0 ? 256 * 1024 : maxReadBytes;
        }

        public string Root => _root;

        public bool AllowWrite => _allowWrite;

        /// <summary>Builds the tool set: list/read always, write only when explicitly enabled.</summary>
        public List<IAgentTool> Create()
        {
            var tools = new List<IAgentTool>
            {
                new ListFilesTool(_root),
                new ReadFileTool(_root, _maxReadBytes)
            };

            if (_allowWrite)
            {
                tools.Add(new WriteFileTool(_root));
            }

            return tools;
        }

        /// <summary>Resolves a model-supplied relative path and refuses anything outside the workspace.</summary>
        internal static string ResolveInside(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                throw new AgentToolException("A path is required.");
            }

            var fullRoot = TrimTrailingSeparator(Path.GetFullPath(root));
            var candidate = TrimTrailingSeparator(Path.GetFullPath(Path.Combine(fullRoot, relativePath)));

            if (!IsInside(fullRoot, candidate))
            {
                throw new AgentToolException($"'{relativePath}' is outside the workspace.");
            }

            // A junction or symlink planted inside the workspace can still point at the rest of the disk, so
            // the real target of every segment has to be inside as well.
            if (!IsInside(fullRoot, RealPath(fullRoot, candidate)))
            {
                throw new AgentToolException($"'{relativePath}' resolves outside the workspace.");
            }

            return candidate;
        }

        /// <summary>
        /// Separator-aware containment test. A bare <c>StartsWith(root)</c> would accept
        /// <c>C:\workspace-evil</c> for the root <c>C:\workspace</c>.
        /// </summary>
        private static bool IsInside(string root, string path)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Walks the path one segment at a time from <paramref name="root"/>, dereferencing every link it
        /// meets, so a link anywhere below the root cannot be used to step outside it.
        /// </summary>
        private static string RealPath(string root, string path)
        {
            var relative = Path.GetRelativePath(root, path);
            if (relative is "." or "")
            {
                return root;
            }

            var current = root;
            foreach (var segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Dereference(Path.Combine(current, segment));
            }

            return TrimTrailingSeparator(current);
        }

        /// <summary>Final target of a link, or the path itself when it is not one (or does not exist yet).</summary>
        private static string Dereference(string path)
        {
            try
            {
                FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                if (!info.Exists)
                {
                    return path;
                }

                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                return target is null ? path : TrimTrailingSeparator(Path.GetFullPath(target.FullName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return path;
            }
        }

        /// <summary>
        /// Drops a trailing separator so "." and "" resolve to the root itself, while keeping the separator
        /// on a drive root (<c>C:\</c>) so <see cref="Path.Combine(string, string)"/> stays absolute.
        /// </summary>
        internal static string TrimTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0)
            {
                return path;
            }

            return trimmed.EndsWith(':') ? trimmed + Path.DirectorySeparatorChar : trimmed;
        }

        internal static string ReadArgument(string argumentsJson, string name)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson)) return string.Empty;

            try
            {
                var token = JObject.Parse(argumentsJson)[name];
                return token == null ? string.Empty : token.ToString();
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or FormatException)
            {
                throw new AgentToolException($"Arguments are not a JSON object: {ex.Message}", ex);
            }
        }

        private sealed class ListFilesTool : IAgentTool
        {
            private readonly string _root;

            public ListFilesTool(string root) => _root = root;

            public string Name => "list_files";

            public string Description => "Lists files and folders under a workspace-relative directory.";

            public string ParametersJsonSchema =>
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"Directory relative to the workspace root. Use '.' for the root.\"}},\"required\":[\"path\"]}";

            public ToolDefinition ToDefinition() => new ToolDefinition
            {
                Name = Name,
                Description = Description,
                ParametersJsonSchema = ParametersJsonSchema
            };

            public Task<string> InvokeAsync(string argumentsJson, CancellationToken cancellationToken = default)
            {
                var relative = ReadArgument(argumentsJson, "path");
                if (string.IsNullOrWhiteSpace(relative)) relative = ".";

                var directory = ResolveInside(_root, relative);
                if (!Directory.Exists(directory))
                {
                    throw new AgentToolException($"Directory '{relative}' does not exist.");
                }

                var builder = new StringBuilder();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory)
                             .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                             .Take(400))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var isDirectory = Directory.Exists(entry);
                    var name = Path.GetFileName(entry);
                    var size = isDirectory ? 0 : new FileInfo(entry).Length;
                    builder.AppendLine(isDirectory ? $"[dir]  {name}" : $"[file] {name}  ({size} bytes)");
                }

                return Task.FromResult(builder.Length == 0 ? "(empty)" : builder.ToString());
            }
        }

        private sealed class ReadFileTool : IAgentTool
        {
            private readonly string _root;
            private readonly long _maxBytes;

            public ReadFileTool(string root, long maxBytes)
            {
                _root = root;
                _maxBytes = maxBytes;
            }

            public string Name => "read_file";

            public string Description => "Reads a UTF-8 text file from the workspace.";

            public string ParametersJsonSchema =>
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"File path relative to the workspace root.\"}},\"required\":[\"path\"]}";

            public ToolDefinition ToDefinition() => new ToolDefinition
            {
                Name = Name,
                Description = Description,
                ParametersJsonSchema = ParametersJsonSchema
            };

            public Task<string> InvokeAsync(string argumentsJson, CancellationToken cancellationToken = default)
            {
                var relative = ReadArgument(argumentsJson, "path");
                var file = ResolveInside(_root, relative);

                if (!File.Exists(file))
                {
                    throw new AgentToolException($"File '{relative}' does not exist.");
                }

                var info = new FileInfo(file);
                if (info.Length > _maxBytes)
                {
                    throw new AgentToolException($"'{relative}' is {info.Length} bytes; the limit is {_maxBytes}.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(File.ReadAllText(file));
            }
        }

        private sealed class WriteFileTool : IAgentTool
        {
            private readonly string _root;

            public WriteFileTool(string root) => _root = root;

            public string Name => "write_file";

            public string Description => "Creates or overwrites a UTF-8 text file inside the workspace.";

            public string ParametersJsonSchema =>
                "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"File path relative to the workspace root.\"},\"content\":{\"type\":\"string\",\"description\":\"Full file contents.\"}},\"required\":[\"path\",\"content\"]}";

            public ToolDefinition ToDefinition() => new ToolDefinition
            {
                Name = Name,
                Description = Description,
                ParametersJsonSchema = ParametersJsonSchema
            };

            public Task<string> InvokeAsync(string argumentsJson, CancellationToken cancellationToken = default)
            {
                var relative = ReadArgument(argumentsJson, "path");
                var content = ReadArgument(argumentsJson, "content");
                var file = ResolveInside(_root, relative);

                cancellationToken.ThrowIfCancellationRequested();
                var parent = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                File.WriteAllText(file, content, new UTF8Encoding(false));
                return Task.FromResult($"Wrote {content?.Length ?? 0} characters to '{relative}'.");
            }
        }
    }
}
