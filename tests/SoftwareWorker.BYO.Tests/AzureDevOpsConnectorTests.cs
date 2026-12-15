using SoftwareWorker.BYO.Integrations.AzureDevOps;
using SoftwareWorker.BYO.Integrations.AzureDevOps.Model;
using SoftwareWorker.BYO.SDK.Http;
using SoftwareWorker.BYO.Tests.Support;
using System.Net;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

public sealed class AzureDevOpsConnectorTests
{
    private const string WorkItems = "/acme/My%20Project/_apis/wit";

    private static readonly string ExpectedAuthorization = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(":pat"));

    /// <summary>A connector for the organization <c>acme</c> under the server's address, instead of https://dev.azure.com.</summary>
    private static AzureDevOpsConnector CreateConnector(LocalHttpServer server, bool throwOnError = true) =>
        new("acme", "My Project", "pat", isVerbose: false, server.BaseUrl) { ThrowOnError = throwOnError };

    [Fact]
    public async Task WorkItems_ShouldBeQueriedAndReadInOneCall()
    {
        using var server = new LocalHttpServer(request => (request.Method, request.PathAndQuery) switch
        {
            ("POST", WorkItems + "/wiql?$top=5&api-version=7.1") => LocalHttpResponse.Json("""{"queryType":"flat","workItems":[{"id":12,"url":"u12"},{"id":11,"url":"u11"}]}"""),
            ("GET", WorkItems + "/workitems?ids=12%2C11%2C99&errorPolicy=omit&api-version=7.1") => LocalHttpResponse.Json("""
                {"count":3,"value":[{"id":12,"rev":4,"fields":{"System.Title":"Twelve","System.AssignedTo":{"uniqueName":"ana@example.test"},"Microsoft.VSTS.Scheduling.StoryPoints":5.0}},
                                    {"id":11,"fields":{"System.Title":"Eleven"}},null]}
                """),
            _ => LocalHttpResponse.NotFound()
        });
        var connector = CreateConnector(server);

        var ids = await connector.QueryWorkItemIds("SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project", top: 5);
        Assert.Equal([12, 11], ids);
        Assert.Equal(ExpectedAuthorization, server.LastRequest.Authorization);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project", body.RootElement.GetProperty("query").GetString());
        }

        // The id that does not exist comes back as a null entry, which is left out.
        var items = await connector.ListWorkItems([12, 11, 99]);
        Assert.NotNull(items);
        Assert.Equal([12, 11], items.Select(item => item.Id));
        Assert.Equal("Twelve", items[0].Fields["System.Title"].ToString());
        Assert.Equal("ana@example.test", ((JsonElement)items[0].Fields["System.AssignedTo"]).GetProperty("uniqueName").GetString());
        Assert.Equal(5.0, ((JsonElement)items[0].Fields["Microsoft.VSTS.Scheduling.StoryPoints"]).GetDouble());
    }

    [Fact]
    public async Task WorkItems_ShouldBeCreatedByTypeNameChangedAndCommented()
    {
        using var server = new LocalHttpServer(request => (request.Method, request.PathAndQuery) switch
        {
            ("POST", WorkItems + "/workitems/$User%20Story?api-version=7.1") => LocalHttpResponse.Json("""{"id":13,"rev":1,"fields":{"System.Title":"New"}}"""),
            ("PATCH", WorkItems + "/workitems/13?api-version=7.1") => LocalHttpResponse.Json("""{"id":13,"rev":2,"fields":{"System.State":"Active"}}"""),
            ("GET", WorkItems + "/workitemtypes/User%20Story/states?api-version=7.1") => LocalHttpResponse.Json(
                """{"count":2,"value":[{"name":"New","color":"b2b2b2","category":"Proposed"},{"name":"Active","color":"007acc","category":"InProgress"}]}"""),
            ("POST", WorkItems + "/workItems/13/comments?api-version=7.1-preview.4") => LocalHttpResponse.Json(
                """{"id":51,"workItemId":13,"version":1,"text":"<b>Ready</b>","createdDate":"2024-01-02T03:04:05.5Z"}"""),
            ("GET", WorkItems + "/workItems/13/comments?$top=5&order=desc&api-version=7.1-preview.4") => LocalHttpResponse.Json("""
                {"totalCount":9,"count":2,"comments":[
                  {"id":52,"workItemId":13,"text":"<div>Card</div>","createdDate":"2024-01-03T00:00:00Z","createdBy":{"displayName":"Ana Lima","uniqueName":"ana@example.test","id":"u1"}},
                  {"id":51,"workItemId":13,"text":"<b>Ready</b>","createdDate":"2024-01-02T03:04:05.5Z","createdBy":{"displayName":"Factory Bot"}}]}
                """),
            ("GET", "/acme/_apis/connectionData") => LocalHttpResponse.Json(
                """{"authenticatedUser":{"id":"u1","providerDisplayName":"Ana Lima","properties":{"Account":{"$type":"System.String","$value":"ana@example.test"}}}}"""),
            _ => LocalHttpResponse.NotFound()
        });
        var connector = CreateConnector(server);

        var created = await connector.AddWorkItem("User Story",
        [
            new AzureDevOpsWorkItemOperation { Op = "add", Path = "/fields/System.Title", Value = "New" },
            new AzureDevOpsWorkItemOperation { Op = "remove", Path = "/fields/System.Description" }
        ]);
        Assert.Equal(13, created?.Id);
        Assert.Equal("POST", server.LastRequest.Method);
        Assert.StartsWith("application/json-patch+json", server.LastRequest.ContentType);
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("New", body.RootElement[0].GetProperty("value").GetString());
            Assert.Equal("remove", body.RootElement[1].GetProperty("op").GetString());
            Assert.False(body.RootElement[1].TryGetProperty("value", out _));
        }

        var updated = await connector.UpdateWorkItem(13, [new AzureDevOpsWorkItemOperation { Op = "add", Path = "/fields/System.State", Value = "Active" }]);
        Assert.Equal(2, updated?.Rev);
        Assert.StartsWith("application/json-patch+json", server.LastRequest.ContentType);

        var states = await connector.ListWorkItemTypeStates("User Story");
        Assert.Equal(["New", "Active"], states?.Select(state => state.Name));
        Assert.Equal("InProgress", states?[1].Category);

        var comment = await connector.CreateWorkItemComment(13, "<b>Ready</b>");
        Assert.Equal(51, comment?.Id);
        Assert.Equal(13, comment?.WorkItemId);
        Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5, 500, DateTimeKind.Utc), comment?.CreatedDate?.ToUniversalTime());
        using (var body = JsonDocument.Parse(server.LastRequest.Body))
        {
            Assert.Equal("<b>Ready</b>", body.RootElement.GetProperty("text").GetString());
        }

        // The most recent comments come newest first, each with who wrote it.
        var discussion = await connector.ListWorkItemComments(13, top: 5);
        Assert.Equal([52, 51], discussion?.Select(item => item.Id));
        Assert.Equal("ana@example.test", discussion?[0].CreatedBy?.UniqueName);
        Assert.Equal("Factory Bot", discussion?[1].CreatedBy?.DisplayName);

        var user = await connector.GetAuthenticatedUser();
        Assert.Equal("ana@example.test", user?.Account);
        Assert.Equal("Ana Lima", user?.ProviderDisplayName);
    }

    [Fact]
    public async Task FailedCalls_ShouldBeNullByDefaultAndThrowWhenAsked()
    {
        using var server = new LocalHttpServer(_ => LocalHttpResponse.NotFound(
            """{"message":"TF401232: Work item 99 does not exist, or you do not have permissions to read it."}"""));

        // By default a failed call is written to the console and answered with null.
        Assert.Null(await CreateConnector(server, throwOnError: false).GetWorkItem(99));
        Assert.Null(await CreateConnector(server, throwOnError: false).QueryWorkItemIds("SELECT [System.Id] FROM WorkItems"));

        var missing = await Assert.ThrowsAsync<ApiException>(() => CreateConnector(server).GetWorkItem(99));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("TF401232", missing.Content);
        await Assert.ThrowsAsync<ApiException>(() => CreateConnector(server).ListWorkItems([99]));

        // An error response is never retried, in either mode.
        Assert.Equal(4, server.Requests.Count);
        Assert.Equal("/acme/My%20Project/_apis/wit/workitems/99?api-version=7.1", server.Requests[0].PathAndQuery);
    }
}
