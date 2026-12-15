using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.LocalModels;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

if (args is [AcpStdioBridge.Argument])
{
    return await AcpStdioBridge.RunAsync();
}

// The background process that holds the sealed secrets' key while a person has them unlocked.
if (args is [SecretBroker.Argument])
{
    return await SecretBroker.RunAsync();
}

// The model runtime of the built-in "local" AI tool ships with the CLI; nothing is loaded until an agent uses it.
AgentService.LocalEngineFactory = FoundryLocalEngine.FromSettings;

return CommandsRouter.Route(ScheduledCommandService.GetCommandArguments(args));
