using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using XZen.AI.Workflows.genai.models;

namespace XZen.AI.Workflows.genai.agent
{
    /// <summary>
    /// A capability the model may invoke during an agent turn. Implementations must be side-effect aware:
    /// <c>GenAIClient.RunAgentAsync</c> executes whatever the model asks for.
    /// </summary>
    public interface IAgentTool
    {
        /// <summary>Function name as the model sees it, e.g. <c>read_file</c>.</summary>
        string Name { get; }

        /// <summary>One-line description used by the model to decide when to call it.</summary>
        string Description { get; }

        /// <summary>JSON Schema for the arguments object.</summary>
        string ParametersJsonSchema { get; }

        /// <summary>
        /// Runs the tool. <paramref name="argumentsJson"/> is the raw JSON object the model produced.
        /// Return a plain-text result; throw <see cref="AgentToolException"/> to report a handled failure.
        /// </summary>
        Task<string> InvokeAsync(string argumentsJson, CancellationToken cancellationToken = default);

        /// <summary>Projects this tool into the wire declaration sent to the model.</summary>
        ToolDefinition ToDefinition();
    }

    /// <summary>A tool failure whose message may be fed back to the model and shown to the user.</summary>
    public class AgentToolException : Exception
    {
        public AgentToolException(string message, Exception innerException = null) : base(message, innerException)
        {
        }
    }

    public static class AgentToolExtensions
    {
        /// <summary>Projects a set of tools into the declarations sent with the request.</summary>
        public static List<ToolDefinition> ToDefinitions(this IEnumerable<IAgentTool> tools)
        {
            var definitions = new List<ToolDefinition>();
            if (tools == null) return definitions;

            foreach (var tool in tools)
            {
                if (tool == null) continue;
                definitions.Add(tool.ToDefinition());
            }

            return definitions;
        }
    }
}
