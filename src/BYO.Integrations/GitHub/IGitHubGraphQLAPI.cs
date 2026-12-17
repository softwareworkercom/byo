using BYO.Integrations.GitHub.GraphQL;
using BYO.SDK.Http;

namespace BYO.Integrations.GitHub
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
