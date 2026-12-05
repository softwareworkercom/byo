using SoftwareWorker.BYO.Integrations.GitHub;
using SoftwareWorker.BYO.Tests.Support;

namespace SoftwareWorker.BYO.Tests;

public sealed class GitHubConnectorTests
{
    private static GitHubConnector CreateConnector(LocalHttpServer server) => new("token", isVerbose: false, server.BaseUrl);

    private static string Branches(int from, int count) =>
        string.Join(",", Enumerable.Range(from, count).Select(index =>
            $$$"""{"name":"branch-{{{index}}}","protected":{{{(index == 1 ? "true" : "false")}}},"commit":{"sha":"sha-{{{index}}}","url":"https://example.test/c/{{{index}}}"}}"""));

    [Fact]
    public async Task ListBranches_ShouldFollowPaginationAndReadProtection()
    {
        using var server = new LocalHttpServer(request => request.PathAndQuery switch
        {
            "/repos/acme/api/branches?per_page=100&page=1" => LocalHttpResponse.Json($"[{Branches(1, 100)}]"),
            "/repos/acme/api/branches?per_page=100&page=2" => LocalHttpResponse.Json($"[{Branches(101, 2)}]"),
            _ => LocalHttpResponse.NotFound()
        });

        var branches = await CreateConnector(server).ListBranches("acme", "api");

        Assert.NotNull(branches);
        Assert.Equal(102, branches.Count);
        Assert.Equal("branch-102", branches[^1].name);
        Assert.Equal("sha-102", branches[^1].commit.sha);
        Assert.True(branches[0].IsProtected);
        Assert.False(branches[1].IsProtected);
        Assert.Equal(2, server.Requests.Count);
        Assert.All(server.Requests, request => Assert.Equal("Bearer token", request.Authorization));
    }

    [Fact]
    public async Task ListBranches_ShouldReturnNullWhenTheRepositoryHasNoBranches()
    {
        using var server = new LocalHttpServer(_ => LocalHttpResponse.Json("[]"));

        Assert.Null(await CreateConnector(server).ListBranches("acme", "empty"));
    }

    [Fact]
    public async Task ListCommits_ShouldSendTheBranchAndWindowAndKeepTheGitHubAccount()
    {
        using var server = new LocalHttpServer(request => request.PathAndQuery.StartsWith("/repos/acme/api/commits?")
            ? LocalHttpResponse.Json("""
                [{"sha":"abc","html_url":"https://github.com/acme/api/commit/abc",
                  "commit":{"message":"ABC-1 Fix login","author":{"name":"Dev One","email":"dev@example.test","date":"2024-03-02T10:00:00Z"},
                            "committer":{"name":"GitHub","email":"noreply@github.com","date":"2024-03-02T10:05:00Z"}},
                  "author":{"login":"dev1","id":7},"committer":null,
                  "parents":[{"sha":"p1"},{"sha":"p2"}]}]
                """)
            : LocalHttpResponse.NotFound());

        var commits = await CreateConnector(server).ListCommits(
            "acme", "api", "feature/login",
            new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.FromHours(10)),
            new DateTimeOffset(2024, 3, 31, 23, 59, 59, TimeSpan.Zero));

        var commit = Assert.Single(commits!);
        Assert.Equal("abc", commit.Sha);
        Assert.Equal("dev1", commit.Author?.login);
        Assert.Null(commit.Committer);
        Assert.Equal("ABC-1 Fix login", commit.GitCommit?.message);
        Assert.Equal("dev@example.test", commit.GitCommit?.author.email);
        Assert.Equal(new DateTime(2024, 3, 2, 10, 5, 0, DateTimeKind.Utc), commit.GitCommit?.committer.date.ToUniversalTime());
        Assert.Equal(["p1", "p2"], commit.Parents.Select(parent => parent.sha));

        // The window is sent in UTC, and the branch name is escaped as a single value.
        Assert.Equal(
            "/repos/acme/api/commits?per_page=100&page=1&sha=feature%2Flogin&since=2024-02-29T14%3A00%3A00Z&until=2024-03-31T23%3A59%3A59Z",
            server.LastRequest.PathAndQuery);
    }

    [Fact]
    public async Task ListCommits_ShouldAskGitHubForTheCommitsOfOneAuthor()
    {
        using var server = new LocalHttpServer(_ => LocalHttpResponse.Json("""[{"sha":"abc","author":{"login":"dev1","id":7},"parents":[]}]"""));

        var commits = await CreateConnector(server).ListCommits(
            "acme", "api", "main",
            new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2024, 3, 31, 0, 0, 0, TimeSpan.Zero),
            author: "dev1");

        Assert.Equal("dev1", Assert.Single(commits!).Author?.login);
        Assert.Equal(
            "/repos/acme/api/commits?per_page=100&page=1&sha=main&author=dev1&since=2024-03-01T00%3A00%3A00Z&until=2024-03-31T00%3A00%3A00Z",
            server.LastRequest.PathAndQuery);
    }

    [Fact]
    public async Task ListCommits_ShouldOmitUnsetFilters()
    {
        using var server = new LocalHttpServer(_ => LocalHttpResponse.Json("""[{"sha":"abc","parents":[]}]"""));

        await CreateConnector(server).ListCommits("acme", "api", null, null, null);

        Assert.Equal("/repos/acme/api/commits?per_page=100&page=1", server.LastRequest.PathAndQuery);
    }

    [Fact]
    public async Task ListPullRequests_ShouldStopAtTheFirstPullRequestOlderThanTheWindow()
    {
        using var server = new LocalHttpServer(request => request.PathAndQuery switch
        {
            "/repos/acme/api/pulls?state=all&sort=updated&direction=desc&per_page=100&page=1" => LocalHttpResponse.Json($"[{PullRequests(from: 1, count: 100, updated: "2024-03-10T00:00:00Z")}]"),
            "/repos/acme/api/pulls?state=all&sort=updated&direction=desc&per_page=100&page=2" => LocalHttpResponse.Json($"""
                [{PullRequests(from: 101, count: 1, updated: "2024-03-05T00:00:00Z")},
                 {PullRequests(from: 102, count: 1, updated: "2024-02-01T00:00:00Z")}]
                """),
            _ => LocalHttpResponse.NotFound()
        });

        var pullRequests = await CreateConnector(server).ListPullRequests("acme", "api", new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.NotNull(pullRequests);
        Assert.Equal(101, pullRequests.Count);
        Assert.Equal(101, pullRequests[^1].number);
        // The stale entry ended the listing, so no third page was requested.
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task ListPullRequests_ShouldReadMergeStateBranchesAndReviewers()
    {
        using var server = new LocalHttpServer(_ => LocalHttpResponse.Json("""
            [{"number":42,"title":"ABC-1 Fix login","state":"closed","draft":false,"html_url":"https://github.com/acme/api/pull/42",
              "created_at":"2024-03-01T01:00:00Z","updated_at":"2024-03-03T01:00:00Z",
              "closed_at":"2024-03-03T01:00:00Z","merged_at":"2024-03-03T01:00:00Z","merge_commit_sha":"mc1",
              "user":{"login":"dev1","id":7},
              "labels":[{"name":"bug"}],
              "requested_reviewers":[{"login":"rev1","id":9}],
              "head":{"label":"acme:feature/login","ref":"feature/login","sha":"h1"},
              "base":{"label":"acme:main","ref":"main","sha":"b1"}}]
            """));

        var pullRequest = Assert.Single((await CreateConnector(server).ListPullRequests("acme", "api"))!);

        Assert.Equal(42, pullRequest.number);
        Assert.Equal("dev1", pullRequest.user.login);
        // The shared JSON converter yields local-kind values; compare the instant.
        Assert.Equal(new DateTime(2024, 3, 3, 1, 0, 0, DateTimeKind.Utc), pullRequest.MergedAt?.ToUniversalTime());
        Assert.Equal("mc1", pullRequest.MergeCommitSha);
        Assert.Equal("feature/login", pullRequest.Head?.Ref);
        Assert.Equal("main", pullRequest.Base?.Ref);
        Assert.Equal("rev1", Assert.Single(pullRequest.RequestedReviewers).login);
        // Diff statistics only come from the single pull request endpoint.
        Assert.Null(pullRequest.Additions);
    }

    [Fact]
    public async Task GetPullRequest_ShouldReadDiffStatisticsAndTheMerger()
    {
        using var server = new LocalHttpServer(request => request.PathAndQuery == "/repos/acme/api/pulls/42"
            ? LocalHttpResponse.Json("""
                {"number":42,"title":"t","state":"closed","merged":true,"merged_by":{"login":"lead","id":3},
                 "additions":120,"deletions":30,"changed_files":6,"commits":4,"comments":2,"review_comments":5,
                 "created_at":"2024-03-01T01:00:00Z","updated_at":"2024-03-03T01:00:00Z"}
                """)
            : LocalHttpResponse.NotFound());

        var pullRequest = await CreateConnector(server).GetPullRequest("acme", "api", 42);

        Assert.NotNull(pullRequest);
        Assert.True(pullRequest.Merged);
        Assert.Equal("lead", pullRequest.MergedBy?.login);
        Assert.Equal(120, pullRequest.Additions);
        Assert.Equal(30, pullRequest.Deletions);
        Assert.Equal(6, pullRequest.ChangedFiles);
        Assert.Equal(4, pullRequest.CommitCount);
        Assert.Equal(2, pullRequest.comments);
        Assert.Equal(5, pullRequest.ReviewComments);
    }

    private static string PullRequests(int from, int count, string updated) =>
        string.Join(",", Enumerable.Range(from, count).Select(number =>
            $$"""{"number":{{number}},"title":"PR {{number}}","state":"open","created_at":"2024-01-01T00:00:00Z","updated_at":"{{updated}}"}"""));
}
