using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// A tool the built-in local agent offers its model: one of its own file tools, its BYO command tool, or a tool of
    /// an MCP server.
    /// </summary>
    /// <param name="Name">Function name the model calls.</param>
    /// <param name="Schema">JSON Schema of the arguments.</param>
    /// <param name="Kind">ACP tool kind, such as read or edit, shown to the user with the call.</param>
    /// <param name="RequiresPermission">Whether the client is asked before each call.</param>
    /// <param name="Describe">A one-line title for a call with the given arguments.</param>
    /// <param name="InvokeAsync">Runs the tool and returns the text given back to the model. A failure is thrown.</param>
    internal sealed record LocalAgentTool(string Name, string Description, JsonNode Schema, string Kind, bool RequiresPermission,
        Func<JsonObject, string> Describe, Func<JsonObject, CancellationToken, Task<string>> InvokeAsync)
    {
        internal static string? GetString(JsonObject arguments, string name) =>
            arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        internal static string RequireString(JsonObject arguments, string name) =>
            GetString(arguments, name) is { Length: > 0 } text ? text : throw new ArgumentException($"Argument '{name}' is required and must be text.");

        /// <summary>A whole number, which small models often send as text.</summary>
        internal static int? GetInteger(JsonObject arguments, string name)
        {
            if (arguments[name] is not JsonValue value)
            {
                return null;
            }

            if (value.TryGetValue<int>(out var number)
                || (value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)))
            {
                return number;
            }

            throw new ArgumentException($"Argument '{name}' must be a whole number.");
        }
    }

    /// <summary>
    /// The built-in local agent's own tools: reading files and folders in the session's folders, and writing files in
    /// its working directory. Paths outside those folders are refused, whatever the model asks for.
    /// </summary>
    internal static class LocalFileTools
    {
        internal const int MaximumLines = 400;
        internal const int MaximumCharacters = 40_000;
        internal const int MaximumEntries = 300;

        /// <param name="workingDirectory">The session's working directory: readable and writable, and the base of relative paths.</param>
        /// <param name="additionalDirectories">Other folders the agent can read, such as its Hub-and-Spoke packages.</param>
        /// <param name="maximumCharacters">
        /// Gives the most text one read returns, so a single file cannot fill the model's context window. Asked on each
        /// read, because the limit follows the model in use.
        /// </param>
        public static IReadOnlyList<LocalAgentTool> Create(string workingDirectory, IReadOnlyList<string> additionalDirectories,
            Func<int>? maximumCharacters = null)
        {
            maximumCharacters ??= () => MaximumCharacters;
            string[] readable = [workingDirectory, .. additionalDirectories];
            string[] writable = [workingDirectory];
            return
            [
                new("read_file", "Read a text file. A long file comes back in parts; pass offset to read the next part.",
                    JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string","description":"File path, absolute or relative to the working directory"},"offset":{"type":"integer","description":"Line to start from, counting from 1"},"limit":{"type":"integer","description":"Maximum number of lines to return"}},"required":["path"]}""")!,
                    "read", RequiresPermission: false,
                    arguments => $"Read {LocalAgentTool.GetString(arguments, "path")}",
                    (arguments, token) => ReadFileAsync(arguments, workingDirectory, readable, Math.Clamp(maximumCharacters(), 1, MaximumCharacters), token)),
                new("list_directory", "List the files and folders in a folder. Folder names end with a slash.",
                    JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string","description":"Folder path, absolute or relative to the working directory; the working directory when left out"}}}""")!,
                    "read", RequiresPermission: false,
                    arguments => $"List {LocalAgentTool.GetString(arguments, "path") ?? "."}",
                    (arguments, _) => Task.FromResult(ListDirectory(arguments, workingDirectory, readable))),
                new("write_file", "Create a text file in the working directory, or replace all of its content.",
                    JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string","description":"File path, absolute or relative to the working directory"},"content":{"type":"string","description":"The complete new content of the file"}},"required":["path","content"]}""")!,
                    "edit", RequiresPermission: true,
                    arguments => $"Write {LocalAgentTool.GetString(arguments, "path")}",
                    (arguments, token) => WriteFileAsync(arguments, workingDirectory, writable, token))
            ];
        }

        private static async Task<string> ReadFileAsync(JsonObject arguments, string workingDirectory, string[] roots, int maximumCharacters,
            CancellationToken cancellationToken)
        {
            var path = Resolve(LocalAgentTool.RequireString(arguments, "path"), workingDirectory, roots, "read");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(Directory.Exists(path)
                    ? $"'{path}' is a folder. Use list_directory to see what is in it."
                    : $"File '{path}' does not exist.");
            }

            var offset = Math.Max(LocalAgentTool.GetInteger(arguments, "offset") ?? 1, 1);
            var limit = Math.Clamp(LocalAgentTool.GetInteger(arguments, "limit") ?? MaximumLines, 1, MaximumLines);
            var text = new StringBuilder();
            var lineNumber = 0;
            var returned = 0;
            var more = false;
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                lineNumber++;
                if (lineNumber < offset)
                {
                    continue;
                }

                if (line.Contains('\0'))
                {
                    throw new InvalidDataException($"'{path}' is not a text file.");
                }

                if (returned == limit)
                {
                    more = true;
                    break;
                }

                if (text.Length + line.Length > maximumCharacters)
                {
                    if (returned > 0)
                    {
                        more = true;
                        break;
                    }

                    // One line longer than a whole part, such as a minified file: return its start so reading can move on.
                    line = line[..maximumCharacters] + " [line cut short]";
                }

                text.Append(line).Append('\n');
                returned++;
            }

            if (returned == 0)
            {
                return lineNumber == 0 ? "(the file is empty)" : $"(the file has {lineNumber} line(s), so there is nothing at line {offset})";
            }

            if (more)
            {
                text.Append($"[Lines {offset} to {offset + returned - 1} are shown and more follow. Call read_file with offset {offset + returned} to continue.]");
            }

            return text.ToString();
        }

        private static string ListDirectory(JsonObject arguments, string workingDirectory, string[] roots)
        {
            var path = Resolve(LocalAgentTool.GetString(arguments, "path") is { Length: > 0 } given ? given : ".", workingDirectory, roots, "read");
            if (!Directory.Exists(path))
            {
                throw new DirectoryNotFoundException(File.Exists(path)
                    ? $"'{path}' is a file. Use read_file to read it."
                    : $"Folder '{path}' does not exist.");
            }

            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos()
                .OrderBy(entry => entry is DirectoryInfo ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry is DirectoryInfo ? entry.Name + "/" : entry.Name)
                .Take(MaximumEntries + 1)
                .ToList();
            if (entries.Count == 0)
            {
                return "(the folder is empty)";
            }

            if (entries.Count > MaximumEntries)
            {
                entries[MaximumEntries] = $"[Only the first {MaximumEntries} entries are shown.]";
            }

            return string.Join('\n', entries);
        }

        private static async Task<string> WriteFileAsync(JsonObject arguments, string workingDirectory, string[] roots, CancellationToken cancellationToken)
        {
            var path = Resolve(LocalAgentTool.RequireString(arguments, "path"), workingDirectory, roots, "write");
            var content = LocalAgentTool.GetString(arguments, "content") ?? throw new ArgumentException("Argument 'content' is required and must be text.");
            if (Directory.Exists(path))
            {
                throw new IOException($"'{path}' is a folder, so it cannot be written as a file.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
            return $"Wrote {content.Length} character(s) to '{path}'.";
        }

        /// <summary>
        /// The full path of <paramref name="path"/>, which must lie in one of <paramref name="roots"/>. The check is
        /// on the path as written: a link inside a root that points elsewhere is followed, as it is for the user.
        /// </summary>
        private static string Resolve(string path, string workingDirectory, string[] roots, string verb)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path, workingDirectory);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ArgumentException($"'{path}' is not a valid path.");
            }

            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!roots.Any(root => full.Equals(root, comparison)
                || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison)))
            {
                throw new UnauthorizedAccessException($"'{full}' is outside the folders this agent can {verb}: {string.Join(", ", roots.Select(root => $"'{root}'"))}.");
            }

            return full;
        }
    }

    /// <summary>
    /// The MCP servers of one session of the built-in local agent: connects to every server the client supplied and
    /// offers their tools to the model as <c>&lt;server&gt;__&lt;tool&gt;</c>. Every call asks the client for permission.
    /// </summary>
    internal sealed class LocalMcpTools : IAsyncDisposable
    {
        private readonly List<McpClient> _clients = [];

        public List<LocalAgentTool> Tools { get; } = [];

        /// <param name="servers">The <c>mcpServers</c> array of an ACP <c>session/new</c> request.</param>
        /// <param name="reservedNames">Tool names already taken, which MCP tools must not reuse.</param>
        /// <param name="maximumCharacters">Gives the most text one tool result gives the model; the rest is cut off with a note.</param>
        /// <exception cref="InvalidOperationException">A server could not be reached; no server is left out silently.</exception>
        public static async Task<LocalMcpTools> ConnectAsync(JsonElement servers, string workingDirectory, HttpClient httpClient,
            IEnumerable<string> reservedNames, Func<int> maximumCharacters, CancellationToken cancellationToken)
        {
            var result = new LocalMcpTools();
            var names = new HashSet<string>(reservedNames, StringComparer.Ordinal);
            try
            {
                foreach (var server in servers.EnumerateArray())
                {
                    var serverName = GetString(server, "name") ?? throw new ArgumentException("Every MCP server needs a name.");
                    McpClient client;
                    IList<McpClientTool> tools;
                    try
                    {
                        client = await McpClient.CreateAsync(CreateTransport(server, serverName, workingDirectory, httpClient), cancellationToken: cancellationToken);
                        result._clients.Add(client);
                        tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
                    }
                    catch (Exception exception) when (exception is not (OperationCanceledException or ArgumentException))
                    {
                        throw new InvalidOperationException($"MCP server '{serverName}' could not be used: {exception.Message}", exception);
                    }

                    foreach (var tool in tools)
                    {
                        result.Tools.Add(Wrap(client, serverName, tool, names, maximumCharacters));
                    }
                }

                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var client in _clients)
            {
                try
                {
                    await client.DisposeAsync();
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
                {
                    // The server already went away; there is nothing left to release.
                }
            }

            _clients.Clear();
        }

        private static IClientTransport CreateTransport(JsonElement server, string name, string workingDirectory, HttpClient httpClient)
        {
            // ACP stdio servers carry no type; remote ones say http or sse.
            var type = GetString(server, "type") ?? "stdio";
            if (type == "stdio")
            {
                return AcpTransport.Create(new StdioClientTransportOptions
                {
                    Name = name,
                    Command = GetString(server, "command") ?? throw new ArgumentException($"MCP server '{name}' needs a command."),
                    Arguments = GetItems(server, "args").Select(argument => argument.GetString() ?? string.Empty).ToArray(),
                    EnvironmentVariables = GetItems(server, "env").ToDictionary(
                        entry => GetString(entry, "name") ?? throw new ArgumentException($"MCP server '{name}' has an environment variable without a name."),
                        entry => GetString(entry, "value")),
                    WorkingDirectory = workingDirectory,
                    StandardErrorLines = Console.Error.WriteLine,
                    ShutdownTimeout = TimeSpan.FromSeconds(2)
                });
            }

            if (type is not ("http" or "sse"))
            {
                throw new ArgumentException($"MCP server '{name}' uses transport '{type}', which is not supported.");
            }

            if (!Uri.TryCreate(GetString(server, "url"), UriKind.Absolute, out var endpoint))
            {
                throw new ArgumentException($"MCP server '{name}' needs an absolute URL.");
            }

            return new HttpClientTransport(new HttpClientTransportOptions
            {
                Name = name,
                Endpoint = endpoint,
                TransportMode = type == "sse" ? HttpTransportMode.Sse : HttpTransportMode.StreamableHttp,
                AdditionalHeaders = GetItems(server, "headers").ToDictionary(
                    header => GetString(header, "name") ?? throw new ArgumentException($"MCP server '{name}' has a header without a name."),
                    header => GetString(header, "value") ?? string.Empty)
            }, httpClient, ownsHttpClient: false);
        }

        private static LocalAgentTool Wrap(McpClient client, string serverName, McpClientTool tool, HashSet<string> names, Func<int> maximumCharacters)
        {
            // Model APIs take function names of letters, digits, underscores and hyphens only.
            var baseName = new string($"{serverName}__{tool.Name}".Select(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' ? character : '_').ToArray());
            var name = baseName;
            for (var suffix = 2; !names.Add(name); suffix++)
            {
                name = $"{baseName}_{suffix}";
            }

            return new LocalAgentTool(name, string.IsNullOrWhiteSpace(tool.Description) ? $"The '{tool.Name}' tool of the '{serverName}' MCP server." : tool.Description,
                JsonNode.Parse(tool.JsonSchema.GetRawText())!, "other", RequiresPermission: true,
                _ => $"{serverName}: {tool.Title ?? tool.Name}",
                async (arguments, token) =>
                {
                    var result = await client.CallToolAsync(tool.Name,
                        arguments.ToDictionary(pair => pair.Key, pair => (object?)JsonSerializer.SerializeToElement(pair.Value)), cancellationToken: token);
                    var text = string.Join('\n', result.Content.Select(block => block is TextContentBlock content ? content.Text : $"[{block.Type} content left out]"));
                    if (text.Length == 0 && result.StructuredContent is { } structured)
                    {
                        text = structured.GetRawText();
                    }

                    var limit = Math.Clamp(maximumCharacters(), 1, LocalFileTools.MaximumCharacters);
                    if (text.Length > limit)
                    {
                        text = text[..limit] + "\n[The result was cut short.]";
                    }

                    return result.IsError == true
                        ? throw new InvalidOperationException(text.Length == 0 ? "The tool reported an error." : text)
                        : text.Length == 0 ? "(the tool returned nothing)" : text;
                });
        }

        private static string? GetString(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static IEnumerable<JsonElement> GetItems(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray()
                : [];
    }
}
