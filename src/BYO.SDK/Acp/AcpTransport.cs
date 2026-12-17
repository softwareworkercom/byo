using ModelContextProtocol.Client;

namespace SoftwareWorker.BYO.SDK.Acp
{
    internal static class AcpTransport
    {
        public static StdioClientTransport Create(StdioClientTransportOptions options)
        {
            if (OperatingSystem.IsWindows()
                && !Path.GetFileName(options.Command).Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
            {
                // A non-quoted command prefix prevents cmd /c from stripping quotes around paths with spaces.
                options.Arguments = ["/d", "/v:off", "/c", "@", options.Command, .. options.Arguments ?? []];
                options.Command = "cmd.exe";
            }
            return new StdioClientTransport(options);
        }
    }
}
