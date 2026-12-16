using SoftwareWorker.BYO.SDK.Services;
using Spectre.Console;

namespace SoftwareWorker.BYO.SDK.Secrets
{
    /// <summary>A text waiting for a person to approve it to receive secrets.</summary>
    /// <param name="Text">The exact text that is approved.</param>
    /// <param name="Label">What the text is, such as "Command 'Deploy'".</param>
    /// <param name="Secrets">The secrets it can receive.</param>
    internal sealed record PendingApproval(string Text, string Label, IReadOnlyCollection<string> Secrets);

    /// <summary>
    /// The one place that decides who may have a secret's value, by what it is wanted for (<see cref="SecretPurpose"/>).
    /// Each method returns the keyring to decrypt with, or throws <see cref="SecretAccessDeniedException"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>Use: any caller, through the keyring secrets are stored under. Sealed secrets must be unlocked.</item>
    /// <item>Inject: only into text a person approved. A person at a terminal can approve it on the spot.</item>
    /// <item>Reveal: only for a person, and never when an AI agent started this process.</item>
    /// </list>
    /// A person is someone who confirms in an interactive terminal or, once secrets are sealed, someone who knows the
    /// passphrase. Only the second is something an agent that runs as the same user cannot do.
    /// </remarks>
    internal static class SecretAccessPolicy
    {
        private const int PassphraseAttempts = 3;

        /// <summary>The keyring for a caller that consumes a secret inside this process.</summary>
        public static SecretKeyring ForUse() => SecretKeyring.Current;

        /// <summary>The keyring for showing or exporting secret values, after a person agreed.</summary>
        /// <param name="action">What will be done, to complete "BYO will not ...", such as "show the secret 'Demo:Key'".</param>
        public static SecretKeyring ForReveal(string action)
        {
            DenyAgents($"Secret values are not available to AI agents, so BYO will not {action}. Use the secret through a saved command, a plugin command or an MCP server instead.");
            if (SecretSeal.Exists)
            {
                return OpenSeal(action);
            }

            if (!UserInterfaceService.IsInteractive)
            {
                throw new SecretAccessDeniedException(
                    $"BYO will not {action} for a script: showing or exporting secret values needs a person at an interactive terminal. Scripts and agents can use secrets, not read them.");
            }

            if (!UserInterfaceService.Confirm($"{Markup.Escape(Capitalize(action))}?", defaultValue: false))
            {
                throw new SecretAccessDeniedException("Cancelled: no secret value was shown.");
            }

            return VaultKeyring.Instance;
        }

        /// <summary>
        /// The keyring for putting secrets into <paramref name="text"/>. The text must be approved; a person at an
        /// interactive terminal is asked to approve it now, and anyone else is refused.
        /// </summary>
        /// <param name="label">What the text is, such as "Command 'Deploy'".</param>
        /// <param name="secrets">The secrets the text can receive; found from its tokens when null.</param>
        public static SecretKeyring ForInjection(string text, string label, IReadOnlyCollection<string>? secrets = null)
        {
            var keyring = SecretKeyring.Current;
            if (SecretApprovals.IsApproved(text, keyring))
            {
                return keyring;
            }

            secrets ??= SecretApprovals.FindSecrets(text);
            var problem = $"{label} uses {Describe(secrets)}, and no person has approved that";
            DenyAgents($"{problem}. AI agents cannot approve the use of secrets: ask a person to run 'byo configuration secrets approve' in their own terminal.");
            if (!UserInterfaceService.IsInteractive)
            {
                throw new SecretAccessDeniedException($"{problem}. A person must approve it once in a terminal with 'byo configuration secrets approve'.");
            }

            return Approve([new PendingApproval(text, label, secrets)]);
        }

        /// <summary>
        /// Shows <paramref name="pending"/> to the person at the terminal and records their approval of each text.
        /// Returns the keyring they opened, which can decrypt even while sealed secrets are locked.
        /// </summary>
        public static SecretKeyring Approve(IReadOnlyList<PendingApproval> pending)
        {
            DenyAgents("AI agents cannot approve the use of secrets: a person must run 'byo configuration secrets approve' in their own terminal.");
            foreach (var item in pending)
            {
                UserInterfaceService.ShowWarning($"{item.Label} uses {Describe(item.Secrets)}:");
                UserInterfaceService.WriteLine(item.Text);
                UserInterfaceService.WriteLine();
            }

            var subject = pending.Count == 1 ? "this use of secrets" : $"these {pending.Count} uses of secrets";
            SecretKeyring signer;
            if (SecretSeal.Exists)
            {
                signer = OpenSeal($"approve {subject}");
            }
            else
            {
                if (!UserInterfaceService.IsInteractive)
                {
                    throw new SecretAccessDeniedException("Approving the use of secrets needs a person at an interactive terminal.");
                }

                if (!UserInterfaceService.Confirm($"Approve {subject}? Whatever is shown above will receive the secret values.", defaultValue: false))
                {
                    throw new SecretAccessDeniedException("Cancelled: nothing was approved.");
                }

                signer = VaultKeyring.Instance;
            }

            foreach (var item in pending)
            {
                SecretApprovals.Add(item.Text, item.Label, item.Secrets, signer);
            }

            return signer;
        }

        /// <summary>
        /// When secrets are sealed, makes sure a person is asking before something that widens who can use them, such
        /// as installing a plugin. Does nothing while secrets are not sealed, because nothing is protected yet.
        /// </summary>
        /// <param name="action">What will be done, to complete "Passphrase to ...".</param>
        public static void RequirePerson(string action)
        {
            if (!SecretSeal.Exists)
            {
                return;
            }

            DenyAgents($"Secrets are sealed, so only a person can {action}.");
            OpenSeal(action);
        }

        /// <summary>
        /// Opens the seal with the passphrase: asked for in a terminal, or read from standard input in a script.
        /// Knowing the passphrase is what shows a person is asking.
        /// </summary>
        /// <param name="action">What the passphrase is for, to complete "Passphrase to ...".</param>
        public static PrivateKeyKeyring OpenSeal(string action)
        {
            DenyAgents($"Only a person can {action}.");
            var seal = SecretSeal.Load();
            if (!UserInterfaceService.IsInteractive)
            {
                var line = Console.In.ReadLine();
                if (string.IsNullOrEmpty(line))
                {
                    throw new SecretAccessDeniedException(
                        $"Secrets are sealed, so BYO needs their passphrase to {action}. A terminal asks for it; a script sends it on standard input.");
                }

                return new PrivateKeyKeyring(seal.Open(line));
            }

            for (var attempt = 1; ; attempt++)
            {
                var passphrase = UserInterfaceService.AskSecret($"Passphrase to {action}");
                try
                {
                    return new PrivateKeyKeyring(seal.Open(passphrase));
                }
                catch (SecretAccessDeniedException) when (attempt < PassphraseAttempts)
                {
                    UserInterfaceService.ShowError("The passphrase is not correct. Try again.");
                }
            }
        }

        /// <summary>Refuses, with <paramref name="message"/>, when an AI agent started this process.</summary>
        public static void DenyAgents(string message)
        {
            if (AgentContext.Marker is { } marker)
            {
                throw new SecretAccessDeniedException($"{message} (An AI agent started this byo: {marker} is set.)");
            }
        }

        private static string Describe(IReadOnlyCollection<string> secrets) => secrets.Count switch
        {
            0 => "secrets",
            1 => $"the secret '{secrets.First()}'",
            _ => $"the secrets {string.Join(", ", secrets.Select(secret => $"'{secret}'"))}"
        };

        private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
