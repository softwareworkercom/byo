using SoftwareWorker.BYO.CLI.Engine;
using SoftwareWorker.BYO.CLI.LocalModels;
using SoftwareWorker.BYO.CLI.Service;
using SoftwareWorker.BYO.SDK.Acp;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using System.Text;

if (args is [AcpStdioBridge.Argument])
{
    return await AcpStdioBridge.RunAsync();
}

// The background process that holds the sealed secrets' key while a person has them unlocked.
if (args is [SecretBroker.Argument])
{
    return await SecretBroker.RunAsync();
}

// A command the local agent runs for its model is read as UTF-8 (LocalByoTool), whatever the console's code page. Only
// the writers change, not the console, and the request goes no further than this process.
if (Environment.GetEnvironmentVariable(LocalByoTool.OutputEncodingVariable) is { } outputEncoding)
{
    Environment.SetEnvironmentVariable(LocalByoTool.OutputEncodingVariable, null);
    if (outputEncoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (Console.IsOutputRedirected)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        }

        if (Console.IsErrorRedirected)
        {
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }
    }
}

// The model runtime of the built-in "local" AI tool ships with the CLI; nothing is loaded until an agent uses it.
AgentService.LocalEngineFactory = FoundryLocalEngine.FromSettings;

return CommandsRouter.Route(ScheduledCommandService.GetCommandArguments(args));
