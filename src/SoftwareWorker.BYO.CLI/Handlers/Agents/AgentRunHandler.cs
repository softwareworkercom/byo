using SoftwareWorker.BYO.CLI.Service.Agents;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;
using System.Globalization;
using System.Text.Json;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents;

[TrunkCommand("agents", "Run CLI agents using ACP with BYO MCP servers and skills")]
[BranchCommand("run", "Run one prompt against an installed ACP agent")]
[Parameter("agent", "AI tool ID from 'agents list' (same IDs as skills targets)", true, null)]
[Parameter("prompt", "Prompt text (supply exactly one of --prompt or --file)", false, null)]
[Parameter("file", "UTF-8 file containing the prompt", false, null)]
[Parameter("directory", "Existing working directory (defaults to the current directory)", false, null)]
[Parameter("command", "Installed ACP executable or adapter override (never a shell command string)", false, null)]
[Parameter("args", "ACP launcher arguments as a JSON string array; replaces default arguments", false, null)]
[Parameter("auth", "Advertised ACP authentication method ID; otherwise use the CLI's existing login", false, null)]
[Parameter("permissions", "Permission policy (defaults to prompt interactively, deny in scripts); allow explicitly approves operations", false, "prompt|deny|allow")]
[Parameter("timeout", "Maximum run time in seconds (positive integer; defaults to 300)", false, null)]
internal sealed class AgentRunHandler : BaseCommandHandler
{
    public string? Agent { get; set; }
    public string? Prompt { get; set; }
    public string? File { get; set; }
    public string? Directory { get; set; }
    public string? Command { get; set; }
    public string? Args { get; set; }
    public string? Auth { get; set; }
    public string? Permissions { get; set; }
    public string? Timeout { get; set; }

    public override async Task ExecuteAsync()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Agent);
        if ((Prompt == null) == (File == null))
        {
            throw new ArgumentException("Supply exactly one of --prompt or --file.");
        }
        var prompt = Prompt ?? await System.IO.File.ReadAllTextAsync(File!);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var arguments = Args == null ? null : JsonSerializer.Deserialize<string[]>(Args)
            ?? throw new ArgumentException("--args must be a JSON string array.");
        if (arguments?.Any(argument => argument == null) == true)
        {
            throw new ArgumentException("--args cannot contain null values.");
        }
        var target = AgentCatalog.Resolve(Agent, Command, arguments);
        var permissions = (Permissions ?? (UserInterfaceService.IsInteractive ? "prompt" : "deny")).ToLowerInvariant();
        if (permissions is not ("prompt" or "deny" or "allow"))
        {
            throw new ArgumentException("--permissions must be prompt, deny, or allow.");
        }
        if (permissions == "prompt" && !UserInterfaceService.IsInteractive)
        {
            throw new ArgumentException("--permissions prompt requires an interactive terminal. Use deny or explicitly opt in with allow.");
        }
        var seconds = 300;
        if (Timeout != null && (!int.TryParse(Timeout, NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
            || seconds <= 0 || seconds > 4_294_967))
        {
            throw new ArgumentException("--timeout must be a positive integer number of seconds, at most 4294967.");
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            await AgentService.RunAsync(target, prompt, Directory ?? Environment.CurrentDirectory, Auth,
                text => AnsiConsole.Write(new Text(text)), UserInterfaceService.ShowGrey,
                (request, token) => SelectPermissionAsync(request, permissions, token), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException("ACP run cancelled or timed out. The agent connection has been closed.");
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    internal static Task<string?> SelectPermissionAsync(JsonElement request, string policy, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var allow = policy == "allow";
        var toolCall = request.GetProperty("toolCall");
        UserInterfaceService.ShowGrey($"ACP permission request: {toolCall.GetRawText()}");
        if (policy == "prompt")
        {
            allow = UserInterfaceService.Confirm("Allow this operation once?", defaultValue: false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var kind = allow ? "allow_once" : "reject_once";
        var option = request.GetProperty("options").EnumerateArray()
            .FirstOrDefault(option => option.GetProperty("kind").GetString() == kind);
        if (!allow || option.ValueKind == JsonValueKind.Undefined)
        {
            UserInterfaceService.ShowWarning("ACP operation denied (or no compatible one-time permission option was offered).");
        }
        return Task.FromResult(option.ValueKind == JsonValueKind.Undefined ? null : option.GetProperty("optionId").GetString());
    }
}
