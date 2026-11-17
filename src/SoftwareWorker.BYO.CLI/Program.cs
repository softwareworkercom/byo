using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.CLI.Service.Agents;

if (args is [AcpStdioBridge.Argument])
{
    return await AcpStdioBridge.RunAsync();
}

return CommandsRouter.Route(ScheduledCommandService.GetCommandArguments(args));