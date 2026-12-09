using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using XZen.AI.Workflows.genai.agent;
using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.reusable;
using XZen.AI.Workflows.Utility;

namespace XZen.AI.Workflows.genai
{
    /// <summary>
    /// Base class for every model backend. Backends implement the buffered
    /// <see cref="SendMessageAsync(string, List{ChatMessage})"/>; streaming and the agent loop are built on
    /// top of it and can be overridden by backends that talk to a streaming API natively.
    /// </summary>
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

        /// <summary>
        /// Receives every event of a streaming or agent turn. Set by hosts that render progress (a UI pane,
        /// a progress bar); left null by batch callers.
        /// </summary>
        public Action<ChatStreamEvent> OnStreamEvent { get; set; }

        /// <summary>Whether <see cref="StreamMessageAsync"/> produces real deltas rather than one chunk.</summary>
        public virtual bool SupportsStreaming => false;

        /// <summary>Whether the backend understands <see cref="ToolDefinition"/> and emits <see cref="ToolCall"/>.</summary>
        public virtual bool SupportsTools => false;

        /// <summary>
        /// Draws a progress spinner on <see cref="Console"/>. Disable it for windowed hosts, where the writes
        /// are invisible and the 500 ms tick only delays completion.
        /// </summary>
        public bool ShowSpinner { get; set; } = true;

        public GenAIClient(string usecase, GenAICredential credential = null)
        {
            this.Usecase = usecase;
            Credential = credential;
            InstanceName = credential?.Name;
        }

        public abstract Task<string> SendMessageAsync(string activity, List<ChatMessage> messages);

        /// <summary>Cancellable form of <see cref="SendMessageAsync(string, List{ChatMessage})"/>.</summary>
        public virtual Task<string> SendMessageAsync(string activity, List<ChatMessage> messages, CancellationToken cancellationToken)
            => SendMessageAsync(activity, messages);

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

        /// <summary>
        /// Drops any cached transport (HTTP client, connection) so the next call picks up changed
        /// credentials. Backends that cache connections override this.
        /// </summary>
        public virtual void ResetTransport()
        {
        }

        /// <summary>
        /// Streams one model turn as a sequence of events. The default implementation falls back to the
        /// buffered call and emits the whole answer as a single <see cref="ChatStreamKind.Delta"/>, so every
        /// existing backend supports streaming without changes.
        /// </summary>
        public virtual async IAsyncEnumerable<ChatStreamEvent> StreamMessageAsync(
            string activity,
            List<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string text = null;
            string failure = null;

            try
            {
                text = await SendMessageAsync(activity, messages, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failure = Describe(ex);
            }

            if (failure != null)
            {
                yield return ChatStreamEvent.FromError(failure);
                yield break;
            }

            if (!string.IsNullOrEmpty(text))
            {
                yield return ChatStreamEvent.Delta(text);
            }

            yield return ChatStreamEvent.Done();
        }

        /// <summary>
        /// Runs a bounded agent loop: stream a turn, execute any tools the model requested, feed the results
        /// back and repeat until the model answers without tools or <paramref name="maxSteps"/> is reached.
        /// </summary>
        public virtual async Task<AgentTurn> RunAgentAsync(
            string activity,
            List<ChatMessage> messages,
            IReadOnlyList<IAgentTool> tools,
            int maxSteps = 8,
            CancellationToken cancellationToken = default)
        {
            if (messages == null) throw new ArgumentNullException(nameof(messages));
            if (maxSteps <= 0) maxSteps = 1;

            var turn = new AgentTurn();
            var toolMap = new Dictionary<string, IAgentTool>(StringComparer.OrdinalIgnoreCase);
            var definitions = new List<ToolDefinition>();

            if (tools != null)
            {
                foreach (var tool in tools)
                {
                    if (tool == null) continue;
                    toolMap[tool.Name] = tool;
                    definitions.Add(tool.ToDefinition());
                }
            }

            var working = new List<ChatMessage>(messages);
            var answer = new StringBuilder();
            var thinking = new StringBuilder();

            for (var step = 1; step <= maxSteps; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                turn.Steps = step;
                var stepText = new StringBuilder();
                var calls = new List<ToolCall>();
                ChatStreamEvent failure = null;

                await foreach (var evt in StreamMessageAsync(
                                   activity, working, definitions.Count == 0 ? null : definitions, cancellationToken)
                               .ConfigureAwait(false))
                {
                    if (evt == null) continue;
                    evt.Step = step;

                    switch (evt.Kind)
                    {
                        case ChatStreamKind.Delta:
                            if (!string.IsNullOrEmpty(evt.Text)) stepText.Append(evt.Text);
                            Emit(evt);
                            break;

                        case ChatStreamKind.Thinking:
                            if (!string.IsNullOrEmpty(evt.Thinking)) thinking.Append(evt.Thinking);
                            Emit(evt);
                            break;

                        case ChatStreamKind.ToolCall:
                            if (evt.ToolCall != null)
                            {
                                calls.Add(evt.ToolCall);
                                Emit(evt);
                            }
                            break;

                        case ChatStreamKind.Usage:
                            turn.Usage = evt.Usage;
                            Emit(evt);
                            break;

                        case ChatStreamKind.Error:
                            failure = evt;
                            Emit(evt);
                            break;
                    }
                }

                answer.Append(stepText);

                if (failure != null)
                {
                    turn.StopReason = "error";
                    break;
                }

                if (calls.Count == 0)
                {
                    turn.StopReason = "done";
                    break;
                }

                working.Add(new ChatMessage
                {
                    Role = MessageRole.Assistant.ToString().ToLowerInvariant(),
                    Content = stepText.ToString(),
                    ToolCalls = calls,
                    Model = Credential?.Model,
                    Name = Credential?.Name,
                    SdkType = Credential?.SdkType
                });
                turn.ToolCalls.AddRange(calls);

                foreach (var call in calls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var invocation = await InvokeToolAsync(call, toolMap, cancellationToken).ConfigureAwait(false);
                    turn.Invocations.Add(invocation);

                    working.Add(new ChatMessage
                    {
                        Role = MessageRole.Tool.ToString().ToLowerInvariant(),
                        Content = invocation.Result,
                        ToolCallId = call.Id,
                        Name = call.Name,
                        Model = Credential?.Model,
                        SdkType = Credential?.SdkType
                    });
                }

                if (step == maxSteps)
                {
                    turn.StopReason = "max-steps";
                }
            }

            turn.Text = answer.ToString();
            turn.Thinking = thinking.ToString();
            return turn;
        }

        private static async Task<ToolInvocation> InvokeToolAsync(
            ToolCall call, Dictionary<string, IAgentTool> toolMap, CancellationToken cancellationToken)
        {
            var invocation = new ToolInvocation
            {
                CallId = call.Id,
                Name = call.Name,
                Arguments = call.Arguments
            };

            var stopwatch = Stopwatch.StartNew();
            try
            {
                if (!toolMap.TryGetValue(call.Name ?? string.Empty, out var tool))
                {
                    throw new AgentToolException($"Unknown tool '{call.Name}'.");
                }

                invocation.Result = await tool.InvokeAsync(call.Arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                invocation.IsError = true;
                invocation.Result = $"Error: {ex.Message}";
                Logger.LogWarning($"Agent tool '{call.Name}' failed: {ex.Message}", "GenAIClient");
            }
            finally
            {
                stopwatch.Stop();
                invocation.ElapsedMs = stopwatch.ElapsedMilliseconds;
            }

            return invocation;
        }

        private void Emit(ChatStreamEvent evt)
        {
            var sink = OnStreamEvent;
            if (sink == null) return;

            try
            {
                sink(evt);
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Stream event handler threw: {ex.Message}", "GenAIClient");
            }
        }

        /// <summary>Maps an exception to a message that is safe to surface to an end user.</summary>
        protected static string Describe(Exception ex)
        {
            if (ex is GenAIClientException) return ex.Message;

            return ex switch
            {
                TaskCanceledException => "The model host did not respond in time.",
                OperationCanceledException => "The request was cancelled.",
                _ => ex.Message
            };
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
            if (!ShowSpinner || Console.IsOutputRedirected)
            {
                return;
            }

            while (!token.IsCancellationRequested)
            {
                Console.Write(".");

                try
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            Console.WriteLine("");
        }

        /// <summary>
        /// Makes the history end with exactly one system prompt (the supplied one, else the existing one)
        /// followed by the user message. Replaces instead of appending, so repeated calls no longer
        /// accumulate system prompts.
        /// </summary>
        private void EnsureHistory(string message, string system)
        {
            if (History == null) return;

            History.ReadSystemUser();

            var systemRole = MessageRole.System.ToString().ToLowerInvariant();
            var userRole = MessageRole.User.ToString().ToLowerInvariant();

            var existing = History.Messages.FirstOrDefault(x => x.Role == systemRole);
            var prompt = string.IsNullOrWhiteSpace(system) ? existing?.Content : system;

            History.Messages.RemoveAll(x => x.Role == systemRole);

            History.Messages.Insert(0, new ChatMessage
            {
                Role = systemRole,
                Content = string.IsNullOrWhiteSpace(prompt)
                    ? "You are a helpful assistant for content writing. Reply with high quality content."
                    : prompt,
                Model = Credential?.Model,
                Name = Credential?.Name,
                SdkType = Credential?.SdkType
            });

            History.Messages.Add(new ChatMessage
            {
                Role = userRole,
                Content = message,
                Model = Credential?.Model,
                Name = Credential?.Name,
                SdkType = Credential?.SdkType
            });
        }

        public virtual Task<string> SendMessageAsync(string activity, string message, string system = "")
            => SendMessageAsync(activity, message, system, CancellationToken.None);

        /// <summary>
        /// Sends one prompt against <see cref="History"/> and appends the reply. Retries transport failures;
        /// throws <see cref="GenAIClientException"/> once the attempts are exhausted so the caller can tell
        /// "the host is down" apart from "the model said nothing".
        /// </summary>
        public virtual async Task<string> SendMessageAsync(string activity, string message, string system, CancellationToken cancellationToken)
        {
            EnsureHistory(message, system);

            const int attempts = 5;
            var stopwatch = Stopwatch.StartNew();
            Exception last = null;

            try
            {
                Logger.LogInformation($"GenAI call started — client: '{Name}', credential: '{InstanceName}', activity: '{activity}'", "GenAIClient");

                for (var i = 1; i <= attempts; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    using var spinnerCts = new CancellationTokenSource();
                    var spinnerTask = ShowSpinner ? DrawSpinner(spinnerCts.Token) : Task.CompletedTask;

                    try
                    {
                        var response = await SendMessageAsync(activity, History.Messages, cancellationToken).ConfigureAwait(false);

                        OnWrite?.Invoke($"[Attempt {i}] Response received from '{Name}'");

                        if (string.IsNullOrEmpty(response))
                        {
                            Logger.LogWarning($"GenAI attempt {i}/{attempts} returned an empty response from '{Name}'. Retrying.", "GenAIClient");
                            continue;
                        }

                        History.Messages.Add(new ChatMessage
                        {
                            Role = MessageRole.Assistant.ToString().ToLowerInvariant(),
                            Content = response,
                            Model = Credential?.Model,
                            Name = Credential?.Name,
                            SdkType = Credential?.SdkType
                        });
                        History.Save();
                        return response;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        Logger.LogWarning($"GenAI attempt {i}/{attempts} failed for '{Name}': {ex.Message}", "GenAIClient");
                    }
                    finally
                    {
                        spinnerCts.Cancel();
                        await spinnerTask.ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                stopwatch.Stop();
                Logger.LogInformation($"GenAI call finished — client: '{Name}', activity: '{activity}', elapsed: {stopwatch.Elapsed}", "GenAIClient");
                OnWrite?.Invoke($"GenAI call '{Name}' finished. Elapsed: {stopwatch.Elapsed}");
            }

            throw new GenAIClientException(
                $"'{Name}' failed after {attempts} attempts: {last?.Message ?? "the model returned no content"}",
                0,
                last);
        }
    }
}
