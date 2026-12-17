using SoftwareWorker.BYO.SDK.Helpers;
using SoftwareWorker.BYO.SDK.Services;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>
    /// BYO's secrets broker: a background <c>byo</c> process that holds the sealed key in memory after a person unlocks
    /// it, in the way <c>ssh-agent</c> holds SSH keys. Other <c>byo</c> processes ask it to decrypt, encrypt and check
    /// approvals over a named pipe, so the key itself never reaches them, and is in no file or vault a program could
    /// read.
    /// </summary>
    /// <remarks>
    /// The pipe is open to the current user only, and both ends check that the other runs the same executable (see
    /// <see cref="PipePeer"/>). The broker never signs approvals and never returns the key. It stops when it is
    /// locked, when the time it was unlocked for ends, or when the user signs out.
    /// </remarks>
    internal static class SecretBroker
    {
        /// <summary>The private argument that makes the BYO CLI run as the broker.</summary>
        public const string Argument = "--byo-secrets-broker";

        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(8);
        public static readonly TimeSpan MaximumLifetime = TimeSpan.FromHours(24);

        /// <summary>How long a started broker waits to be given the key before it gives up.</summary>
        private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
        private const int ConnectTimeoutMilliseconds = 500;

        /// <summary>Test seam: starts a broker some other way than by launching the BYO CLI as one.</summary>
        internal static Action? StartOverride { get; set; }

        /// <summary>What the broker says about itself.</summary>
        internal sealed record Status(bool Unlocked, DateTime? ExpiresUtc, bool CallerVerified);

        /// <summary>
        /// The pipe of the broker for a seal. It follows the seal file and its key, so two profiles never share a broker.
        /// </summary>
        public static string GetPipeName(SecretSeal seal)
        {
            var identity = $"{Path.GetFullPath(SecretSeal.FilePath)}|{seal.PublicKey}";
            return $"byo-secrets-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24]}";
        }

        #region Broker process

        /// <summary>Runs the broker until it is locked or its time ends. This is the whole life of the broker process.</summary>
        public static async Task<int> RunAsync()
        {
            try
            {
                // Nobody reads what a background process writes, and a closed pipe must not stop it.
                Console.SetOut(TextWriter.Null);
                Console.SetError(TextWriter.Null);
                if (!SecretSeal.Exists)
                {
                    return 1;
                }

                // Closing the terminal that unlocked secrets must not lock them again.
                using var hangup = OperatingSystem.IsWindows()
                    ? null
                    : PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true);
                await ServeAsync(SecretSeal.Load(), CancellationToken.None);
                return 0;
            }
            catch (Exception)
            {
                return 1;
            }
        }

        /// <summary>
        /// Answers requests on the seal's pipe, one at a time, until locked, cancelled or expired. It starts without
        /// the key and waits for a <c>load</c> request to bring it.
        /// </summary>
        /// <param name="ready">Called once the pipe exists.</param>
        internal static async Task ServeAsync(SecretSeal seal, CancellationToken cancellationToken, Action? ready = null)
        {
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopping.CancelAfter(LoadTimeout);
            // A broker that is being replaced may still hold the pipe's name for a moment; opening waits for it.
            await using var listener = new PipeListener(GetPipeName(seal));
            try
            {
                await listener.OpenAsync(stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            ready?.Invoke();

            PrivateKeyKeyring? keyring = null;
            DateTime? expires = null;
            while (!stopping.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = await listener.AcceptAsync(stopping.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                var stop = false;
                try
                {
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    request.CancelAfter(RequestTimeout);
                    var untrusted = PipePeer.Verify(pipe);
                    var message = await PipeMessages.ReadAsync(pipe, request.Token);
                    JsonObject response;
                    if (untrusted != null)
                    {
                        response = Failure($"BYO's secrets broker answers only the byo program that started it: {untrusted}.");
                    }
                    else
                    {
                        (response, stop) = Answer(seal, message, ref keyring, ref expires);
                        if (expires is { } until && !stop)
                        {
                            var remaining = until - DateTime.UtcNow;
                            stopping.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
                        }
                    }

                    await PipeMessages.WriteAsync(pipe, response, request.Token);
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException or JsonException
                    or InvalidDataException or InvalidOperationException or ObjectDisposedException)
                {
                    // One bad or abandoned request must not take the broker down.
                }
                finally
                {
                    listener.Release();
                }

                if (stop)
                {
                    break;
                }
            }
        }

        private static (JsonObject Response, bool Stop) Answer(SecretSeal seal, JsonObject message, ref PrivateKeyKeyring? keyring, ref DateTime? expires)
        {
            try
            {
                switch (message["op"]?.GetValue<string>())
                {
                    case "status":
                        return (new JsonObject
                        {
                            ["ok"] = true,
                            ["unlocked"] = keyring != null,
                            ["expires"] = expires?.ToString("O"),
                            ["callerVerified"] = PipePeer.IsReliable
                        }, false);

                    case "load":
                        var keyPair = message["key"]?.GetValue<string>() ?? string.Empty;
                        if (EncryptionService.ExportPublicKey(keyPair) != seal.PublicKey)
                        {
                            return (Failure("That is not the key of this seal."), false);
                        }

                        var seconds = Math.Clamp(message["seconds"]?.GetValue<double>() ?? DefaultLifetime.TotalSeconds, 1, MaximumLifetime.TotalSeconds);
                        keyring = new PrivateKeyKeyring(keyPair);
                        expires = DateTime.UtcNow.AddSeconds(seconds);
                        return (new JsonObject { ["ok"] = true, ["expires"] = expires.Value.ToString("O") }, false);

                    case "lock":
                        keyring = null;
                        return (new JsonObject { ["ok"] = true }, true);
                }

                if (keyring == null)
                {
                    return (Failure(LockedMessage), false);
                }

                switch (message["op"]?.GetValue<string>())
                {
                    case "decrypt":
                        var entries = message["values"]?.AsArray().Select(value => value!.GetValue<string>()).ToArray() ?? [];
                        return (new JsonObject
                        {
                            ["ok"] = true,
                            ["values"] = new JsonArray(keyring.Decrypt(entries).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
                        }, false);

                    case "encrypt":
                        return (new JsonObject { ["ok"] = true, ["value"] = keyring.Encrypt(message["value"]!.GetValue<string>()) }, false);

                    case "verify":
                        return (new JsonObject
                        {
                            ["ok"] = true,
                            ["valid"] = keyring.VerifyApproval(message["content"]!.GetValue<string>(), message["signature"]!.GetValue<string>())
                        }, false);

                    default:
                        return (Failure("BYO's secrets broker does not know that request."), false);
                }
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException
                or ArgumentException or NullReferenceException)
            {
                return (Failure($"BYO's secrets broker could not do that: {exception.Message}"), false);
            }
        }

        private static JsonObject Failure(string message) => new() { ["ok"] = false, ["error"] = message };

        #endregion

        #region Clients

        public const string LockedMessage =
            "Secrets are sealed and locked. A person must unlock them in a terminal with 'byo configuration secrets unlock'.";

        /// <summary>What the running broker says about itself, or null when none is running.</summary>
        public static Status? GetStatus()
        {
            var response = TryRequest(new JsonObject { ["op"] = "status" });
            if (response == null || response["ok"]?.GetValue<bool>() != true)
            {
                return null;
            }

            return new Status(
                response["unlocked"]?.GetValue<bool>() ?? false,
                response["expires"]?.GetValue<string>() is { } expires ? DateTime.Parse(expires, null, System.Globalization.DateTimeStyles.RoundtripKind) : null,
                response["callerVerified"]?.GetValue<bool>() ?? false);
        }

        /// <summary>True while a broker holds the key.</summary>
        public static bool IsUnlocked => GetStatus()?.Unlocked == true;

        /// <exception cref="SecretAccessDeniedException">Secrets are locked.</exception>
        public static IReadOnlyList<string> Decrypt(IReadOnlyList<string> entries)
        {
            var response = Request(new JsonObject
            {
                ["op"] = "decrypt",
                ["values"] = new JsonArray(entries.Select(entry => (JsonNode?)JsonValue.Create(entry)).ToArray())
            });
            return response["values"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();
        }

        /// <exception cref="SecretAccessDeniedException">Secrets are locked.</exception>
        public static string Encrypt(string value) =>
            Request(new JsonObject { ["op"] = "encrypt", ["value"] = value })["value"]!.GetValue<string>();

        /// <exception cref="SecretAccessDeniedException">Secrets are locked.</exception>
        public static bool Verify(string content, string signature) =>
            Request(new JsonObject { ["op"] = "verify", ["content"] = content, ["signature"] = signature })["valid"]!.GetValue<bool>();

        /// <summary>Stops the running broker, which forgets the key. Returns false when none was running.</summary>
        public static bool Lock() => TryRequest(new JsonObject { ["op"] = "lock" }) != null;

        /// <summary>
        /// Starts a broker process and gives it the key for <paramref name="lifetime"/>, replacing one that is running.
        /// The key travels over the pipe, never on a command line or in the environment.
        /// </summary>
        /// <returns>When the broker will lock itself.</returns>
        public static DateTime Start(string keyPair, TimeSpan lifetime)
        {
            var seal = SecretSeal.Load();
            TryRequest(new JsonObject { ["op"] = "lock" }, seal);

            Process? process = null;
            if (StartOverride != null)
            {
                StartOverride();
            }
            else
            {
                process = StartProcess();
            }

            using (process)
            {
                var load = new JsonObject { ["op"] = "load", ["key"] = keyPair, ["seconds"] = lifetime.TotalSeconds };
                var deadline = DateTime.UtcNow + StartTimeout;
                SecretAccessDeniedException? lastFailure = null;
                while (true)
                {
                    try
                    {
                        var response = TryRequest(load, seal);
                        if (response != null)
                        {
                            return response["ok"]?.GetValue<bool>() == true
                                ? DateTime.Parse(response["expires"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind)
                                : throw new InvalidOperationException(response["error"]?.GetValue<string>() ?? "BYO's secrets broker refused the key.");
                        }
                    }
                    catch (SecretAccessDeniedException exception)
                    {
                        // The broker being replaced may still hold the pipe for a moment; the new one answers next.
                        lastFailure = exception;
                    }

                    if (process?.HasExited == true)
                    {
                        throw new InvalidOperationException($"BYO's secrets broker stopped while starting (exit code {process.ExitCode}).");
                    }

                    if (DateTime.UtcNow > deadline)
                    {
                        throw lastFailure ?? (Exception)new TimeoutException("BYO's secrets broker did not answer after it was started.");
                    }

                    Thread.Sleep(100);
                }
            }
        }

        /// <summary>Starts the BYO CLI as the broker, detached from this process and its terminal.</summary>
        private static Process StartProcess()
        {
            var (command, arguments) = ByoHost.GetInvocation(Argument);
            var start = new ProcessStartInfo(command);
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            if (OperatingSystem.IsWindows())
            {
                // Through the shell, so the broker inherits none of this process's handles: a caller that reads this
                // command's output to its end must not wait for the broker.
                start.UseShellExecute = true;
                start.WindowStyle = ProcessWindowStyle.Hidden;
            }
            else
            {
                start.UseShellExecute = false;
                start.RedirectStandardInput = true;
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
            }

            var process = Process.Start(start) ?? throw new InvalidOperationException("BYO's secrets broker could not be started.");
            if (!OperatingSystem.IsWindows())
            {
                process.StandardInput.Close();
            }

            return process;
        }

        private static JsonObject Request(JsonObject request)
        {
            var response = TryRequest(request) ?? throw new SecretAccessDeniedException(LockedMessage);
            return response["ok"]?.GetValue<bool>() == true
                ? response
                : throw new SecretAccessDeniedException(response["error"]?.GetValue<string>() ?? "BYO's secrets broker refused the request.");
        }

        /// <summary>Sends one request, or returns null when no broker is listening.</summary>
        /// <exception cref="SecretAccessDeniedException">Something other than BYO is listening on the broker's pipe.</exception>
        private static JsonObject? TryRequest(JsonObject request, SecretSeal? seal = null)
        {
            if (seal == null)
            {
                if (!SecretSeal.Exists)
                {
                    return null;
                }

                seal = SecretSeal.Load();
            }

            using var pipe = new NamedPipeClientStream(".", GetPipeName(seal), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect(ConnectTimeoutMilliseconds);
            }
            catch (Exception exception) when (exception is TimeoutException or IOException)
            {
                return null;
            }

            var untrusted = PipePeer.Verify(pipe);
            if (untrusted != null)
            {
                throw new SecretAccessDeniedException(
                    $"Something other than byo is answering on BYO's secrets pipe ({untrusted}). Nothing was sent to it.");
            }

            try
            {
                using var timeout = new CancellationTokenSource(RequestTimeout);
                PipeMessages.WriteAsync(pipe, request, timeout.Token).GetAwaiter().GetResult();
                return PipeMessages.ReadAsync(pipe, timeout.Token).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or JsonException or InvalidDataException)
            {
                throw new SecretAccessDeniedException($"BYO's secrets broker did not answer: {exception.Message}", exception);
            }
        }

        #endregion
    }
}
