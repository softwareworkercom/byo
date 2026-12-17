namespace SoftwareWorker.BYO.SDK.Vault
{
    /// <summary>
    /// The operating system's credential store. Every member throws when the store cannot be reached or refuses the
    /// operation; a secret that is simply absent is not an error.
    /// </summary>
    internal interface IVault
    {
        void SetSecret(string key, string secret);

        /// <summary>Returns the secret stored under <paramref name="key"/>, or null when the vault holds none.</summary>
        string? GetSecret(string key);

        void DeleteSecret(string key);
    }
}
