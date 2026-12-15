using SoftwareWorker.BYO.Integrations.GitHub;
using SoftwareWorker.BYO.Integrations.GitHub.Model;
using SoftwareWorker.BYO.SDK.Http;
using SoftwareWorker.BYO.Tests.Support;
using System.Net;
using System.Text.Json;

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

    [Fact]
    public async Task Issues_ShouldBeCreatedChangedLabelledLinkedAndCommented()
    {
        using var server = new LocalHttpServer(request => (request.Method, request.PathAndQuery) switch
        {
            ("POST", "/repos/acme/api/issues") => new LocalHttpResponse(201, """{"id":3000000043,"node_id":"I_43","number":43,"title":"New","html_url":"https://github.com/acme/api/issues/43"}"""),
            ("PATCH", "/repos/acme/api/issues/43") => LocalHttpResponse.Json("""{"id":3000000043,"node_id":"I_43","number":43,"title":"New"}"""),
            ("POST", "/repos/acme/api/issues/43/labels") => LocalHttpResponse.Json("""[{"id":1,"name":"bug","color":"d73a4a","description":null}]"""),
            ("DELETE", "/repos/acme/api/issues/43/labels/needs%20triage") => LocalHttpResponse.Json("[]"),
            ("POST", "/repos/acme/api/issues/1/sub_issues") => new LocalHttpResponse(201, """{"id":3000000001,"number":1}"""),
            ("POST", "/repos/acme/api/issues/43/comments") => new LocalHttpResponse(201,
                """{"id":9001,"body":"Ready","html_url":"https://github.com/acme/api/issues/43#issuecomment-9001","created_at":"2024-03-02T10:00:00Z"}"""),
            _ => LocalHttpResponse.NotFound("""{"message":"Label does not exist"}""")
        });
        var connector = new GitHubConnector("token", isVerbose: false, server.BaseUrl) { ThrowOnError = true };

        // A null body leaves the description out; the issue type goes by its name.
        var created = await connector.CreateIssue("acme", "api", new GitHubIssueCreateRequest { Title = "New", Body = null, Type = "Bug" });
        Assert.NotNull(created);
        Assert.Equal("I_43", created.NodeId);
        Assert.Equal(3000000043L, created.Id);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal(["title", "type"], body.RootElement.EnumerateObject().Select(property => property.Name));
            Assert.Equal("Bug", body.RootElement.GetProperty("type").GetString());
        }

        // Only what the request sets is sent, so the rest of the issue stays as it is.
        var updated = await connector.UpdateIssue("acme", "api", 43, new GitHubIssueUpdateRequest { Assignees = ["dev1"] });
        Assert.Equal(43, updated?.Number);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("dev1", Assert.Single(body.RootElement.EnumerateObject()).Value[0].GetString());
        }

        var labels = await connector.AddIssueLabels("acme", "api", 43, ["bug"]);
        Assert.Equal("bug", Assert.Single(labels!).Name);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("bug", body.RootElement.GetProperty("labels")[0].GetString());
        }

        await connector.RemoveIssueLabel("acme", "api", 43, "needs triage");
        Assert.Equal("DELETE", server.LastRequest.Method);
        var missing = await Assert.ThrowsAsync<ApiException>(() => connector.RemoveIssueLabel("acme", "api", 43, "gone"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Label does not exist", missing.Content);

        // A sub-issue is named by its id, not its number.
        var parent = await connector.AddSubIssue("acme", "api", 1, created.Id);
        Assert.Equal(1, parent?.Number);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal(3000000043L, body.RootElement.GetProperty("sub_issue_id").GetInt64());
        }

        var comment = await connector.CreateIssueComment("acme", "api", 43, "Ready");
        Assert.Equal(9001, comment?.Id);
        Assert.Equal("https://github.com/acme/api/issues/43#issuecomment-9001", comment?.HtmlUrl);
        Assert.Equal(new DateTime(2024, 3, 2, 10, 0, 0, DateTimeKind.Utc), comment?.CreatedAt.ToUniversalTime());
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("Ready", body.RootElement.GetProperty("body").GetString());
        }
    }

    [Theory]
    [InlineData("", "/graphql")]
    [InlineData("/api/v3", "/api/graphql")] // GitHub Enterprise Server: REST at /api/v3, GraphQL at /api/graphql.
    public async Task QueryGraphQL_ShouldPostToTheEndpointBesideTheRestApi(string restPath, string graphQLPath)
    {
        using var server = new LocalHttpServer(request => request.Method == "POST"
            ? LocalHttpResponse.Json("""
                {"data":{"viewer":{"login":"dev1"},"repository":null},
                 "errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository.","path":["repository"]}]}
                """)
            : LocalHttpResponse.NotFound());
        var connector = new GitHubConnector("token", isVerbose: false, server.BaseUrl + restPath) { ThrowOnError = true };

        var result = await connector.QueryGraphQL(
            "query($owner: String!) { viewer { login } repository(owner: $owner, name: \"x\") { id } }",
            new Dictionary<string, object> { ["owner"] = "acme" });

        Assert.Equal(graphQLPath, server.LastRequest.PathAndQuery);
        Assert.Equal("Bearer token", server.LastRequest.Authorization);

        // GitHub answers 200 with the data it could read and the errors of the rest.
        Assert.NotNull(result);
        Assert.Equal("dev1", result.Data?.GetProperty("viewer").GetProperty("login").GetString());
        var error = Assert.Single(result.Errors!);
        Assert.Equal("NOT_FOUND", error.Type);
        Assert.Equal("Could not resolve to a Repository.", error.Message);

        using var body = JsonDocument.Parse(server.LastRequest.Body);
        Assert.StartsWith("query($owner", body.RootElement.GetProperty("query").GetString());
        Assert.Equal("acme", body.RootElement.GetProperty("variables").GetProperty("owner").GetString());
    }

    [Fact]
    public async Task FailedCalls_ShouldBeNullByDefaultAndThrowWhenAsked()
    {
        using var server = new LocalHttpServer(_ => new LocalHttpResponse(401, """{"message":"Bad credentials"}"""));

        // By default a failed call is written to the console and answered with null.
        Assert.Null(await CreateConnector(server).GetIssue("acme", "api", 1));

        var strict = new GitHubConnector("token", isVerbose: false, server.BaseUrl) { ThrowOnError = true };
        var refused = await Assert.ThrowsAsync<ApiException>(() => strict.GetIssue("acme", "api", 1));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("Bad credentials", refused.Content);
        await Assert.ThrowsAsync<ApiException>(() => strict.ListBranches("acme", "api"));
        await Assert.ThrowsAsync<ApiException>(() => strict.MergePullRequest("acme", "api", 1));

        // An error response is never retried, in either mode.
        Assert.Equal(4, server.Requests.Count);
    }

    private static string PullRequests(int from, int count, string updated) =>
        string.Join(",", Enumerable.Range(from, count).Select(number =>
            $$"""{"number":{{number}},"title":"PR {{number}}","state":"open","created_at":"2024-01-01T00:00:00Z","updated_at":"{{updated}}"}"""));
}
