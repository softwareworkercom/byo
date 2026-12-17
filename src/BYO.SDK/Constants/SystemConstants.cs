namespace SoftwareWorker.BYO.SDK.Constants
{
    /// <summary>
    /// Contains constant keys for system configuration entries.
    /// </summary>
    public static class SystemConstants
    {
        public static readonly string USER_PROFILE_FOLDER = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "byo");

        public static readonly string STORAGE_SECRETS_FILE = Path.Combine(USER_PROFILE_FOLDER, "secrets.json");
        public static readonly string STORAGE_SETTINGS_FILE = Path.Combine(USER_PROFILE_FOLDER, "settings.json");
        public static readonly string STORAGE_FILES_FILE = Path.Combine(USER_PROFILE_FOLDER, "files.json");
        public static readonly string STORAGE_COMMANDS_FILE = Path.Combine(USER_PROFILE_FOLDER, "commands.json");
        public static readonly string STORAGE_WORKFLOWS_FILE = Path.Combine(USER_PROFILE_FOLDER, "workflows.json");
        public static readonly string STORAGE_MCP_FILE = Path.Combine(USER_PROFILE_FOLDER, "mcp.json");
        public static readonly string STORAGE_AGENTS_FILE = Path.Combine(USER_PROFILE_FOLDER, "agents.json");
        public static readonly string STORAGE_AGENTS_DIRECTORY = Path.Combine(USER_PROFILE_FOLDER, "agents");
        public static readonly string STORAGE_SHELL_HISTORY_FILE = Path.Combine(USER_PROFILE_FOLDER, "shell_history.txt");

        /// <summary>Where the built-in <c>local</c> AI tool keeps its model runtime's data and, by default, downloaded models.</summary>
        public static readonly string STORAGE_LOCAL_DIRECTORY = Path.Combine(USER_PROFILE_FOLDER, "local");
        public static string PLUGINS_DIRECTORY { get; set; } = Path.Combine(USER_PROFILE_FOLDER, "plugins");
        public static string PLUGINS_PACKAGES_DIRECTORY { get; set; } = Path.Combine(PLUGINS_DIRECTORY, "packages");
        public static string PLUGINS_BINARIES_DIRECTORY { get; set; } = Path.Combine(PLUGINS_DIRECTORY, "bin");

        /// <summary>
        /// Prefix of the settings that configure agent runs. Each option is read from "System:Agents:&lt;agent&gt;:&lt;option&gt;"
        /// and then from "System:Agents:&lt;option&gt;", where the option is Prompt, PromptFile, Directory, Tool, Auth,
        /// Permissions or Timeout.
        /// </summary>
        public const string SYSTEM_AgentsPrefix = "System:Agents:";

        /// <summary>
        /// The model the built-in <c>local</c> AI tool uses when a run selects none. Defaults to the model downloaded
        /// most recently.
        /// </summary>
        public const string SYSTEM_LocalModel = "System:Local:Model";

        /// <summary>
        /// Folder where the built-in <c>local</c> AI tool keeps downloaded models. Defaults to
        /// <see cref="STORAGE_LOCAL_DIRECTORY"/>'s <c>models</c> folder.
        /// </summary>
        public const string SYSTEM_LocalModelDirectory = "System:Local:ModelDirectory";

        /// <summary>
        /// What the built-in <c>local</c> AI tool runs models on: <c>cpu</c> (the default) or <c>gpu</c>.
        /// </summary>
        public const string SYSTEM_LocalAcceleration = "System:Local:Acceleration";

        public const string SYSTEM_Alias = "System:Alias";
        public const string SYSTEM_SkipAliasPrompt = "System:SkipAliasPrompt";

        /// <summary>
        /// Package sources plugins are installed from: a JSON array of locations (a NuGet V3 service index
        /// URL or a folder of .nupkg files), optionally named as "name=location". Searched in order before NuGet.org.
        /// </summary>
        public const string SYSTEM_PluginSources = "System:Plugins:Sources";

        /// <summary>
        /// Set to false to stop using NuGet.org as the last plugin package source.
        /// </summary>
        public const string SYSTEM_PluginSourcesUseNuGetOrg = "System:Plugins:UseNuGetOrg";

        /// <summary>
        /// The NuGet.org accounts "plugins list" is restricted to: one owner, or a JSON array of owners. There is
        /// no default: when it is not set, every BYO.Plugin.* package on NuGet.org is listed. It does not restrict
        /// what "plugins install" installs.
        /// </summary>
        public const string SYSTEM_PluginNuGetOrgOwners = "System:Plugins:NuGetOrgOwners";

        /// <summary>
        /// Prefix of the secrets holding a named plugin source's credentials:
        /// "System:Plugins:Sources:&lt;name&gt;:Username" and "System:Plugins:Sources:&lt;name&gt;:Password".
        /// </summary>
        public const string SYSTEM_PluginSourceCredentialsPrefix = "System:Plugins:Sources:";
    }
}
