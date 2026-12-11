using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents
{
    /// <summary>
    /// <c>byo agents model download</c>: downloads a model for the built-in <c>local</c> AI tool, which runs only
    /// models that are already on the machine. Downloads are explicit because models are gigabytes in size.
    /// </summary>
    [Command("agents", "AI agent management (run agents with 'byo run agent')")]
    [Command("model", "Models that AI tools offer agents", Level = 2)]
    [Command("download", "Download a model for the built-in local AI tool", Level = 3)]
    [Parameter("model", "Model ID to download, from 'agents model list --tool local'", false, null)]
    internal sealed class AgentModelDownloadHandler : BaseCommandHandler
    {
        public string? Model { get; set; }

        public override async Task ExecuteAsync()
        {
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;
            try
            {
                var model = Model;
                if (string.IsNullOrWhiteSpace(model))
                {
                    if (!UserInterfaceService.IsInteractive)
                    {
                        throw new ArgumentException($"Supply --model with a model ID from 'byo agents model list --tool {LocalAgent.ToolId}'.");
                    }

                    var available = (await AgentService.ListLocalModelsAsync(cancellation.Token)).Where(item => !item.IsDownloaded).ToArray();
                    if (available.Length == 0)
                    {
                        UserInterfaceService.ShowWarning("Every local model is already downloaded.");
                        return;
                    }

                    model = UserInterfaceService.SelectSingleItem("Model to download", available, item => Markup.Escape($"{item.Id} ({item.Description})")).Id;
                }

                var name = model.Trim();
                if (UserInterfaceService.IsInteractive)
                {
                    await UserInterfaceService.ExecuteWithProgressAsync(async context =>
                    {
                        var task = context.AddTask(Markup.Escape($"Downloading {name}"), maxValue: 100);
                        await AgentService.DownloadLocalModelAsync(name, percent => task.Value = Math.Clamp(percent, 0, 100), cancellation.Token);
                        task.Value = 100;
                    });
                }
                else
                {
                    // Scripts get a line every ten percent instead of a progress bar.
                    var reported = -10f;
                    await AgentService.DownloadLocalModelAsync(name, percent =>
                    {
                        if (percent - reported >= 10)
                        {
                            reported = percent;
                            UserInterfaceService.ShowGrey($"Downloading {name}: {percent:0}%");
                        }
                    }, cancellation.Token);
                }

                UserInterfaceService.ShowGreen($"Model '{name}' is downloaded.");
                UserInterfaceService.ShowGrey($"Use it with 'byo agents set --tool {LocalAgent.ToolId} --model {name}', or the 'System:Agents:<agent>:Model' setting.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException("The download was cancelled. Run the command again to continue it.");
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }
    }
}
