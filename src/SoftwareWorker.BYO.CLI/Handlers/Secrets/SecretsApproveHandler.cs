using SoftwareWorker.BYO.SDK.Abstractions.Attributes;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.SDK.Handlers.Secrets
{
    /// <summary>
    /// <c>byo secrets approve</c>: a person approves the texts that may receive secrets: saved commands, workflow steps,
    /// settings and MCP server definitions. With no option it finds every one that uses a secret and is not approved
    /// yet, which is also how to approve everything once after upgrading. An approval is for the exact text.
    /// </summary>
    [Command("secrets", "Encrypted secrets operations")]
    [Command("approve", "Approve the commands, workflows, settings and MCP servers that use secrets", Level = 2)]
    [Parameter("command", "Name of one saved command to approve", false, null)]
    [Parameter("workflow", "Name of one workflow to approve", false, null)]
    [Parameter("bookmark", "Bookmark of the command or workflow, when the name is used in several", false, null)]
    [Parameter("setting", "Key of one setting to approve", false, null)]
    [Parameter("mcp", "Name of one MCP server to approve", false, null)]
    [Parameter("text", "One exact text to approve, for a command a plugin builds itself", false, null)]
    internal sealed class SecretsApproveHandler : BaseCommandHandler
    {
        public string? Command { get; set; }
        public string? Workflow { get; set; }
        public string? Bookmark { get; set; }
        public string? Setting { get; set; }
        public string? Mcp { get; set; }
        public string? Text { get; set; }

        public override async Task ExecuteAsync()
        {
            await Task.CompletedTask;

            var everything = Command == null && Workflow == null && Setting == null && Mcp == null && Text == null;
            var found = everything ? FindEverything() : FindChosen();
            if (found == null)
            {
                ExitCode = 1;
                return;
            }

            // The same text can be reached twice, for example a command that a workflow also runs.
            var pending = found
                .Where(item => item.Secrets.Count > 0)
                .DistinctBy(item => SecretApprovals.Hash(item.Text))
                .Where(item => !everything || !IsOnFile(item.Text))
                .ToList();

            if (pending.Count == 0)
            {
                UserInterfaceService.ShowGreen(everything
                    ? "Nothing needs approval: every saved command, workflow, setting and MCP server that uses a secret is approved."
                    : "That uses no secrets, so it needs no approval.");
                return;
            }

            SecretAccessPolicy.Approve(pending);
            UserInterfaceService.ShowGreen($"Approved {pending.Count} use(s) of secrets. Changing an approved text withdraws its approval.");
        }

        private List<PendingApproval>? FindChosen()
        {
            var found = new List<PendingApproval>();
            if (Text != null)
            {
                found.Add(new PendingApproval(Text, "The given text", SecretApprovals.FindSecrets(Text)));
            }

            if (Command != null)
            {
                var commands = CommandService.GetList().Where(command => Matches(command.Name, command.Bookmark, Command)).ToList();
                if (commands.Count == 0)
                {
                    UserInterfaceService.ShowError($"Command '{Command}' was not found. Use 'byo commands list' to see the saved commands.");
                    return null;
                }

                found.AddRange(commands.SelectMany(Describe));
            }

            if (Workflow != null)
            {
                var workflows = WorkflowService.GetList().Where(workflow => Matches(workflow.Name, workflow.Bookmark, Workflow)).ToList();
                if (workflows.Count == 0)
                {
                    UserInterfaceService.ShowError($"Workflow '{Workflow}' was not found. Use 'byo workflows list' to see the workflows.");
                    return null;
                }

                found.AddRange(workflows.SelectMany(Describe));
            }

            if (Setting != null)
            {
                var settings = SettingsService.GetList(Setting);
                if (settings == null || !settings.TryGetValue(Setting, out var value))
                {
                    UserInterfaceService.ShowError($"Setting '{Setting}' was not found. Use 'byo settings list' to see the settings.");
                    return null;
                }

                found.Add(Describe(Setting, value));
            }

            if (Mcp != null)
            {
                var server = McpService.GetByName(Mcp);
                if (server == null)
                {
                    UserInterfaceService.ShowError($"MCP server '{Mcp}' was not found.");
                    return null;
                }

                found.Add(Describe(Mcp, server));
            }

            return found;
        }

        private static List<PendingApproval> FindEverything()
        {
            var found = new List<PendingApproval>();
            found.AddRange(CommandService.GetList().SelectMany(Describe));
            found.AddRange(WorkflowService.GetList().SelectMany(Describe));
            found.AddRange((SettingsService.GetList() ?? []).Select(setting => Describe(setting.Key, setting.Value)));
            found.AddRange(McpService.GetList().Select(server => Describe(server.Key, server.Value)));
            return found;
        }

        private bool Matches(string name, string? bookmark, string wanted) =>
            name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
            && (Bookmark == null || string.Equals(FolderNavigationService.NormalizePath(bookmark),
                FolderNavigationService.NormalizePath(Bookmark), StringComparison.OrdinalIgnoreCase));

        private static IEnumerable<PendingApproval> Describe(ShellCommand command)
        {
            yield return new PendingApproval(command.Executable, $"Command '{command.Name}'", SecretApprovals.FindSecrets(command.Executable));
            if (!string.IsNullOrWhiteSpace(command.Directory))
            {
                yield return new PendingApproval(command.Directory, $"The directory of command '{command.Name}'", SecretApprovals.FindSecrets(command.Directory));
            }
        }

        private static IEnumerable<PendingApproval> Describe(Workflow workflow)
        {
            var commands = CommandService.GetList();
            for (var index = 0; index < workflow.Steps.Count; index++)
            {
                var step = workflow.Steps[index];
                if (step.StepType != WorkflowStepTypeEnum.ExecuteCommand)
                {
                    continue;
                }

                // A step runs a saved command by name, or its own command.
                if (!string.IsNullOrEmpty(step.CommandName))
                {
                    var saved = commands.FirstOrDefault(command => command.Name.Equals(step.CommandName, StringComparison.OrdinalIgnoreCase));
                    if (saved != null)
                    {
                        foreach (var item in Describe(saved))
                        {
                            yield return item;
                        }
                    }

                    continue;
                }

                var label = $"Step {index + 1} of workflow '{workflow.Name}'";
                if (!string.IsNullOrEmpty(step.CommandExecutable))
                {
                    yield return new PendingApproval(step.CommandExecutable, label, SecretApprovals.FindSecrets(step.CommandExecutable));
                }

                if (!string.IsNullOrWhiteSpace(step.CommandDirectory))
                {
                    yield return new PendingApproval(step.CommandDirectory, $"The directory of {char.ToLowerInvariant(label[0])}{label[1..]}", SecretApprovals.FindSecrets(step.CommandDirectory));
                }
            }
        }

        private static PendingApproval Describe(string key, string value) =>
            new(value, $"Setting '{key}'", SecretApprovals.FindSecrets(value));

        private static PendingApproval Describe(string name, McpServerConfiguration server) =>
            new(McpService.DescribeForApproval(server), $"MCP server '{name}'",
                server.EnvSecrets.Values.Concat(server.HeaderSecrets.Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

        /// <summary>
        /// True when an approval of this text is on file. While sealed secrets are locked its signature cannot be
        /// checked, so being on file is taken as approved here; using the text still checks the signature.
        /// </summary>
        private static bool IsOnFile(string text)
        {
            try
            {
                return SecretApprovals.IsApproved(text, SecretKeyring.Current);
            }
            catch (SecretAccessDeniedException)
            {
                var hash = SecretApprovals.Hash(text);
                return SecretApprovals.GetList().Any(approval => approval.Hash == hash);
            }
        }
    }
}
