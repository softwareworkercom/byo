namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// A secret was asked for in a way BYO does not allow: its value was to be shown to an AI agent or a script, it was
    /// to go into a command that no person approved, or secrets are sealed and locked. The message says what a person
    /// can do about it.
    /// </summary>
    public class SecretAccessDeniedException : InvalidOperationException
    {
        public SecretAccessDeniedException(string message) : base(message)
        {
        }

        public SecretAccessDeniedException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
