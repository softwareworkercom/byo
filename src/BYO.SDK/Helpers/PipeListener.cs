using System.IO.Pipes;

namespace SoftwareWorker.BYO.SDK.Helpers
{
    /// <summary>
    /// The server end of a named pipe that only the current user can open, taking one client at a time. It keeps
    /// working whatever a client does: one that connects and leaves before it is accepted, or drops its connection
    /// part way, leaves a pipe that cannot always be made ready again, and that pipe is then replaced.
    /// </summary>
    internal sealed class PipeListener(string name) : IAsyncDisposable
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

        private NamedPipeServerStream? _pipe;

        /// <summary>Creates the pipe, waiting while another process still holds the name.</summary>
        public async Task OpenAsync(CancellationToken cancellationToken)
        {
            while (_pipe == null)
            {
                try
                {
                    // The first instance only: nothing else may serve this name while this process does.
                    _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(RetryDelay, cancellationToken);
                }
            }
        }

        /// <summary>Waits for the next client and returns the pipe connected to it. Call <see cref="Release"/> when done.</summary>
        /// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
        public async Task<NamedPipeServerStream> AcceptAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                await OpenAsync(cancellationToken);
                try
                {
                    await _pipe!.WaitForConnectionAsync(cancellationToken);
                    return _pipe;
                }
                catch (IOException)
                {
                    // A client connected and left before it was accepted. The pipe now refuses everyone, and cannot
                    // be disconnected because it never counted as connected, so it is replaced.
                    await ReplaceAsync();
                }
            }
        }

        /// <summary>Ends the conversation with the current client, so the next one can connect.</summary>
        public void Release()
        {
            if (_pipe == null)
            {
                return;
            }

            try
            {
                _pipe.Disconnect();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // Not in a state that can be reset: the next client gets a new pipe.
                _pipe.Dispose();
                _pipe = null;
            }
        }

        private async Task ReplaceAsync()
        {
            if (_pipe != null)
            {
                await _pipe.DisposeAsync();
                _pipe = null;
            }
        }

        public ValueTask DisposeAsync() => new(ReplaceAsync());
    }
}
