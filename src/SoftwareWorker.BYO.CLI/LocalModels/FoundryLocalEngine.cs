using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Services;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.CLI.LocalModels
{
    /// <summary>
    /// The model engine of the built-in <c>local</c> AI tool: Microsoft's Foundry Local runtime, loaded into the BYO
    /// process. It downloads models from the Foundry model catalog into BYO's own folder and runs them on the
    /// processor or, when the <c>System:Local:Acceleration</c> setting says so, on the GPU. There is no server and
    /// nothing else to install, and only the catalog and model downloads use the network.
    /// </summary>
    internal sealed partial class FoundryLocalEngine : ILocalModelEngine
    {
        /// <summary>The execution provider that runs models on any vendor's GPU.</summary>
        private const string GpuProvider = "WebGpuExecutionProvider";

        // The runtime is one per process, so the interactive shell starts it once and every run after that reuses it.
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static bool _gpuRegistered;

        private readonly string _modelDirectory;
        private readonly bool _useGpu;
        private readonly List<Chat> _chats = [];

        internal FoundryLocalEngine(string modelDirectory, bool useGpu)
        {
            _modelDirectory = modelDirectory;
            _useGpu = useGpu;
        }

        /// <summary>Creates the engine from the <c>System:Local:</c> settings. Blank values count as unset.</summary>
        /// <exception cref="ArgumentException">A setting holds a value that cannot be used; the message names its key.</exception>
        public static FoundryLocalEngine FromSettings()
        {
            var acceleration = Read(SystemConstants.SYSTEM_LocalAcceleration)?.ToLowerInvariant() ?? "cpu";
            if (acceleration is not ("cpu" or "gpu"))
            {
                throw new ArgumentException($"Setting '{SystemConstants.SYSTEM_LocalAcceleration}' must be cpu or gpu.");
            }

            var modelDirectory = Read(SystemConstants.SYSTEM_LocalModelDirectory) is { } directory
                ? Path.GetFullPath(directory)
                : Path.Combine(SystemConstants.STORAGE_LOCAL_DIRECTORY, "models");
            return new FoundryLocalEngine(modelDirectory, acceleration == "gpu");
        }

        public async Task<IReadOnlyList<LocalModel>> ListModelsAsync(CancellationToken cancellationToken)
        {
            var manager = await GetManagerAsync(cancellationToken);
            List<IModel> models;
            try
            {
                var catalog = await manager.GetCatalogAsync(cancellationToken);
                try
                {
                    models = await catalog.ListModelsAsync(cancellationToken);
                }
                catch (FoundryLocalException)
                {
                    // The catalog cannot be reached, as when offline. What is on this machine can still run.
                    models = await catalog.GetCachedModelsAsync(cancellationToken);
                }
            }
            catch (FoundryLocalException exception)
            {
                throw Translate(exception, "The local model catalog could not be read");
            }

            var result = new List<LocalModel>();
            foreach (var model in models)
            {
                // Agents need tools to read files and use MCP servers, so chat models without them are left out.
                if (Pick(model) is not { Info.SupportsToolCalling: true } variant)
                {
                    continue;
                }

                var downloaded = await variant.IsCachedAsync(cancellationToken);
                DateTime? downloadedAt = null;
                if (downloaded)
                {
                    try
                    {
                        downloadedAt = Directory.GetCreationTimeUtc(await variant.GetPathAsync(cancellationToken));
                    }
                    catch (Exception exception) when (exception is FoundryLocalException or IOException or UnauthorizedAccessException)
                    {
                        // Only the order of the list depends on it.
                    }
                }

                result.Add(new LocalModel(model.Alias, Describe(variant, downloaded), downloaded, variant.Info.ContextLength, downloadedAt));
            }

            return result
                .OrderByDescending(model => model.IsDownloaded)
                .ThenByDescending(model => model.DownloadedAt)
                .ThenBy(model => model.Id, StringComparer.Ordinal)
                .ToArray();
        }

        public async Task DownloadAsync(string model, Action<float> reportProgress, CancellationToken cancellationToken)
        {
            var variant = await FindAsync(model, cancellationToken);
            try
            {
                await variant.DownloadAsync(reportProgress, cancellationToken);
            }
            catch (FoundryLocalException exception)
            {
                throw Translate(exception, $"Model '{model}' could not be downloaded");
            }
        }

        public async Task<ILocalChat> StartChatAsync(string model, string systemPrompt, IReadOnlyList<LocalToolDefinition> tools,
            CancellationToken cancellationToken)
        {
            var variant = await FindAsync(model, cancellationToken);
            try
            {
                if (!await variant.IsCachedAsync(cancellationToken))
                {
                    throw new InvalidOperationException($"Model '{model}' is not downloaded. Download it with 'byo agents model download --model {model}'.");
                }

                await variant.LoadAsync(cancellationToken);
                var session = new ChatSession(variant);
                try
                {
                    // Each request sets its own output limit: all the room its context window leaves (Chat.SendAsync).
                    session.SetStreaming(true);
                    foreach (var tool in tools)
                    {
                        session.AddToolDefinition(tool.Name, tool.Description, tool.Schema.ToJsonString());
                    }

                    var chat = new Chat(this, variant, session, model, systemPrompt);
                    lock (_chats)
                    {
                        _chats.Add(chat);
                    }

                    return chat;
                }
                catch
                {
                    session.Dispose();
                    throw;
                }
            }
            catch (FoundryLocalException exception)
            {
                throw Translate(exception, $"Model '{model}' could not be loaded");
            }
        }

        public async ValueTask DisposeAsync()
        {
            Chat[] open;
            lock (_chats)
            {
                open = _chats.ToArray();
            }

            foreach (var chat in open)
            {
                await chat.DisposeAsync();
            }
        }

        /// <summary>
        /// Starts the runtime the first time it is needed in this process, and sets up the GPU provider when asked to.
        /// </summary>
        private async Task<FoundryLocalManager> GetManagerAsync(CancellationToken cancellationToken)
        {
            await Gate.WaitAsync(cancellationToken);
            try
            {
                if (!FoundryLocalManager.IsInitialized)
                {
                    Directory.CreateDirectory(_modelDirectory);
                    await FoundryLocalManager.CreateAsync(new Configuration
                    {
                        AppName = "byo",
                        AppDataDir = SystemConstants.STORAGE_LOCAL_DIRECTORY,
                        ModelCacheDir = _modelDirectory,
                        LogsDir = Path.Combine(SystemConstants.STORAGE_LOCAL_DIRECTORY, "logs"),
                        LogLevel = Microsoft.AI.Foundry.Local.LogLevel.Error,
                        DisableNonessentialTelemetry = true
                    }, NullLogger.Instance, cancellationToken);
                    AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                    {
                        try
                        {
                            FoundryLocalManager.Instance.Dispose();
                        }
                        catch (Exception)
                        {
                            // The process is ending; the runtime's own teardown has nothing left to protect.
                        }
                    };
                }

                var manager = FoundryLocalManager.Instance;
                if (_useGpu && !_gpuRegistered)
                {
                    if (manager.DiscoverEps().All(provider => provider.Name != GpuProvider))
                    {
                        throw new InvalidOperationException($"Setting '{SystemConstants.SYSTEM_LocalAcceleration}' is gpu, but the local model runtime finds no GPU it can use on this machine. Set it to cpu.");
                    }

                    // Downloaded once, about 30 MB, and registered again in each process.
                    var result = await manager.DownloadAndRegisterEpsAsync([GpuProvider], cancellationToken);
                    if (!result.Success)
                    {
                        throw new InvalidOperationException($"The GPU runtime could not be set up: {result.Status}. Set '{SystemConstants.SYSTEM_LocalAcceleration}' to cpu to run models on the processor.");
                    }

                    _gpuRegistered = true;
                }

                return manager;
            }
            catch (Exception exception) when (exception is DllNotFoundException or TypeInitializationException or BadImageFormatException
                or PlatformNotSupportedException or EntryPointNotFoundException)
            {
                throw new InvalidOperationException($"Local models are not available on this platform ({RuntimeInformation.RuntimeIdentifier}). The model runtime supports Windows and Linux on x64 and ARM64, and macOS on Apple silicon.", exception);
            }
            catch (FoundryLocalException exception)
            {
                throw Translate(exception, "The local model runtime could not start");
            }
            finally
            {
                Gate.Release();
            }
        }

        /// <summary>The variant of a catalog model for the hardware in use.</summary>
        /// <exception cref="ArgumentException">The catalog has no such model, or none that supports tools.</exception>
        private async Task<IModel> FindAsync(string model, CancellationToken cancellationToken)
        {
            var manager = await GetManagerAsync(cancellationToken);
            try
            {
                var catalog = await manager.GetCatalogAsync(cancellationToken);
                if (await catalog.GetModelAsync(model, cancellationToken) is { } found && Pick(found) is { Info.SupportsToolCalling: true } variant)
                {
                    found.SelectVariant(variant);
                    return variant;
                }
            }
            catch (FoundryLocalException exception)
            {
                throw Translate(exception, "The local model catalog could not be read");
            }

            throw new ArgumentException($"There is no local model '{model}' that supports tools. 'byo agents model list --harness {LocalAgent.ToolId}' lists the models.");
        }

        /// <summary>The GPU build of a model when the GPU is in use and the model has one, else its processor build.</summary>
        private IModel? Pick(IModel model)
        {
            var variants = model.Variants.Count > 0 ? model.Variants : [model];
            return (_useGpu ? variants.FirstOrDefault(variant => variant.Info.Runtime?.DeviceType == DeviceType.GPU) : null)
                ?? variants.FirstOrDefault(variant => variant.Info.Runtime?.DeviceType == DeviceType.CPU);
        }

        private static string Describe(IModel variant, bool downloaded)
        {
            var info = variant.Info;
            var parts = new List<string> { downloaded ? "downloaded" : "not downloaded" };
            if (info.FileSizeMb is > 0 and var megabytes)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{megabytes / 1024d:0.0} GB"));
            }

            parts.Add(info.Runtime?.DeviceType == DeviceType.GPU ? "GPU" : "CPU");
            if (info.ContextLength is > 0 and var contextLength)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{contextLength / 1024}K context"));
            }

            return string.Join(", ", parts);
        }

        private async ValueTask ReleaseAsync(Chat chat, IModel variant)
        {
            bool lastUser;
            lock (_chats)
            {
                _chats.Remove(chat);
                lastUser = _chats.All(other => other.VariantId != variant.Id);
            }

            if (lastUser)
            {
                try
                {
                    // Returns the model's memory; in the interactive shell the process lives on after the run.
                    await variant.UnloadAsync();
                }
                catch (FoundryLocalException)
                {
                    // Still in use elsewhere in this process, or already unloaded.
                }
            }
        }

        /// <summary>
        /// The runtime's reason without the source location it starts with, as an error BYO shows as is. The reason is
        /// the innermost runtime error: the outer ones only say that a request failed.
        /// </summary>
        private static InvalidOperationException Translate(FoundryLocalException exception, string what)
        {
            var reason = exception;
            while (reason.InnerException is FoundryLocalException inner)
            {
                reason = inner;
            }

            return new($"{what}: {SourceLocation().Replace(reason.Message, string.Empty).Trim()}", exception);
        }

        [GeneratedRegex(@"^\S+\.(cc|cpp|h):\d+\s+\S+\s+")]
        private static partial Regex SourceLocation();

        private static string? Read(string key) =>
            SettingsService.Get(key, showErrorIfNotFound: false) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        /// <summary>One conversation with a loaded model. The runtime's session keeps the history.</summary>
        private sealed class Chat(FoundryLocalEngine engine, IModel variant, ChatSession session, string model, string systemPrompt) : ILocalChat
        {
            private bool _started;
            private bool _disposed;

            public string VariantId => variant.Id;

            public async IAsyncEnumerable<LocalChatUpdate> SendAsync(string? userMessage, IReadOnlyList<LocalToolResult> toolResults,
                [EnumeratorCancellation] CancellationToken cancellationToken)
            {
                using var request = new Request();
                if (!_started)
                {
                    request.AddItem(MessageItem.System(systemPrompt));
                    _started = true;
                }

                if (userMessage != null)
                {
                    request.AddItem(MessageItem.User(userMessage));
                }

                foreach (var result in toolResults)
                {
                    request.AddItem(new ToolResultItem(result.CallId, result.Text));
                }

                // No limit on the reply's tokens: it may use all of the context window that the conversation leaves.
                // Left unset, the runtime stops a reply at the model's catalog default, such as 2048 tokens, and it
                // refuses a limit larger than what is left, so the request is measured first.
                RequestPreflightResult budget;
                try
                {
                    budget = await session.PreflightRequestAsync(request, cancellationToken);
                }
                catch (FoundryLocalException exception)
                {
                    throw Translate(exception, $"Model '{model}' could not answer");
                }

                var room = budget.ContextLimitTokens - budget.PromptTokens;
                if (room <= 0)
                {
                    throw new InvalidOperationException($"The conversation has outgrown the context window of model '{model}': it is {budget.PromptTokens:N0} tokens, and the window holds {budget.ContextLimitTokens:N0}.");
                }

                request.SetOptions(new RequestOptions { Search = new SearchOptions { MaxOutputTokens = (int)Math.Min(room, int.MaxValue) } });
                await using var stream = session.ProcessStreamingRequestAsync(request, cancellationToken);
                await using var items = stream.GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    Item item;
                    try
                    {
                        if (!await items.MoveNextAsync())
                        {
                            break;
                        }

                        item = items.Current;
                    }
                    catch (FoundryLocalException exception)
                    {
                        throw Translate(exception, $"Model '{model}' could not answer");
                    }

                    using (item)
                    {
                        LocalChatUpdate? update = item switch
                        {
                            TextItem { Type: TextItemType.Default } text => new LocalChatUpdate.Text(text.Text),
                            TextItem { Type: TextItemType.Reasoning } text => new LocalChatUpdate.Reasoning(text.Text),
                            ToolCallItem call => new LocalChatUpdate.ToolCall(call.CallId, call.Name, call.Arguments),
                            _ => null
                        };
                        if (update != null)
                        {
                            yield return update;
                        }
                    }
                }

                FinishReason reason;
                LocalTokenUsage? usage;
                try
                {
                    using var response = await stream.FinalResponse;
                    reason = response.FinishReason;
                    usage = ReadUsage(response);
                }
                catch (FoundryLocalException exception)
                {
                    throw Translate(exception, $"Model '{model}' could not answer");
                }

                yield return new LocalChatUpdate.Finished(reason switch
                {
                    FinishReason.ToolCalls => LocalFinishReason.ToolCalls,
                    FinishReason.Length => LocalFinishReason.Length,
                    FinishReason.Error => throw new InvalidOperationException($"Model '{model}' stopped with an error. The log in '{Path.Combine(SystemConstants.STORAGE_LOCAL_DIRECTORY, "logs")}' has the reason."),
                    _ => LocalFinishReason.Stop
                }, usage);
            }

            /// <summary>The tokens the reply took, or null when the runtime did not count them.</summary>
            private static LocalTokenUsage? ReadUsage(Response response)
            {
                try
                {
                    return response.GetUsage() is { } usage && (usage.PromptTokens > 0 || usage.CompletionTokens > 0)
                        ? new LocalTokenUsage(usage.PromptTokens, usage.CompletionTokens)
                        : null;
                }
                catch (FoundryLocalException)
                {
                    // Only the run's meter depends on it.
                    return null;
                }
            }

            public async ValueTask DisposeAsync()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                session.Dispose();
                await engine.ReleaseAsync(this, variant);
            }
        }
    }
}
