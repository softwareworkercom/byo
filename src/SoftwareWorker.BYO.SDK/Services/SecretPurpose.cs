namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Why a secret's value is wanted. BYO decides who may have the value from it: an AI agent can cause a secret to be
    /// used, but only a person can have one shown.
    /// </summary>
    public enum SecretPurpose
    {
        /// <summary>
        /// The caller consumes the value inside this process, for example to sign a request, and never prints it.
        /// This is what <see cref="SecretsService.Get(string)"/> and <see cref="SecretsService.GetList(string)"/> ask for.
        /// </summary>
        Use,

        /// <summary>
        /// The value is put into text that leaves BYO's hands: a shell command through a <c>{{Key}}</c> token, or the
        /// environment or headers of an MCP server. Allowed only for text that a person approved. BYO asks for it
        /// itself; it is not a purpose to pass to <see cref="SecretsService"/>.
        /// </summary>
        Inject,

        /// <summary>
        /// The value itself is shown or exported. It needs a person: a confirmation in an interactive terminal, or the
        /// passphrase when secrets are sealed. It is refused when an AI agent started this process.
        /// </summary>
        Reveal
    }
}
