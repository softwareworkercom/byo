using System.Runtime.InteropServices;

namespace SoftwareWorker.BYO.SDK.Vault
{
    internal sealed class VaultProvider
    {
        private static readonly Lazy<IVault> _platform =
            new Lazy<IVault>(CreateVault, isThreadSafe: true);

        private static volatile IVault? _replacement;

        private VaultProvider() { }

        /// <summary>The vault in use: the operating system's, unless <see cref="Use"/> replaced it.</summary>
        public static IVault Instance => _replacement ?? _platform.Value;

        /// <summary>The operating system's vault on this platform.</summary>
        internal static IVault Platform => _platform.Value;

        /// <summary>
        /// Replaces the vault, or restores the operating system's when <paramref name="vault"/> is null. Tests use it to
        /// run where no credential store is reachable, such as a CI runner without a keyring.
        /// </summary>
        internal static void Use(IVault? vault) => _replacement = vault;

        private static IVault CreateVault()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return new WindowsVault();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return new MacVault();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                return new LinuxVault();

            throw new PlatformNotSupportedException("Unsupported OS");
        }
    }
}
