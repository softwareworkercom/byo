using System.Diagnostics;

namespace SoftwareWorker.BYO.SDK.Vault
{
    internal class LinuxVault : IVault
    {
        private const int SecretNotFoundExitCode = 1;

        public void SetSecret(string key, string secret)
        {
            RunWithInput($"store --label=\"app\" service app key {key}", secret);
        }

        public string? GetSecret(string key)
        {
            return RunOutput($"lookup service app key {key}");
        }

        public void DeleteSecret(string key)
        {
            Run($"clear service app key {key}");
        }

        private void Run(string args)
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = args,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            string error = p.StandardError.ReadToEnd();
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw Failure(p.ExitCode, error);
        }

        private void RunWithInput(string args, string input)
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "secret-tool",
                    Arguments = args,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }
            };

            p.Start();
            p.StandardInput.Write(input);
            p.StandardInput.Close();

            string error = p.StandardError.ReadToEnd();
            p.WaitForExit();

            if (p.ExitCode != 0)
                throw Failure(p.ExitCode, error);
        }

        /// <summary>
        /// Returns what the command printed, or null when it reports that the keyring holds no such secret.
        /// </summary>
        private string? RunOutput(string args)
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            string output = p.StandardOutput.ReadToEnd();
            string error = p.StandardError.ReadToEnd();

            p.WaitForExit();

            // secret-tool exits with 1 and prints nothing when no secret matches; a keyring failure prints a message.
            if (p.ExitCode == SecretNotFoundExitCode && string.IsNullOrWhiteSpace(error))
                return null;

            if (p.ExitCode != 0)
                throw Failure(p.ExitCode, error);

            return output.Trim();
        }

        private static InvalidOperationException Failure(int exitCode, string error)
        {
            var detail = string.IsNullOrWhiteSpace(error) ? "no error message" : error.Trim();
            return new InvalidOperationException($"secret-tool failed with exit code {exitCode}: {detail}");
        }
    }
}