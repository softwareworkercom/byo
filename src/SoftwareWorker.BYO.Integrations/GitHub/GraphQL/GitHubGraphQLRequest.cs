namespace SoftwareWorker.BYO.Integrations.GitHub.GraphQL
{
    public class GitHubGraphQLRequest
    {
        public string Query { get; set; }

        /// <summary>The values of the query's variables (<c>$owner</c>, <c>$number</c>), by their names; null for none.</summary>
        public object? Variables { get; set; }
    }
}