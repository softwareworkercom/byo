using SoftwareWorker.BYO.Integrations.GitHub.GraphQL;
using SoftwareWorker.BYO.SDK.Http;

namespace SoftwareWorker.BYO.Integrations.GitHub
{
    /// <summary>
    /// https://docs.github.com/en/graphql
    /// </summary>
    public interface IGitHubGraphQLAPI
    {
        [Post("/graphql")]
        Task<GitHubGraphQLResult> Query([HeaderCollection] IDictionary<string, string> headers, [Body] GitHubGraphQLRequest request);
    }
}
