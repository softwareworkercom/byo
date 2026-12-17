using SoftwareWorker.BYO.Integrations.GitHub.Model;
using SoftwareWorker.BYO.SDK.Http;

namespace SoftwareWorker.BYO.Integrations.GitHub
{
    /// <summary>
    /// https://docs.github.com/en/rest
    /// </summary>
    public interface IGitHubAPI
    {
        [Get("/repos/{organization}/{repository}/branches/{branchName}")]
        Task<GitHubBranch> GetBranch([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("branchName")] string branchName);

        [Get("/repos/{organization}/{repository}/commits?sha={branchName}&per_page={perPage}&page={page}")]
        Task<List<GitHubCommit>> GetCommitsPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("branchName")] string branchName, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        [Get("/repos/{organization}/{repository}/branches?per_page={perPage}&page={page}")]
        Task<List<GitHubBranch>> ListBranchesPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        /// <summary>
        /// Lists commits, newest first. <c>branchName</c> is a branch or SHA (null: the default branch);
        /// <c>author</c> is a GitHub login or email (null: any author);
        /// <c>since</c> and <c>until</c> are ISO 8601 timestamps (null: unbounded).
        /// </summary>
        [Get("/repos/{organization}/{repository}/commits?per_page={perPage}&page={page}")]
        Task<List<GitHubRepositoryCommit>> ListRepositoryCommitsPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page, [Query, AliasAs("sha")] string? branchName, [Query] string? author, [Query] string? since, [Query] string? until);

        /// <summary>Lists pull requests of every state, most recently updated first.</summary>
        [Get("/repos/{organization}/{repository}/pulls?state=all&sort=updated&direction=desc&per_page={perPage}&page={page}")]
        Task<List<GitHubPullRequest>> ListPullRequestsPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        [Get("/search/issues?q=org:{organization}+is:pr+in:title,body+{query}")]
        Task<GitHubPullRequests> SearchPullRequests([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("query")] string query);

        [Get("/repos/{organization}/{repository}")]
        Task<GitHubRepository> GetRepository([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository);

        [Get("/orgs/{organization}/repos?per_page={perPage}&page={page}")]
        Task<List<GitHubRepository>> ListRepositoriesPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        [Get("/repos/{organization}/{repository}/pulls/{pullNumber}")]
        Task<GitHubPullRequest> GetPullRequest([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("pullNumber")] int pullNumber);

        [Post("/repos/{organization}/{repository}/pulls")]
        Task<GitHubPullRequest> CreatePullRequest([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [Body] GitHubPullRequestCreateRequest request);

        [Patch("/repos/{organization}/{repository}/pulls/{pullNumber}")]
        Task<GitHubPullRequest> UpdatePullRequest([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("pullNumber")] int pullNumber, [Body] GitHubPullRequestCreateRequest request);

        [Put("/repos/{organization}/{repository}/pulls/{pullNumber}/merge")]
        Task MergePullRequest([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("pullNumber")] int pullNumber);

        [Get("/repos/{organization}/{repository}/issues/{issueNumber}")]
        Task<GitHubIssue> GetIssue([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber);

        [Get("/repos/{organization}/{repository}/issues?per_page={perPage}&page={page}")]
        Task<List<GitHubIssue>> ListIssuesPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        [Post("/repos/{organization}/{repository}/issues")]
        Task<GitHubIssue> CreateIssue([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [Body] GitHubIssueCreateRequest request);

        [Patch("/repos/{organization}/{repository}/issues/{issueNumber}")]
        Task<GitHubIssue> UpdateIssue([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [Body] GitHubIssueCreateRequest request);

        /// <summary>Changes only what the request sets; the rest of the issue stays as it is.</summary>
        [Patch("/repos/{organization}/{repository}/issues/{issueNumber}")]
        Task<GitHubIssue> UpdateIssue([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [Body] GitHubIssueUpdateRequest request);

        [Post("/repos/{organization}/{repository}/issues/{issueNumber}/comments")]
        Task<GitHubIssueComment> CreateIssueComment([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [Body] GitHubIssueCommentRequest request);

        /// <summary>Adds labels to the ones the issue already carries, and answers all of them.</summary>
        [Post("/repos/{organization}/{repository}/issues/{issueNumber}/labels")]
        Task<List<GitHubLabel>> AddIssueLabels([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [Body] GitHubIssueLabelsRequest request);

        [Delete("/repos/{organization}/{repository}/issues/{issueNumber}/labels/{label}")]
        Task RemoveIssueLabel([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [AliasAs("label")] string label);

        /// <summary>Puts an issue under a parent issue, and answers the parent.</summary>
        [Post("/repos/{organization}/{repository}/issues/{issueNumber}/sub_issues")]
        Task<GitHubIssue> AddSubIssue([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("issueNumber")] int issueNumber, [Body] GitHubSubIssueRequest request);

        [Get("/repos/{organization}/{repository}/releases?per_page={perPage}&page={page}")]
        Task<List<GitHubRelease>> ListReleasesPage([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("perPage")] int perPage, [AliasAs("page")] int page);

        [Get("/repos/{organization}/{repository}/actions/runs")]
        Task<GitHubWorkflowRuns> ListWorkflowRuns([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository);

        [Get("/repos/{organization}/{repository}/actions/runs/{runId}")]
        Task<GitHubWorkflowRun> GetWorkflowRun([HeaderCollection] IDictionary<string, string> headers, [AliasAs("organization")] string organization, [AliasAs("repository")] string repository, [AliasAs("runId")] long runId);
    }
}
