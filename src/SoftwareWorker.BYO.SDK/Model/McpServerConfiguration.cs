namespace SoftwareWorker.BYO.SDK.Model
{
    public enum McpTransportType
    {
        Stdio,
        Http,
        Sse
    }

    public sealed class McpServerConfiguration
    {
        public McpTransportType Type { get; set; } = McpTransportType.Stdio;
        public string? Command { get; set; }
        public List<string> Args { get; set; } = [];
        public string? WorkingDirectory { get; set; }
        public string? Url { get; set; }
        public Dictionary<string, string> Env { get; set; } = [];

        /// <summary>Maps child-process environment variable names to keys in Secrets.</summary>
        public Dictionary<string, string> EnvSecrets { get; set; } = [];

        /// <summary>Maps HTTP header names to Secrets keys holding the complete header value.</summary>
        public Dictionary<string, string> HeaderSecrets { get; set; } = [];
    }
}
