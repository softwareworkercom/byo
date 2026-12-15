using SoftwareWorker.BYO.SDK.Secrets;
using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.SDK.Vault;

namespace SoftwareWorker.BYO.Tests.Support;

/// <summary>
/// Points every storage-backed service (settings, secrets, commands, workflows) at files inside a temporary
/// folder, optionally with its own encryption key, and restores the original locations when disposed.
/// </summary>
internal sealed class TemporaryStorageScope : IDisposable
{
    private readonly string _originalSettingsFilePath = SettingsService.SettingsFilePath;
    private readonly string _originalSettingsSecretsFilePath = SettingsService.SecretsFilePath;
    private readonly string _originalSecretsFilePath = SecretsService.SecretsFilePath;
    private readonly string _originalSecretsSettingsFilePath = SecretsService.SettingsFilePath;
    private readonly string _originalCommandsFilePath = CommandService.CommandsFilePath;
    private readonly string _originalWorkflowsFilePath = WorkflowService.WorkflowsFilePath;
    private readonly string _originalMcpFilePath = McpService.McpFilePath;
    private readonly string _originalAgentsFilePath = AgentService.AgentsFilePath;
    private readonly string _originalAgentsDirectoryPath = AgentService.AgentsDirectoryPath;
    private readonly string _originalSecretKeyName = KeyManagementService.SecretKeyName;
    private readonly string _originalSealFilePath = SecretSeal.FilePath;
    private readonly string _originalApprovalsFilePath = SecretApprovals.FilePath;
    private readonly bool _ownsEncryptionKey;

    public TemporaryStorageScope(bool isolateEncryptionKey = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "byo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Root = ResolveLinks(root);

        SettingsFilePath = Path.Combine(Root, "settings.json");
        SecretsFilePath = Path.Combine(Root, "secrets.json");
        CommandsFilePath = Path.Combine(Root, "commands.json");
        WorkflowsFilePath = Path.Combine(Root, "workflows.json");

        SettingsService.SettingsFilePath = SettingsFilePath;
        SettingsService.SecretsFilePath = SecretsFilePath;
        SecretsService.SecretsFilePath = SecretsFilePath;
        SecretsService.SettingsFilePath = SettingsFilePath;
        CommandService.CommandsFilePath = CommandsFilePath;
        WorkflowService.WorkflowsFilePath = WorkflowsFilePath;
        McpService.McpFilePath = Path.Combine(Root, "mcp.json");
        AgentService.AgentsFilePath = Path.Combine(Root, "agents.json");
        AgentService.AgentsDirectoryPath = Path.Combine(Root, "agents");
        SecretSeal.FilePath = Path.Combine(Root, "seal.json");
        SecretApprovals.FilePath = Path.Combine(Root, "approvals.json");
        AgentService.SetProviders([]);

        if (isolateEncryptionKey)
        {
            KeyManagementService.SecretKeyName = $"byo-key-tests-{Guid.NewGuid():N}";
            _ownsEncryptionKey = true;
        }
    }

    /// <summary>
    /// The scope's folder, with symbolic links resolved: the form a process reports as its working directory, so tests
    /// can compare a child process's directory with paths under it.
    /// </summary>
    public string Root { get; }

    public string SettingsFilePath { get; }

    public string SecretsFilePath { get; }

    public string CommandsFilePath { get; }

    public string WorkflowsFilePath { get; }

    public void Dispose()
    {
        if (_ownsEncryptionKey)
        {
            try
            {
                VaultProvider.Instance.DeleteSecret(KeyManagementService.SecretKeyName);
            }
            catch
            {
                // The key may never have been created, or the platform vault may be unavailable.
            }
        }

        SettingsService.SettingsFilePath = _originalSettingsFilePath;
        SettingsService.SecretsFilePath = _originalSettingsSecretsFilePath;
        SecretsService.SecretsFilePath = _originalSecretsFilePath;
        SecretsService.SettingsFilePath = _originalSecretsSettingsFilePath;
        CommandService.CommandsFilePath = _originalCommandsFilePath;
        WorkflowService.WorkflowsFilePath = _originalWorkflowsFilePath;
        McpService.McpFilePath = _originalMcpFilePath;
        AgentService.AgentsFilePath = _originalAgentsFilePath;
        AgentService.AgentsDirectoryPath = _originalAgentsDirectoryPath;
        AgentService.SetProviders([]);
        KeyManagementService.SecretKeyName = _originalSecretKeyName;
        SecretSeal.FilePath = _originalSealFilePath;
        SecretApprovals.FilePath = _originalApprovalsFilePath;

        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of temporary files.
        }
    }

    /// <summary>
    /// Resolves every symbolic link along an existing path. On macOS the temp folder sits behind one
    /// (/var -> /private/var), and a process started there reports the resolved form as its working directory.
    /// </summary>
    private static string ResolveLinks(string path)
    {
        var full = Path.GetFullPath(path);
        var resolved = Path.GetPathRoot(full)!;
        foreach (var part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(resolved, part);
            resolved = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
        }

        return resolved;
    }
}
