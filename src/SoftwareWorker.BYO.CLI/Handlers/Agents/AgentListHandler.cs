using SoftwareWorker.BYO.CLI.Service.Agents;
using SoftwareWorker.BYO.SDK;
using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.CLI.Handlers.Agents;

[TrunkCommand("agents", "Run CLI agents using ACP with BYO MCP servers and skills")]
[BranchCommand("list", "List agents whose ACP launcher is installed on PATH, followed by the other supported targets")]
internal sealed class AgentListHandler : BaseCommandHandler
{
    public override Task ExecuteAsync()
    {
        var table = new Table().Border(TableBorder.Rounded)
            .AddColumn("Status").AddColumn("ID").AddColumn("AI tool").AddColumn("ACP launcher").AddColumn("Found at");
        foreach (var listing in AgentCatalog.GetListings())
        {
            var target = listing.Target;
            var launcher = target.Command == null ? "Requires --command (ACP adapter)"
                : string.Join(' ', new[] { target.Command }.Concat(target.Arguments));
            table.AddRow(
                listing.IsInstalled ? "[green]Installed[/]" : "[grey]Supported[/]",
                Markup.Escape(target.Id),
                Markup.Escape(target.DisplayName),
                Markup.Escape(launcher),
                Markup.Escape(listing.InstalledPath ?? "-"));
        }
        UserInterfaceService.ShowTable(table);
        UserInterfaceService.ShowGrey("Installed means the built-in ACP launcher was found on PATH; sign-in and ACP compatibility are not verified. Supported targets are not installed or have no built-in launcher (use --command). Not every skill target provides an ACP agent.");
        return Task.CompletedTask;
    }
}
