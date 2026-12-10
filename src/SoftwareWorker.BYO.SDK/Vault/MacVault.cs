using System.Diagnostics;

namespace SoftwareWorker.BYO.SDK.Vault
{
    internal class MacVault : IVault
    {
        // errSecItemNotFound: "The specified item could not be found in the keychain."
        private const int ItemNotFoundExitCode = 44;

        public void SetSecret(string key, string secret)
        {
            Run($"add-generic-password -a \"app\" -s \"{key}\" -w \"{secret}\" -U");
        }

        public string? GetSecret(string key)
        {
            return RunOutput($"find-generic-password -a \"app\" -s \"{key}\" -w");
        }

        public void DeleteSecret(string key)
        {
            Run($"delete-generic-password -a \"app\" -s \"{key}\"");
        }

        private void Run(string args)
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = args,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            string error = p.StandardError.ReadToEnd();
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw Failure(p.ExitCode, error);
        }

        /// <summary>
        /// Returns what the command printed, or null when it reports that the keychain holds no such item.
        /// </summary>
        private string? RunOutput(string args)
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "security",
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            string output = p.StandardOutput.ReadToEnd();
            string error = p.StandardError.ReadToEnd();

            p.WaitForExit();

            if (p.ExitCode == ItemNotFoundExitCode)
                return null;

            if (p.ExitCode != 0)
                throw Failure(p.ExitCode, error);

            return output.Trim();
        }

        private static InvalidOperationException Failure(int exitCode, string error)
        {
            var detail = string.IsNullOrWhiteSpace(error) ? "no error message" : error.Trim();
            return new InvalidOperationException($"The security command failed with exit code {exitCode}: {detail}");
        }
    }
}