using SoftwareWorker.BYO.SDK.Model;
using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.Tests.Support;

/// <summary>
/// Stands in for the person who approves the texts that receive secrets, for tests about something else. The approval
/// is signed with the test vault's key, as one given at a terminal is.
/// </summary>
internal static class TestSecrets
{
    /// <summary>Approves a command, workflow step or setting value, exactly as written.</summary>
    public static void Approve(string text) =>
        SecretApprovals.Add(text, "Approved by a test", SecretApprovals.FindSecrets(text), VaultKeyring.Instance);

    /// <summary>Approves <paramref name="text"/> and returns it, for a text that is approved where it is used.</summary>
    public static string Approved(string text)
    {
        Approve(text);
        return text;
    }

    /// <summary>Approves an MCP server definition.</summary>
    public static void Approve(McpServerConfiguration server) => Approve(McpService.DescribeForApproval(server));

    /// <summary>Approves every configured MCP server as it is now.</summary>
    public static void ApproveMcpServers()
    {
        foreach (var server in McpService.GetList().Values)
        {
            Approve(server);
        }
    }
}
