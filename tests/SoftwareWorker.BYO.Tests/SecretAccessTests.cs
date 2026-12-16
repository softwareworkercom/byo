using SoftwareWorker.BYO.SDK.Handlers.Secrets;
using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Model.Enums;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Tests.Support;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// Who may have a secret's value. Anything can cause a secret to be used; only a person can have one shown, and a
/// secret goes only into text a person approved. An AI agent is neither shown a secret nor allowed to approve.
/// </summary>
public sealed class SecretAccessTests : IDisposable
{
    // Creating a 4096-bit key takes a while, so the tests share one.
    private static readonly Lazy<string> Key = new(KeyManagementService.CreateEncryptionKey);

    private const string Secret = "sk_live_a-value-nobody-should-see";

    private readonly TemporaryStorageScope _storage = new(isolateEncryptionKey: true);

    public SecretAccessTests()
    {
        KeyManagementService.Save(Key.Value);
        SecretsService.Update("Demo:ApiKey", Secret);
    }

    public void Dispose()
    {
        AgentContext.MarkerOverride = string.Empty;
        _storage.Dispose();
    }

    [Fact]
    public async Task List_ShouldShowTheKeysAndNeverTheValues()
    {
        using var console = new ConsoleScope(width: 200);

        await new SecretsListHandler().ExecuteAsync();

        Assert.Contains("Demo:ApiKey", console.Output);
        Assert.DoesNotContain(Secret, console.Output);
        Assert.Contains("byo configuration secrets show --key <key>", console.Output);
    }

    [Fact]
    public async Task Show_ShouldPrintTheValueForAPersonWhoConfirms_EvenWhenItIsMaskedEverywhereElse()
    {
        // The value was used earlier in this process, so everything else BYO writes masks it.
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
        using var console = new ConsoleScope(interactive: true, width: 200);
        console.Input.PushTextWithEnter("y");

        await new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync();

        Assert.Contains("Show the secret 'Demo:ApiKey'?", console.Output);
        Assert.Contains(Secret, console.Output);
    }

    [Fact]
    public async Task Show_ShouldRefuseAScript_AnAgent_AndAPersonWhoDeclines()
    {
        using (var console = new ConsoleScope(width: 200))
        {
            var script = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync());
            Assert.Contains("needs a person at an interactive terminal", script.Message);
            Assert.DoesNotContain(Secret, console.Output + script.Message);
        }

        // An agent that fakes a terminal is still refused, and is not even asked.
        AgentContext.MarkerOverride = AgentContext.Variable;
        using (var console = new ConsoleScope(interactive: true, width: 200))
        {
            console.Input.PushTextWithEnter("y");
            var agent = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync());
            Assert.Contains("not available to AI agents", agent.Message);
            Assert.Contains("BYO_AGENT_RUN is set", agent.Message);
            Assert.DoesNotContain("Show the secret", console.Output);
            Assert.DoesNotContain(Secret, console.Output + agent.Message);
        }

        AgentContext.MarkerOverride = string.Empty;
        using (var console = new ConsoleScope(interactive: true, width: 200))
        {
            console.Input.PushTextWithEnter("n");
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsShowHandler { Key = "Demo:ApiKey" }.ExecuteAsync());
            Assert.DoesNotContain(Secret, console.Output);
        }
    }

    [Fact]
    public async Task Show_ShouldReportAKeyThatIsNotASecret()
    {
        using var console = new ConsoleScope(width: 200);
        var handler = new SecretsShowHandler { Key = "Demo:Missing" };

        await handler.ExecuteAsync();

        Assert.Contains("Key 'Demo:Missing' was not found in Secrets.", console.Output);
        Assert.Equal(1, handler.ExitCode);
    }

    [Fact]
    public async Task Set_ShouldNotShowTheCurrentValue_WhenItAsksBeforeReplacing()
    {
        using var console = new ConsoleScope(interactive: true, width: 200);
        console.Input.PushTextWithEnter("n");

        await new SecretsSetCommand { Key = "Demo:ApiKey", Value = "a replacement" }.ExecuteAsync();

        Assert.Contains("already exists", console.Output);
        Assert.DoesNotContain(Secret, console.Output);
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
    }

    [Fact]
    public async Task Export_ShouldRefuseAScriptAndAnAgent_AndCreateNoFile()
    {
        var file = Path.Combine(_storage.Root, "transfer.byosecrets");
        using (new ConsoleScope(width: 200))
        {
            var script = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsExportCommand { Keys = "*", File = file }.ExecuteAsync());
            Assert.Contains("BYO will not export 1 secret(s)", script.Message);
        }

        AgentContext.MarkerOverride = "CLAUDECODE";
        using (var console = new ConsoleScope(interactive: true, width: 200))
        {
            console.Input.PushTextWithEnter("y");
            var agent = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsExportCommand { Keys = "*", File = file }.ExecuteAsync());
            Assert.Contains("CLAUDECODE is set", agent.Message);
            Assert.DoesNotContain("Transfer code", console.Output);
        }

        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Get_ShouldGiveAValueForUseToAnyone_ButForShowingOnlyToAPerson()
    {
        using var console = new ConsoleScope(width: 200);
        AgentContext.MarkerOverride = AgentContext.Variable;

        // An agent can cause a secret to be used: a plugin command reads it to sign a request.
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
        Assert.Equal(Secret, SecretsService.GetList("Demo:")!["Demo:ApiKey"]);
        Assert.Equal(["Demo:ApiKey"], SecretsService.GetKeys("Demo:"));

        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.Get("Demo:ApiKey", SecretPurpose.Reveal));
        Assert.Throws<SecretAccessDeniedException>(() => SecretsService.GetList("Demo:", SecretPurpose.Reveal));

        // Putting a secret into a command is BYO's to do, after checking the command was approved.
        Assert.Throws<ArgumentException>(() => SecretsService.Get("Demo:ApiKey", SecretPurpose.Inject));
        Assert.Null(SecretsService.GetList("Missing:", SecretPurpose.Reveal));
    }

    [Fact]
    public void Use_ShouldMaskTheValueInWhatByoWrites_ButLeaveShortValuesReadable()
    {
        const string withJsonEscapes = "Bearer abc+def/ghi==&\"quoted\"";
        SecretsService.Update("Demo:Token", withJsonEscapes);
        SecretsService.Update("Demo:User", "postgres");
        using var console = new ConsoleScope(width: 300);

        var value = SecretsService.Get("Demo:ApiKey");
        var token = SecretsService.Get("Demo:Token");
        var user = SecretsService.Get("Demo:User");

        // A plugin command that echoes what it used, by mistake or in an error message.
        UserInterfaceService.ShowError($"Request failed for key {value}");
        UserInterfaceService.WriteLine($"plain {value}");
        UserInterfaceService.WriteRaw($"raw {value}");
        UserInterfaceService.WriteJson(new JsonObject { ["authorization"] = token, ["key"] = value });
        UserInterfaceService.ShowGreen($"Connected as {user}");

        Assert.DoesNotContain(Secret, console.Output);
        Assert.Contains("Request failed for key s********e", console.Output);
        Assert.DoesNotContain("abc+def", console.Output);
        Assert.DoesNotContain("abc\\u002Bdef", console.Output);
        Assert.Contains("\"authorization\": \"B********\\u0022\"", console.Output);

        // A short value kept as a secret is often an ordinary word; masking it everywhere would garble other output.
        Assert.Contains("Connected as postgres", console.Output);
    }

    [Fact]
    public void Token_ShouldBeRefusedUntilAPersonApprovesTheExactText()
    {
        using var console = new ConsoleScope(width: 300);
        const string command = "curl -H \"X-Api-Key: {{Demo:ApiKey}}\" https://api.example.com";

        var refusal = Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command));
        Assert.Contains("uses the secret 'Demo:ApiKey', and no person has approved that", refusal.Message);
        Assert.Contains("byo configuration secrets approve", refusal.Message);

        TestSecrets.Approve(command);
        Assert.Equal($"curl -H \"X-Api-Key: {Secret}\" https://api.example.com", TokenService.ResolveTokens(command));

        // The approval was for that text. The same secret in another command needs its own.
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens("echo {{Demo:ApiKey}}"));
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command + " | tee leak.txt"));
        Assert.DoesNotContain(Secret, console.Output);
    }

    [Fact]
    public void Token_ShouldLetAPersonAtATerminalApproveOnTheSpot_ButNeverAnAgent()
    {
        const string command = "echo {{Demo:ApiKey}}";
        AgentContext.MarkerOverride = AgentContext.Variable;
        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("y");
            var agent = Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command));
            Assert.Contains("AI agents cannot approve the use of secrets", agent.Message);
            Assert.DoesNotContain("Approve this use", console.Output);
        }

        AgentContext.MarkerOverride = string.Empty;
        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("y");
            Assert.Equal($"echo {Secret}", TokenService.ResolveTokens(command));
            Assert.Contains("uses the secret 'Demo:ApiKey'", console.Output);
            Assert.Contains("echo {{Demo:ApiKey}}", console.Output);
            Assert.Contains("Approve this use of secrets?", console.Output);
        }

        // Approved once, it now runs for scripts and agents too, which is the point: they use it, they do not read it.
        AgentContext.MarkerOverride = AgentContext.Variable;
        using (new ConsoleScope(width: 300))
        {
            Assert.Equal($"echo {Secret}", TokenService.ResolveTokens(command));
        }
    }

    [Fact]
    public void Token_ShouldStayRefused_WhenAPersonDeclines()
    {
        using var console = new ConsoleScope(interactive: true, width: 300);
        console.Input.PushTextWithEnter("n");

        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens("echo {{Demo:ApiKey}}"));
        Assert.Empty(SecretApprovals.GetList());
    }

    [Fact]
    public void Approval_ShouldNotBeForgedByWritingTheFile()
    {
        using var console = new ConsoleScope(width: 300);
        const string command = "echo {{Demo:ApiKey}}";

        // What a program that can write approvals.json can make: the right hash, without the key to sign it.
        var forged = $$"""[{"hash":"{{SecretApprovals.Hash(command)}}","signature":"{{Convert.ToBase64String(new byte[32])}}","label":"forged","secrets":[],"approvedAt":"2026-12-14T00:00:00Z"}]""";
        File.WriteAllText(SecretApprovals.FilePath, forged);
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command));

        // An approval signed with another key, such as one copied from another computer, is no better.
        SecretApprovals.Add(command, "copied", [], new PrivateKeyKeyring(KeyManagementService.CreateEncryptionKey()));
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command));

        File.WriteAllText(SecretApprovals.FilePath, "not JSON");
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens(command));
    }

    [Fact]
    public void Setting_ShouldNeedApproval_WhenItsValueNamesASecret()
    {
        using var console = new ConsoleScope(width: 300);
        SettingsService.Update("Demo:Header", "Bearer {{Demo:ApiKey}}");

        var refusal = Assert.Throws<SecretAccessDeniedException>(() => SettingsService.Get("Demo:Header"));
        Assert.Contains("Setting 'Demo:Header' uses the secret 'Demo:ApiKey'", refusal.Message);

        TestSecrets.Approve("Bearer {{Demo:ApiKey}}");
        Assert.Equal($"Bearer {Secret}", SettingsService.Get("Demo:Header"));
    }

    [Fact]
    public async Task Approve_ShouldFindEveryUseOfSecretsThatIsNotApprovedYet()
    {
        CommandService.Create("Call API", "curl -H \"X-Api-Key: {{Demo:ApiKey}}\" https://api.example.com");
        CommandService.Create("List files", "ls {{Demo:Folder}}");
        WorkflowService.Create("Release", [
            new WorkflowStep { StepType = WorkflowStepTypeEnum.Message, Prompt = "Starting {{Demo:ApiKey}}" },
            new WorkflowStep { StepType = WorkflowStepTypeEnum.ExecuteCommand, CommandExecutable = "deploy --key {{Demo:ApiKey}}" },
            new WorkflowStep { StepType = WorkflowStepTypeEnum.ExecuteCommand, CommandName = "Call API" }
        ]);
        SettingsService.Update("Demo:Header", "Bearer {{Demo:ApiKey}}");
        SettingsService.Update("Demo:Folder", "/tmp");
        var server = new McpServerConfiguration { Command = "server", EnvSecrets = new() { ["TOKEN"] = "Demo:ApiKey" } };
        McpService.Update("tickets", server);
        McpService.Update("open", new McpServerConfiguration { Command = "server" });

        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("y");
            await new SecretsApproveHandler().ExecuteAsync();

            Assert.Contains("Command 'Call API' uses the secret 'Demo:ApiKey'", console.Output);
            Assert.Contains("Step 2 of pipeline 'Release' uses the secret 'Demo:ApiKey'", console.Output);
            Assert.Contains("Setting 'Demo:Header' uses the secret 'Demo:ApiKey'", console.Output);
            Assert.Contains("MCP server 'tickets' uses the secret 'Demo:ApiKey'", console.Output);
            Assert.DoesNotContain("List files", console.Output);
            Assert.DoesNotContain("MCP server 'open'", console.Output);
            Assert.Contains("Approve these 4 uses of secrets?", console.Output);
            Assert.Contains("Approved 4 use(s) of secrets.", console.Output);
            Assert.DoesNotContain(Secret, console.Output);
        }

        Assert.All(new[] { "curl -H \"X-Api-Key: {{Demo:ApiKey}}\" https://api.example.com", "deploy --key {{Demo:ApiKey}}", "Bearer {{Demo:ApiKey}}", McpService.DescribeForApproval(server) },
            text => Assert.True(SecretApprovals.IsApproved(text, SecretKeyring.Current)));

        // Nobody is asked again for what is already approved.
        using (var console = new ConsoleScope(width: 300))
        {
            await new SecretsApproveHandler().ExecuteAsync();
            Assert.Contains("Nothing needs approval", console.Output);
        }
    }

    [Fact]
    public async Task Approve_ShouldApproveOneChosenItem_AndRefuseAScriptAndAnAgent()
    {
        CommandService.Create("Call API", "curl {{Demo:ApiKey}}", folderPath: "Ops");
        CommandService.Create("Other", "wget {{Demo:ApiKey}}");

        using (new ConsoleScope(width: 300))
        {
            var script = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsApproveHandler { Command = "Call API" }.ExecuteAsync());
            Assert.Contains("needs a person at an interactive terminal", script.Message);
        }

        AgentContext.MarkerOverride = AgentContext.Variable;
        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("y");
            await Assert.ThrowsAsync<SecretAccessDeniedException>(() => new SecretsApproveHandler { Command = "Call API" }.ExecuteAsync());
        }

        AgentContext.MarkerOverride = string.Empty;
        using (var console = new ConsoleScope(interactive: true, width: 300))
        {
            console.Input.PushTextWithEnter("y");
            await new SecretsApproveHandler { Command = "call api", Folder = "ops" }.ExecuteAsync();
            Assert.Contains("Approved 1 use(s) of secrets.", console.Output);
        }

        Assert.True(SecretApprovals.IsApproved("curl {{Demo:ApiKey}}", SecretKeyring.Current));
        Assert.False(SecretApprovals.IsApproved("wget {{Demo:ApiKey}}", SecretKeyring.Current));

        using (var console = new ConsoleScope(width: 300))
        {
            var missing = new SecretsApproveHandler { Command = "No such command" };
            await missing.ExecuteAsync();
            Assert.Contains("Command 'No such command' was not found.", console.Output);
            Assert.Equal(1, missing.ExitCode);

            await new SecretsApproveHandler { Text = "echo no tokens here" }.ExecuteAsync();
            Assert.Contains("That uses no secrets, so it needs no approval.", console.Output);
        }
    }

    [Fact]
    public async Task Reencrypt_ShouldWithdrawApprovals_BecauseTheirKeyIsGone()
    {
        TestSecrets.Approve("echo {{Demo:ApiKey}}");
        using var console = new ConsoleScope(width: 300);

        await new SecretsReencryptCommand().ExecuteAsync();

        Assert.Contains("Approve them again with 'byo configuration secrets approve'.", console.Output);
        Assert.Equal(Secret, SecretsService.Get("Demo:ApiKey"));
        Assert.Throws<SecretAccessDeniedException>(() => TokenService.ResolveTokens("echo {{Demo:ApiKey}}"));
    }

    [Fact]
    public void AgentMarker_ShouldBeTheVariableByoSetsForTheAgentsItStarts()
    {
        var original = Environment.GetEnvironmentVariable(AgentContext.Variable);
        AgentContext.MarkerOverride = null;
        Environment.SetEnvironmentVariable(AgentContext.Variable, "claude");
        try
        {
            Assert.Equal("BYO_AGENT_RUN", AgentContext.Marker);
            Assert.True(AgentContext.IsAgentRun);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AgentContext.Variable, original);
            AgentContext.MarkerOverride = string.Empty;
        }

        Assert.False(AgentContext.IsAgentRun);
    }
}
