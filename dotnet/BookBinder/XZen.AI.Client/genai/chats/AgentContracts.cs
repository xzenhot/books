using System.Collections.Generic;

namespace XZen.AI.Workflows.genai.models
{
    /// <summary>
    /// A single function/tool call requested by the model. <see cref="Arguments"/> holds the raw JSON
    /// object the model emitted, so the executor decides how to parse it.
    /// </summary>
    public class ToolCall
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Arguments { get; set; }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Arguments) ? Name : $"{Name}({Arguments})";
        }
    }

    /// <summary>
    /// Declaration of a callable function handed to the model. <see cref="ParametersJsonSchema"/> is a
    /// JSON Schema object describing the arguments, e.g. <c>{"type":"object","properties":{...}}</c>.
    /// </summary>
    public class ToolDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string ParametersJsonSchema { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
    }

    /// <summary>Token accounting reported by the backend, when it reports one.</summary>
    public class ChatUsage
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }

        public override string ToString()
        {
            return $"{PromptTokens}+{CompletionTokens}={TotalTokens}";
        }
    }

    public enum ChatStreamKind
    {
        /// <summary>A chunk of user-visible answer text.</summary>
        Delta,

        /// <summary>A chunk of reasoning text emitted by a thinking model.</summary>
        Thinking,

        /// <summary>The model asked for a tool to be invoked.</summary>
        ToolCall,

        /// <summary>Token accounting for the turn.</summary>
        Usage,

        /// <summary>The turn finished normally.</summary>
        Done,

        /// <summary>The turn failed; <see cref="ChatStreamEvent.Error"/> carries a user-safe message.</summary>
        Error
    }

    /// <summary>
    /// One observable step of a model turn. Streaming backends emit <see cref="ChatStreamKind.Delta"/> per
    /// token; buffered backends emit a single delta. Consumers switch on <see cref="Kind"/>.
    /// </summary>
    public class ChatStreamEvent
    {
        public ChatStreamKind Kind { get; set; }
        public string Text { get; set; }
        public string Thinking { get; set; }
        public ToolCall ToolCall { get; set; }
        public ChatUsage Usage { get; set; }
        public string Error { get; set; }

        /// <summary>1-based agent step this event belongs to.</summary>
        public int Step { get; set; }

        public static ChatStreamEvent Delta(string text) =>
            new ChatStreamEvent { Kind = ChatStreamKind.Delta, Text = text };

        public static ChatStreamEvent ThinkingDelta(string text) =>
            new ChatStreamEvent { Kind = ChatStreamKind.Thinking, Thinking = text };

        public static ChatStreamEvent ForToolCall(ToolCall call, int step = 0) =>
            new ChatStreamEvent { Kind = ChatStreamKind.ToolCall, ToolCall = call, Step = step };

        public static ChatStreamEvent FromUsage(ChatUsage usage, int step = 0) =>
            new ChatStreamEvent { Kind = ChatStreamKind.Usage, Usage = usage, Step = step };

        public static ChatStreamEvent Done(int step = 0, ChatUsage usage = null) =>
            new ChatStreamEvent { Kind = ChatStreamKind.Done, Step = step, Usage = usage };

        public static ChatStreamEvent FromError(string error) =>
            new ChatStreamEvent { Kind = ChatStreamKind.Error, Error = error };

        public override string ToString()
        {
            return Kind switch
            {
                ChatStreamKind.Delta => $"delta({Text?.Length ?? 0})",
                ChatStreamKind.Thinking => $"thinking({Thinking?.Length ?? 0})",
                ChatStreamKind.ToolCall => $"tool:{ToolCall?.Name}",
                ChatStreamKind.Usage => $"usage:{Usage}",
                ChatStreamKind.Error => $"error:{Error}",
                _ => "done"
            };
        }
    }

    /// <summary>Result of invoking one tool, kept for the transcript and for the model's next turn.</summary>
    public class ToolInvocation
    {
        public string CallId { get; set; }
        public string Name { get; set; }
        public string Arguments { get; set; }
        public string Result { get; set; }
        public bool IsError { get; set; }
        public long ElapsedMs { get; set; }
    }

    /// <summary>Outcome of one <c>GenAIClient.RunAgentAsync</c> loop.</summary>
    public class AgentTurn
    {
        public string Text { get; set; } = string.Empty;
        public string Thinking { get; set; } = string.Empty;
        public List<ToolCall> ToolCalls { get; set; } = new List<ToolCall>();
        public List<ToolInvocation> Invocations { get; set; } = new List<ToolInvocation>();
        public int Steps { get; set; }
        public ChatUsage Usage { get; set; }

        /// <summary><c>done</c>, <c>max-steps</c> or <c>cancelled</c>.</summary>
        public string StopReason { get; set; } = "done";
    }

    /// <summary>
    /// Raised when a backend call fails in a way the caller is expected to handle (transport, HTTP status,
    /// or a model-side error). The message is safe to show to a user.
    /// </summary>
    public class GenAIClientException : Exception
    {
        public int StatusCode { get; }

        public GenAIClientException(string message, int statusCode = 0, Exception innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
        }
    }
}
