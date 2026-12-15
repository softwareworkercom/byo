using SoftwareWorker.BYO.SDK.Services;

namespace SoftwareWorker.BYO.Integrations.Helpers
{
    /// <summary>
    /// How a connector runs a call to its API. By default the call goes through <see cref="ResilienceService"/>: a
    /// transport failure is retried, and a call that still fails is written to the console and answered with
    /// <c>null</c>. A connector whose <c>ThrowOnError</c> is set runs the call once and lets its exception through
    /// (<see cref="SoftwareWorker.BYO.SDK.Http.ApiException"/> for an error response, with its status and body), and
    /// writes nothing: for a caller that reports the failure itself, or that prints only its own output.
    /// </summary>
    internal static class ConnectorCall
    {
        public static Task<T?> ExecuteAsync<T>(Func<Task<T>> action, bool throwOnError) where T : class
        {
            return throwOnError ? RunAsync(action) : ResilienceService.ExecuteWithResilienceAsync(action);
        }

        public static Task ExecuteAsync(Func<Task> action, bool throwOnError)
        {
            return throwOnError ? action() : ResilienceService.ExecuteWithResilienceAsync(action);
        }

        private static async Task<T?> RunAsync<T>(Func<Task<T>> action) where T : class
        {
            return await action();
        }
    }
}
