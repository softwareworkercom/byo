using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// The model runtime behind BYO's built-in local agent: it lists and downloads models and runs them inside the
    /// BYO process. The BYO CLI supplies the implementation, so the SDK package carries no model runtime of its own.
    /// Failures a user can act on are thrown as <see cref="InvalidOperationException"/> with a message to show as is.
    /// </summary>
    internal interface ILocalModelEngine : IAsyncDisposable
    {
        /// <summary>The models that can run agents: chat models that support tools, downloaded ones first.</summary>
        Task<IReadOnlyList<LocalModel>> ListModelsAsync(CancellationToken cancellationToken);

        /// <summary>Downloads a model, reporting progress as a percentage from 0 to 100. A downloaded model is left alone.</summary>
        /// <exception cref="ArgumentException">No model has that ID.</exception>
        Task DownloadAsync(string model, Action<float> reportProgress, CancellationToken cancellationToken);

        /// <summary>Loads a downloaded model into memory and opens a conversation with it.</summary>
        /// <param name="systemPrompt">Instructions the model keeps for the whole conversation.</param>
        /// <param name="tools">The tools the model can ask for.</param>
        Task<ILocalChat> StartChatAsync(string model, string systemPrompt, IReadOnlyList<LocalToolDefinition> tools, CancellationToken cancellationToken);
    }

    /// <summary>One conversation with a loaded model. The engine keeps its history; disposing it frees the model.</summary>
    internal interface ILocalChat : IAsyncDisposable
    {
        /// <summary>
        /// Sends the next input, either a user message or the results of the tool calls the model just made, and
        /// streams the model's reply. The stream ends with a <see cref="LocalChatUpdate.Finished"/>.
        /// </summary>
        IAsyncEnumerable<LocalChatUpdate> SendAsync(string? userMessage, IReadOnlyList<LocalToolResult> toolResults, CancellationToken cancellationToken);
    }

    /// <summary>A model the engine offers.</summary>
    /// <param name="Id">The name a runtime's model setting uses.</param>
    /// <param name="Description">What to show beside the name, such as its size.</param>
    /// <param name="IsDownloaded">Whether the model is on this machine and so can run.</param>
    /// <param name="ContextLength">The model's context window in tokens, when the engine knows it.</param>
    /// <param name="DownloadedAt">When the model was downloaded, to prefer the latest one as the default.</param>
    internal sealed record LocalModel(string Id, string? Description, bool IsDownloaded, long? ContextLength = null, DateTime? DownloadedAt = null);

    /// <summary>A tool as the model sees it: a function name, what it does, and the JSON Schema of its arguments.</summary>
    internal sealed record LocalToolDefinition(string Name, string Description, JsonNode Schema);

    /// <summary>What a tool call returned, addressed to the call that asked for it.</summary>
    internal sealed record LocalToolResult(string CallId, string Text);

    /// <summary>Why the model stopped replying.</summary>
    internal enum LocalFinishReason
    {
        /// <summary>The model finished what it had to say.</summary>
        Stop,

        /// <summary>The model asked for tools and waits for their results.</summary>
        ToolCalls,

        /// <summary>The reply reached the output limit before the model finished.</summary>
        Length
    }

    /// <summary>One piece of a model's streamed reply.</summary>
    internal abstract record LocalChatUpdate
    {
        /// <summary>Part of the answer.</summary>
        public sealed record Text(string Value) : LocalChatUpdate;

        /// <summary>Part of the model's reasoning, which is not part of the answer.</summary>
        public sealed record Reasoning(string Value) : LocalChatUpdate;

        /// <summary>A request to call a tool, with its arguments as a JSON object.</summary>
        public sealed record ToolCall(string CallId, string Name, string Arguments) : LocalChatUpdate;

        /// <summary>The end of the reply, with the tokens it took when the engine counts them.</summary>
        public sealed record Finished(LocalFinishReason Reason, LocalTokenUsage? Usage = null) : LocalChatUpdate;
    }

    /// <summary>The tokens one reply took: the whole request the model read, and what it wrote, reasoning included.</summary>
    internal sealed record LocalTokenUsage(long InputTokens, long OutputTokens);
}
