using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Integrations.GitHub.GraphQL;
using SoftwareWorker.BYO.Integrations.GitHub.Model;
using SoftwareWorker.BYO.Integrations.Helpers;
using SoftwareWorker.BYO.SDK.Http;

namespace SoftwareWorker.BYO.Integrations.GitHub
{
    public class GitHubConnector
    {
        private readonly IGitHubAPI _api;
        private readonly IGitHubGraphQLAPI _graphQL;
        private readonly Dictionary<string, string> _headers;

        public GitHubConnector(string token, bool isVerbose) : this(token, isVerbose, "https://api.github.com")
        {
        }

        /// <summary>
        /// Connects to the REST API at <paramref name="baseUrl"/>: <c>https://api.github.com</c>,
        /// or <c>https://host/api/v3</c> for GitHub Enterprise Server.
        /// </summary>
        public GitHubConnector(string token, bool isVerbose, string baseUrl)
        {
            _headers = new Dictionary<string, string> {
                                                            { "Authorization", $"Bearer {token}" },
                                                            { "User-Agent", $"EngMgrCli" } //https://docs.github.com/en/rest/overview/resources-in-the-rest-api#user-agent-required
                                                      };

            RestSettings settings = RestHelper.GetSettings(isVerbose, "GitHub");
            _api = RestService.For<IGitHubAPI>(baseUrl, settings);
            _graphQL = RestService.For<IGitHubGraphQLAPI>(GraphQLBaseUrl(baseUrl), settings);
        }

        /// <summary>
        /// What a failed call does. <c>false</c> (the default): a transport failure is retried, and a call that still
        /// fails is written to the console and answered with <c>null</c>. <c>true</c>: the call runs once and throws
        /// (<see cref="ApiException"/> for an error response, with its status and body), and nothing is written: for
        /// a caller that reports the failure itself, or that prints only its own output.
        /// </summary>
        public bool ThrowOnError { get; init; }

        private Task<T?> ExecuteAsync<T>(Func<Task<T>> action) where T : class
        {
            return ConnectorCall.ExecuteAsync(action, ThrowOnError);
        }

        private Task ExecuteAsync(Func<Task> action)
        {
            return ConnectorCall.ExecuteAsync(action, ThrowOnError);
        }

        /// <summary>
        /// The address the GraphQL endpoint (<c>/graphql</c>) hangs off: the REST address itself
        /// (<c>https://api.github.com</c>), or on GitHub Enterprise Server, where REST is <c>https://host/api/v3</c>
        /// and GraphQL is <c>https://host/api/graphql</c>, the REST address without <c>/v3</c>.
        /// </summary>
        internal static string GraphQLBaseUrl(string baseUrl)
        {
            var address = baseUrl.TrimEnd('/');
            return address.EndsWith("/api/v3", StringComparison.OrdinalIgnoreCase) ? address[..^"/v3".Length] : address;
        }

        public async Task<List<GitHubBranch>?> ListBranches(string organization, string repository)
        {
            return await ListAllPages(
                (perPage, page) => _api.ListBranchesPage(_headers, organization, repository, perPage, page));
        }

        /// <summary>
        /// Lists the commits of a branch, newest first. A null <paramref name="branchName"/> reads the repository's default branch.
        /// <paramref name="since"/> and <paramref name="until"/> bound the commit time; null leaves a side open.
        /// <paramref name="author"/> keeps the commits by that GitHub login (or email); null keeps any author.
        /// A commit whose email is not linked to an account can only be matched by that email.
        /// </summary>
        public async Task<List<GitHubRepositoryCommit>?> ListCommits(string organization, string repository, string? branchName, DateTimeOffset? since, DateTimeOffset? until, string? author = null)
        {
            var sinceValue = FormatTimestamp(since);
            var untilValue = FormatTimestamp(until);

            return await ListAllPages(
                (perPage, page) => _api.ListRepositoryCommitsPage(_headers, organization, repository, perPage, page, branchName, author, sinceValue, untilValue));
        }

        /// <summary>
        /// Lists pull requests of every state that were last updated at or after <paramref name="updatedSince"/>.
        /// </summary>
        /// <remarks>
        /// The list endpoint carries no diff statistics, merger or comment counts; call <see cref="GetPullRequest"/> for those.
        /// </remarks>
        public async Task<List<GitHubPullRequest>?> ListPullRequests(string organization, string repository, DateTimeOffset? updatedSince = null)
        {
            var pullRequests = new List<GitHubPullRequest>();
            var page = 1;
            const int perPage = 100;

            while (true)
            {
                var items = await ExecuteAsync(
                    async () => await _api.ListPullRequestsPage(_headers, organization, repository, perPage, page));

                if (items == null || items.Count == 0)
                {
                    break;
                }

                // Results are ordered by update time, newest first, so the first stale entry ends the listing.
                var current = updatedSince.HasValue
                    ? items.TakeWhile(item => item.updated_at >= updatedSince.Value.UtcDateTime).ToList()
                    : items;
                pullRequests.AddRange(current);

                if (current.Count < items.Count || items.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return pullRequests.Count > 0 ? pullRequests : null;
        }

        private static string? FormatTimestamp(DateTimeOffset? value)
        {
            return value?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        private async Task<List<T>?> ListAllPages<T>(Func<int, int, Task<List<T>>> getPage)
        {
            var all = new List<T>();
            var page = 1;
            const int perPage = 100;

            while (true)
            {
                var items = await ExecuteAsync(
                    async () => await getPage(perPage, page));

                if (items == null || items.Count == 0)
                {
                    break;
                }

                all.AddRange(items);

                if (items.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return all.Count > 0 ? all : null;
        }

        public async Task<GitHubBranch?> GetBranch(string organization, string repository, string jiraIssueId)
        {
            return await ExecuteAsync(
                async () => await _api.GetBranch(_headers, organization, repository, jiraIssueId));
        }

        public async Task<List<GitHubCommit>?> GetCommits(string organization, string repository, string branchName)
        {
            var allCommits = new List<GitHubCommit>();
            var page = 1;
            var perPage = 100;

            while (true)
            {
                var commits = await ExecuteAsync(
                    async () => await _api.GetCommitsPage(_headers, organization, repository, branchName, perPage, page));

                if (commits == null || commits.Count == 0)
                {
                    break;
                }

                allCommits.AddRange(commits);

                if (commits.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return allCommits.Count > 0 ? allCommits : null;
        }

        public async Task<List<GitHubPullRequest>?> SearchPullRequests(string organization, string query)
        {
            var result = await ExecuteAsync(
                async () => await _api.SearchPullRequests(_headers, organization, query));
            return result?.items.ToList();
        }

        public async Task<GitHubRepository?> GetRepository(string organization, string repository)
        {
            return await ExecuteAsync(
                async () => await _api.GetRepository(_headers, organization, repository));
        }

        public async Task<List<GitHubRepository>?> ListRepositories(string organization)
        {
            var allRepositories = new List<GitHubRepository>();
            var page = 1;
            var perPage = 100;

            while (true)
            {
                var repositories = await ExecuteAsync(
                    async () => await _api.ListRepositoriesPage(_headers, organization, perPage, page));

                if (repositories == null || repositories.Count == 0)
                {
                    break;
                }

                allRepositories.AddRange(repositories);

                if (repositories.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return allRepositories.Count > 0 ? allRepositories : null;
        }

        public async Task<GitHubPullRequest?> GetPullRequest(string organization, string repository, int pullNumber)
        {
            return await ExecuteAsync(
                async () => await _api.GetPullRequest(_headers, organization, repository, pullNumber));
        }

        public async Task<GitHubPullRequest?> CreatePullRequest(string organization, string repository, string title, string body, string head, string baseRef)
        {
            var request = new GitHubPullRequestCreateRequest
            {
                Title = title,
                Body = body,
                Head = head,
                Base = baseRef
            };
            return await ExecuteAsync(
                async () => await _api.CreatePullRequest(_headers, organization, repository, request));
        }

        public async Task<GitHubPullRequest?> UpdatePullRequest(string organization, string repository, int pullNumber, string title, string body)
        {
            var request = new GitHubPullRequestCreateRequest
            {
                Title = title,
                Body = body
            };
            return await ExecuteAsync(
                async () => await _api.UpdatePullRequest(_headers, organization, repository, pullNumber, request));
        }

        public async Task<bool> MergePullRequest(string organization, string repository, int pullNumber)
        {
            try
            {
                await ExecuteAsync(
                    async () =>
                    {
                        await _api.MergePullRequest(_headers, organization, repository, pullNumber);
                        return new object();
                    });
                return true;
            }
            catch (Exception) when (!ThrowOnError)
            {
                return false;
            }
        }

        public async Task<GitHubIssue?> GetIssue(string organization, string repository, int issueNumber)
        {
            return await ExecuteAsync(
                async () => await _api.GetIssue(_headers, organization, repository, issueNumber));
        }

        public async Task<List<GitHubIssue>?> ListIssues(string organization, string repository)
        {
            var allIssues = new List<GitHubIssue>();
            var page = 1;
            var perPage = 100;

            while (true)
            {
                var issues = await ExecuteAsync(
                    async () => await _api.ListIssuesPage(_headers, organization, repository, perPage, page));

                if (issues == null || issues.Count == 0)
                {
                    break;
                }

                allIssues.AddRange(issues);

                if (issues.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return allIssues.Count > 0 ? allIssues : null;
        }

        public async Task<GitHubIssue?> CreateIssue(string organization, string repository, string title, string body, string[]? assignees = null, string[]? labels = null)
        {
            var request = new GitHubIssueCreateRequest
            {
                Title = title,
                Body = body,
                Assignees = assignees,
                Labels = labels
            };
            return await ExecuteAsync(
                async () => await _api.CreateIssue(_headers, organization, repository, request));
        }

        public async Task<GitHubIssue?> UpdateIssue(string organization, string repository, int issueNumber, string title, string body)
        {
            var request = new GitHubIssueCreateRequest
            {
                Title = title,
                Body = body
            };
            return await ExecuteAsync(
                async () => await _api.UpdateIssue(_headers, organization, repository, issueNumber, request));
        }

        /// <summary>
        /// Creates an issue from a request, for what the other overload does not take: an issue type, or no
        /// description at all (a null <see cref="GitHubIssueCreateRequest.Body"/>).
        /// </summary>
        public async Task<GitHubIssue?> CreateIssue(string organization, string repository, GitHubIssueCreateRequest request)
        {
            return await ExecuteAsync(
                async () => await _api.CreateIssue(_headers, organization, repository, request));
        }

        /// <summary>Changes only what the request sets; the rest of the issue stays as it is.</summary>
        public async Task<GitHubIssue?> UpdateIssue(string organization, string repository, int issueNumber, GitHubIssueUpdateRequest request)
        {
            return await ExecuteAsync(
                async () => await _api.UpdateIssue(_headers, organization, repository, issueNumber, request));
        }

        /// <summary>Adds a comment (Markdown) to an issue or a pull request and returns it as GitHub stored it.</summary>
        public async Task<GitHubIssueComment?> CreateIssueComment(string organization, string repository, int issueNumber, string body)
        {
            var request = new GitHubIssueCommentRequest { Body = body };
            return await ExecuteAsync(
                async () => await _api.CreateIssueComment(_headers, organization, repository, issueNumber, request));
        }

        /// <summary>Adds labels to the ones the issue already carries, and returns all of them.</summary>
        public async Task<List<GitHubLabel>?> AddIssueLabels(string organization, string repository, int issueNumber, IEnumerable<string> labels)
        {
            var request = new GitHubIssueLabelsRequest { Labels = labels.ToArray() };
            return await ExecuteAsync(
                async () => await _api.AddIssueLabels(_headers, organization, repository, issueNumber, request));
        }

        /// <summary>Takes one label off an issue. GitHub answers 404 when the issue does not carry it.</summary>
        public async Task RemoveIssueLabel(string organization, string repository, int issueNumber, string label)
        {
            await ExecuteAsync(
                async () => { await _api.RemoveIssueLabel(_headers, organization, repository, issueNumber, label); });
        }

        /// <summary>
        /// Puts an issue under a parent issue (sub-issues) and returns the parent. <paramref name="subIssueId"/> is the
        /// child's <see cref="GitHubIssue.Id"/>, not its number.
        /// </summary>
        public async Task<GitHubIssue?> AddSubIssue(string organization, string repository, int issueNumber, long subIssueId)
        {
            var request = new GitHubSubIssueRequest { SubIssueId = subIssueId };
            return await ExecuteAsync(
                async () => await _api.AddSubIssue(_headers, organization, repository, issueNumber, request));
        }

        /// <summary>
        /// Runs a GraphQL query or mutation (https://docs.github.com/en/graphql), for what the REST API does not
        /// reach, such as Projects. <paramref name="variables"/> holds the values of the query's variables by name.
        /// The answer's data has the shape the query asked for. GitHub answers 200 even when part of the query failed,
        /// so check <see cref="GitHubGraphQLResult.Errors"/>.
        /// </summary>
        public async Task<GitHubGraphQLResult?> QueryGraphQL(string query, object? variables = null)
        {
            var request = new GitHubGraphQLRequest { Query = query, Variables = variables };
            return await ExecuteAsync(
                async () => await _graphQL.Query(_headers, request));
        }

        public async Task<List<GitHubRelease>?> ListReleases(string organization, string repository)
        {
            var allReleases = new List<GitHubRelease>();
            var page = 1;
            var perPage = 100;

            while (true)
            {
                var releases = await ExecuteAsync(
                    async () => await _api.ListReleasesPage(_headers, organization, repository, perPage, page));

                if (releases == null || releases.Count == 0)
                {
                    break;
                }

                allReleases.AddRange(releases);

                if (releases.Count < perPage)
                {
                    break;
                }

                page++;
            }

            return allReleases.Count > 0 ? allReleases : null;
        }

        public async Task<GitHubWorkflowRuns?> ListWorkflowRuns(string organization, string repository)
        {
            return await ExecuteAsync(
                async () => await _api.ListWorkflowRuns(_headers, organization, repository));
        }

        public async Task<GitHubWorkflowRun?> GetWorkflowRun(string organization, string repository, long runId)
        {
            return await ExecuteAsync(
                async () => await _api.GetWorkflowRun(_headers, organization, repository, runId));
        }
    }
}
