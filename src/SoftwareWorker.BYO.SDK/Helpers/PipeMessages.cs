using System.Text;
using System.Text.Json.Nodes;

namespace SoftwareWorker.BYO.SDK.Helpers
{
    /// <summary>
    /// The messages BYO's own processes exchange over a named pipe: one JSON object per line, in each direction.
    /// </summary>
    internal static class PipeMessages
    {
        private const int MaximumLength = 8 * 1024 * 1024;

        public static async Task WriteAsync(Stream stream, JsonObject message, CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }

        /// <exception cref="InvalidDataException">The connection closed early, or the message is too long or not a JSON object.</exception>
        public static async Task<JsonObject> ReadAsync(Stream stream, CancellationToken cancellationToken)
        {
            using var message = new MemoryStream();
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    throw new InvalidDataException("The connection closed before a whole message arrived.");
                }

                var end = Array.IndexOf(buffer, (byte)'\n', 0, read);
                message.Write(buffer, 0, end < 0 ? read : end);
                if (end >= 0)
                {
                    break;
                }

                if (message.Length > MaximumLength)
                {
                    throw new InvalidDataException("The message is too long.");
                }
            }

            return JsonNode.Parse(message.ToArray()) as JsonObject ?? throw new InvalidDataException("The message is not a JSON object.");
        }
    }
}
