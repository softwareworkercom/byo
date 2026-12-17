using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Secrets;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// The built-in local agent's <c>byo</c> tool, which runs one BYO CLI command for the model, as Claude or Copilot run
    /// one in their shells. The model writes the command as it would be typed at the <c>byo&gt;</c> prompt, and gets back
    /// what the command prints. It is not a shell: it starts BYO and nothing else, so pipes and redirections are refused.
    /// Every call asks the client for permission, because a command can change anything BYO can.
    /// </summary>
    /// <remarks>
    /// The command runs in the session's working directory with no input, so a question it would ask is answered by the
    /// end of its input, and as an agent's command (<see cref="AgentContext"/>), so it refuses to show a secret.
    /// </remarks>
    internal static partial class LocalByoTool
    {
        public const string Name = "byo";

        /// <summary>
        /// Set to <c>utf-8</c> in the BYO this tool starts, which then writes its redirected output as UTF-8, the way this
        /// tool reads it. Otherwise .NET writes in the console's code page, which cannot hold every character.
        /// </summary>
        internal const string OutputEncodingVariable = "BYO_OUTPUT_ENCODING";

        /// <summary>How long a finished command's output may take to arrive, when something it started holds it open.</summary>
        private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(10);

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary>Test seam: the command and arguments that run BYO with the given arguments.</summary>
        internal static Func<string[], (string Command, string[] Arguments)> Invocation { get; set; } = ByoHost.GetInvocation;

        /// <param name="workingDirectory">Where commands run, as the workspace a command such as <c>byo factory board</c> works in.</param>
        /// <param name="maximumCharacters">Gives the most output one call returns; the rest is cut off with a note.</param>
        public static LocalAgentTool Create(string workingDirectory, Func<int> maximumCharacters) =>
            new(Name, "Run one BYO CLI command in the working directory and return what it prints. Write the command as you would after 'byo', for example: factory board search --text \"login\". Add --help to a command to list its subcommands and options.",
                JsonNode.Parse("""{"type":"object","properties":{"command":{"type":"string","description":"The BYO command line, without the leading byo"}},"required":["command"]}""")!,
                "execute", RequiresPermission: true,
                Describe,
                (arguments, token) => RunAsync(Parse(LocalAgentTool.RequireString(arguments, "command")), workingDirectory,
                    Math.Clamp(maximumCharacters(), 1, LocalFileTools.MaximumCharacters), token));

        /// <summary>
        /// The arguments of a command line, split as the <c>byo&gt;</c> prompt splits it, without a leading <c>byo</c>.
        /// </summary>
        /// <exception cref="ArgumentException">The line is empty, has an unclosed quote, or uses shell syntax.</exception>
        internal static string[] Parse(string command)
        {
            var tokens = ShellTokenizer.Tokenize(command);
            if (tokens.FirstOrDefault(token => !token.IsTerminated) is { } unclosed)
            {
                throw new ArgumentException($"The command has a quote that is not closed: {command[unclosed.Start..]}");
            }

            if (tokens.FirstOrDefault(token => !token.IsQuoted && ShellSyntax().IsMatch(token.Value)) is { } shell)
            {
                throw new ArgumentException($"'{shell.Value}' is shell syntax, and this tool runs one BYO command without a shell. Leave out pipes and redirections, and run each command in its own call.");
            }

            var arguments = tokens.Select(token => token.Value).ToList();
            if (arguments.Count > 0 && !tokens[0].IsQuoted && arguments[0].Equals(Name, StringComparison.OrdinalIgnoreCase))
            {
                arguments.RemoveAt(0);
            }

            return arguments.Count > 0
                ? [.. arguments]
                : throw new ArgumentException("Give the BYO command to run, such as: factory board search --text \"login\".");
        }

        /// <summary>The call's title on one line, as the user sees it and approves it: <c>byo</c> and the command.</summary>
        private static string Describe(JsonObject arguments)
        {
            var command = WhiteSpace().Replace(LocalAgentTool.GetString(arguments, "command") ?? string.Empty, " ").Trim();
            if (command.StartsWith(Name + " ", StringComparison.OrdinalIgnoreCase))
            {
                command = command[(Name.Length + 1)..];
            }

            return $"{Name} {command}".TrimEnd();
        }

        private static async Task<string> RunAsync(string[] arguments, string workingDirectory, int maximumCharacters, CancellationToken cancellationToken)
        {
            var (command, invocation) = Invocation(arguments);
            var start = new ProcessStartInfo(command)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };
            foreach (var argument in invocation)
            {
                start.ArgumentList.Add(argument);
            }

            // As in the commands an external agent runs: BYO refuses at once to show a secret.
            start.Environment[AgentContext.Variable] = LocalAgent.ToolId;
            start.Environment[OutputEncodingVariable] = "utf-8";
            start.Environment["NO_COLOR"] = "1";

            using var process = Process.Start(start) ?? throw new InvalidOperationException($"'{command}' could not be started.");
            process.StandardInput.Close();
            var output = new Output(maximumCharacters);
            var reading = Task.WhenAll(output.ReadAsync(process.StandardOutput, cancellationToken), output.ReadAsync(process.StandardError, cancellationToken));
            try
            {
                await process.WaitForExitAsync(cancellationToken);
                try
                {
                    await reading.WaitAsync(OutputGrace, cancellationToken);
                }
                catch (TimeoutException)
                {
                    // A process the command started keeps its output open; what the command itself printed is in.
                }
            }
            catch (OperationCanceledException)
            {
                // Stops the command and everything it started, such as an agent it runs.
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // It has already ended.
                }

                throw;
            }

            var text = output.ToString();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(text.Length == 0
                    ? $"The command ended with exit code {process.ExitCode} and printed nothing."
                    : $"{text}\n[The command ended with exit code {process.ExitCode}.]");
            }

            return text.Length == 0 ? "(the command printed nothing)" : text;
        }

        /// <summary>
        /// Unquoted words that a shell would act on: pipes, command separators (also at the end of a word, as in
        /// <c>search;</c>) and redirections.
        /// </summary>
        [GeneratedRegex(@"^(\|\|?|&&?|.*;|[0-9]?>>?.*|&>.*|<)$")]
        private static partial Regex ShellSyntax();

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhiteSpace();

        /// <summary>Terminal escape sequences, such as colours, which mean nothing to the model.</summary>
        [GeneratedRegex(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\))")]
        private static partial Regex EscapeSequence();

        /// <summary>What a command prints to its output and its errors, in the order it arrives, up to a limit.</summary>
        private sealed class Output(int maximumCharacters)
        {
            private readonly StringBuilder _text = new();
            private bool _isCut;

            public async Task ReadAsync(StreamReader reader, CancellationToken cancellationToken)
            {
                var buffer = new char[4096];
                int count;
                while ((count = await reader.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    lock (_text)
                    {
                        // Read to the end anyway, so the command is never stopped by a full pipe.
                        var room = Math.Max(maximumCharacters - _text.Length, 0);
                        _isCut |= count > room;
                        _text.Append(buffer, 0, Math.Min(count, room));
                    }
                }
            }

            public override string ToString()
            {
                lock (_text)
                {
                    var text = EscapeSequence().Replace(_text.ToString(), string.Empty).ReplaceLineEndings("\n").TrimEnd();
                    return _isCut ? $"{text}\n[The output was cut short.]" : text;
                }
            }
        }
    }
}
