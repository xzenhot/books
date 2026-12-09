using System.Runtime.CompilerServices;
using System.Threading.Channels;

using XZen.AI.Workflows.genai;
using XZen.AI.Workflows.genai.agent;
using XZen.AI.Workflows.genai.models;

namespace WriterWorker.Assistant;

/// <summary>
/// <see cref="IChatProvider"/> on top of an <see cref="GenAIClient"/>. All wire-format work (NDJSON vs SSE,
/// tool-call accumulation, retry, error mapping) stays inside <c>XZen.AI.Client</c>; this class only adapts
/// the pane's request shape and turns the agent callback into a stream the UI can await.
/// </summary>
public sealed class GenAIChatProvider : IChatProvider
{
    private readonly GenAIClient _client;
    private readonly string _defaultModel;

    public GenAIChatProvider(
        GenAIClient client,
        string id,
        string displayName,
        string endpoint,
        string defaultModel,
        IReadOnlyList<IAgentTool>? tools = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Id = id;
        DisplayName = displayName;
        Endpoint = endpoint;
        _defaultModel = defaultModel ?? string.Empty;
        Tools = tools ?? [];
        _client.ShowSpinner = false;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string Endpoint { get; }

    public bool SupportsTools => _client.SupportsTools;

    public IReadOnlyList<IAgentTool> Tools { get; private set; }

    public void ReplaceTools(IReadOnlyList<IAgentTool> tools) => Tools = tools ?? [];

    public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var models = await _client.ListModelsAsync().ConfigureAwait(false);
            return models ?? [];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Wrap(ex);
        }
    }

    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var messages = BuildMessages(request);
        _client.Inject("model", ResolveModel(request));

        await foreach (var evt in _client
                           .StreamMessageAsync("assistant-pane", messages, null, cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    public async IAsyncEnumerable<ChatStreamEvent> StreamAgentAsync(
        ChatRequest request,
        int maxSteps,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var messages = BuildMessages(request);
        var model = ResolveModel(request);
        _client.Inject("model", model);

        // RunAgentAsync reports progress through OnStreamEvent; the channel turns that push model into the
        // pull model the view model consumes.
        var channel = Channel.CreateUnbounded<ChatStreamEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        var toolsUnsupported = false;

        _client.OnStreamEvent = evt =>
        {
            if (evt is null) return;

            if (evt.Kind == ChatStreamKind.Error && IsToolUnsupported(evt.Error))
            {
                // Swallowed here: the turn is retried below without tools, and the pane only sees the notice.
                toolsUnsupported = true;
                return;
            }

            channel.Writer.TryWrite(evt);
        };

        var steps = maxSteps <= 0 ? 1 : maxSteps;

        var runner = Task.Run(
            () => RunAgentPumpAsync(channel.Writer, messages, model, steps, () => toolsUnsupported, cancellationToken),
            CancellationToken.None);

        try
        {
            await foreach (var evt in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            // Never leave a background turn running against a provider that is about to be disposed.
            await runner.ConfigureAwait(false);
        }
    }

    private async Task RunAgentPumpAsync(
        ChannelWriter<ChatStreamEvent> writer,
        List<ChatMessage> messages,
        string model,
        int steps,
        Func<bool> toolsUnsupported,
        CancellationToken cancellationToken)
    {
        try
        {
            var turn = await _client
                .RunAgentAsync("assistant-pane", messages, Tools, steps, cancellationToken)
                .ConfigureAwait(false);

            if (turn.StopReason != "error")
            {
                writer.TryWrite(ChatStreamEvent.Done(turn.Steps, turn.Usage));
                return;
            }

            if (!toolsUnsupported())
            {
                return;
            }

            // The model has no tool support: answer the same prompt without tools rather than failing the turn.
            writer.TryWrite(ChatStreamEvent.FromError($"{model} cannot call tools, so it answered without them."));

            await foreach (var evt in _client
                               .StreamMessageAsync("assistant-pane", messages, null, cancellationToken)
                               .ConfigureAwait(false))
            {
                writer.TryWrite(evt);
            }
        }
        catch (OperationCanceledException)
        {
            // The user pressed Stop; the transcript keeps whatever already arrived.
        }
        catch (Exception ex)
        {
            writer.TryWrite(ChatStreamEvent.FromError(Wrap(ex).Message));
        }
        finally
        {
            _client.OnStreamEvent = null;
            writer.TryComplete();
        }
    }

    private static bool IsToolUnsupported(string error)
        => !string.IsNullOrEmpty(error)
           && error.Contains("support tool", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _client.OnStreamEvent = null;
        _client.ResetTransport();
    }

    private string ResolveModel(ChatRequest request)
        => string.IsNullOrWhiteSpace(request.Model) ? _defaultModel : request.Model;

    private static List<ChatMessage> BuildMessages(ChatRequest request)
    {
        var messages = new List<ChatMessage>(request.Messages.Count + 1);

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new ChatMessage { Role = "system", Content = request.SystemPrompt });
        }

        foreach (var message in request.Messages)
        {
            if (message is not null)
            {
                messages.Add(message);
            }
        }

        return messages;
    }

    private ChatProviderException Wrap(Exception ex)
    {
        if (ex is ChatProviderException known)
        {
            return known;
        }

        // GenAIClientException messages are already written for the user (host unreachable, bad model, …).
        var message = ex is GenAIClientException || ex is InvalidOperationException || ex is NotSupportedException
            ? ex.Message
            : $"{DisplayName} request failed: {ex.Message}";

        return new ChatProviderException(message, ex);
    }
}
