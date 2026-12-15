using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Integrations.AzureDevOps.Model;
using SoftwareWorker.BYO.Integrations.Helpers;
using SoftwareWorker.BYO.SDK.Http;
using System.Text;

namespace SoftwareWorker.BYO.Integrations.AzureDevOps
{
    public class AzureDevOpsConnector
    {
        private readonly Dictionary<string, string> _headers;
        private readonly IAzureDevOps _api;
        private readonly string _organization;
        private readonly string _project;

        public AzureDevOpsConnector(string organization, string project, string personalAccessToken, bool isVerbose)
            : this(organization, project, personalAccessToken, isVerbose, "https://dev.azure.com")
        {
        }

        /// <summary>
        /// Connects to the organization under <paramref name="baseUrl"/>: <c>https://dev.azure.com</c>, or for Azure
        /// DevOps Server the address its collections hang off (<c>https://host/tfs</c>), with the collection as
        /// <paramref name="organization"/>.
        /// </summary>
        public AzureDevOpsConnector(string organization, string project, string personalAccessToken, bool isVerbose, string baseUrl)
        {
            _organization = organization;
            _project = project;

            var pat = Convert.ToBase64String(Encoding.ASCII.GetBytes($":{personalAccessToken}"));

            _headers = new Dictionary<string, string> {
                                                            { "Authorization", $"Basic {pat}"}
                                                      };

            RestSettings settings = RestHelper.GetSettings(isVerbose);
            _api = RestService.For<IAzureDevOps>(baseUrl, settings);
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

        public async Task<List<AzureDevOpsPipeline>?> ListPipelines(int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListPipelines(_headers, _organization, _project));
            var items = result?.value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<AzureDevOpsPipeline?> GetPipeline(int pipelineId)
        {
            return await ExecuteAsync(
                async () => await _api.GetPipeline(_headers, _organization, _project, pipelineId));
        }

        public async Task<List<AzureDevOpsBuild>?> ListBuilds(int buildId, string branch, string statusFilter, int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListBuilds(_headers, _organization, _project, buildId, branch, statusFilter));
            var items = result?.value.OrderByDescending(b => b.queueTime).ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }


        public async Task<List<AzureDevOpsBuild>?> ListBuildsByResult(string resultFilter, string branchName, int top = 20)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListBuildsByResult(_headers, _organization, _project, resultFilter, branchName, top));
            var items = result?.value.OrderByDescending(b => b.finishTime).ToList();
            return items;
        }

        public async Task<List<AzureDevOpsBuild>?> RunBuild(int pipelineId, int runId, string branch, string commitId, List<string> stagesToSkip)
        {
            var body = new AzureDevOpsRunBody
            {
                previewRun = false,
                resources = new AzureDevOpsResources
                {
                    pipelines = new AzureDevOpsPipelines
                    {
                        self = new AzureDevOpsPipelineSelf()
                        {
                            runId = runId
                        }
                    },
                    repositories = new AzureDevOpsRepositories
                    {
                        self = new AzureDevOpsRepositoriesSelf()
                        {
                            refName = branch,
                            version = commitId
                        }
                    }
                },
                stagesToSkip = stagesToSkip.ToArray()
            };

            var result = await ExecuteAsync(
                async () => await _api.RunBuild(_headers, _organization, _project, pipelineId, body));
            return result?.value.OrderByDescending(b => b.queueTime).ToList();
        }


        public async Task<List<AzureDevOpsRun>?> ListRuns(int pipelineId, int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListRuns(_headers, _organization, _project, pipelineId));
            var items = result?.value.OrderByDescending(b => b.createdDate).ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<AzureDevOpsRun?> GetRun(int pipelineId, int runId)
        {
            return await ExecuteAsync(
                async () => await _api.GetRun(_headers, _organization, _project, pipelineId, runId));
        }

        public async Task<AzureDevOpsCheckQueryResponse?> QueryChecks(AzureDevOpsCheckQueryRequest request)
        {
            return await ExecuteAsync(
                async () => await _api.QueryChecks(_headers, _organization, _project, request));
        }

        public async Task<List<AzureDevOpsApprovalItem>?> ListApprovals(int runId)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListApprovals(_headers, _organization, _project, runId));
            return result?.Value.ToList();
        }

        public async Task<AzureDevOpsApprovalResponse?> UpdateApproval(int approvalId, string status, string comment)
        {
            var request = new AzureDevOpsApprovalRequest
            {
                Status = status,
                Comment = comment
            };
            return await ExecuteAsync(
                async () => await _api.UpdateApproval(_headers, _organization, _project, approvalId, request));
        }

        public async Task<AzureDevOpsWorkItem?> GetWorkItem(int id)
        {
            return await ExecuteAsync(
                async () => await _api.GetWorkItem(_headers, _organization, _project, id));
        }

        public async Task<AzureDevOpsWorkItem?> CreateWorkItem(string type, List<AzureDevOpsWorkItemOperation> operations)
        {
            var headers = new Dictionary<string, string>(_headers)
            {
                ["Content-Type"] = "application/json-patch+json"
            };
            return await ExecuteAsync(
                async () => await _api.CreateWorkItem(headers, _organization, _project, type, operations));
        }

        public async Task<AzureDevOpsWorkItem?> UpdateWorkItem(int id, List<AzureDevOpsWorkItemOperation> operations)
        {
            var headers = new Dictionary<string, string>(_headers)
            {
                ["Content-Type"] = "application/json-patch+json"
            };
            return await ExecuteAsync(
                async () => await _api.UpdateWorkItem(headers, _organization, _project, id, operations));
        }

        /// <summary>
        /// Creates a work item of a type given by its name (<c>User Story</c>, without the <c>$</c> the address puts
        /// before it), the way API 7.1 documents it.
        /// </summary>
        public async Task<AzureDevOpsWorkItem?> AddWorkItem(string type, List<AzureDevOpsWorkItemOperation> operations)
        {
            var headers = new Dictionary<string, string>(_headers)
            {
                ["Content-Type"] = "application/json-patch+json"
            };
            return await ExecuteAsync(
                async () => await _api.AddWorkItem(headers, _organization, _project, type, operations));
        }

        /// <summary>
        /// Reads several work items in one call (Azure DevOps takes at most 200 ids). An id that does not exist, or
        /// that the token cannot read, is left out.
        /// </summary>
        public async Task<List<AzureDevOpsWorkItem>?> ListWorkItems(IEnumerable<int> ids)
        {
            var list = string.Join(",", ids);
            var result = await ExecuteAsync(
                async () => await _api.ListWorkItems(_headers, _organization, _project, list));
            return result?.Value.Where(item => item != null).Select(item => item!).ToList();
        }

        /// <summary>
        /// Runs a WIQL query in the project (<c>@project</c> is this project, <c>@Me</c> the token's own user) and
        /// returns the ids of at most <paramref name="top"/> work items, in the query's order.
        /// </summary>
        public async Task<List<int>?> QueryWorkItemIds(string wiql, int top = 200)
        {
            var query = new AzureDevOpsWorkItemQuery { Query = wiql };
            var result = await ExecuteAsync(
                async () => await _api.QueryWorkItems(_headers, _organization, _project, top, query));
            return result?.WorkItems.Select(item => item.Id).ToList();
        }

        /// <summary>Lists the states a work item of this type can be in, in the order of its workflow.</summary>
        public async Task<List<AzureDevOpsWorkItemTypeState>?> ListWorkItemTypeStates(string type)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListWorkItemTypeStates(_headers, _organization, _project, type));
            return result?.Value.ToList();
        }

        /// <summary>Adds a comment (HTML) to a work item's discussion and returns it as Azure DevOps stored it.</summary>
        public async Task<AzureDevOpsWorkItemComment?> CreateWorkItemComment(int id, string text)
        {
            var request = new AzureDevOpsWorkItemCommentRequest { Text = text };
            return await ExecuteAsync(
                async () => await _api.CreateWorkItemComment(_headers, _organization, _project, id, request));
        }

        /// <summary>
        /// Reads the most recent comments of a work item's discussion, newest first: at most <paramref name="top"/>
        /// of them (Azure DevOps answers with up to 200 at a time). Each comment's text is HTML.
        /// </summary>
        public async Task<List<AzureDevOpsWorkItemComment>?> ListWorkItemComments(int id, int top = 200)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListWorkItemComments(_headers, _organization, _project, id, top, "desc"));
            return result?.Comments.ToList();
        }

        /// <summary>Reads who the token belongs to.</summary>
        public async Task<AzureDevOpsIdentity?> GetAuthenticatedUser()
        {
            var result = await ExecuteAsync(
                async () => await _api.GetConnectionData(_headers, _organization));
            return result?.AuthenticatedUser;
        }

        public async Task<List<AzureDevOpsPullRequest>?> ListPullRequests(string repositoryId, int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListPullRequests(_headers, _organization, _project, repositoryId));
            var items = result?.Value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<AzureDevOpsPullRequest?> GetPullRequest(string repositoryId, int pullRequestId)
        {
            return await ExecuteAsync(
                async () => await _api.GetPullRequest(_headers, _organization, _project, repositoryId, pullRequestId));
        }

        public async Task<AzureDevOpsPullRequest?> CreatePullRequest(string repositoryId, string sourceRefName, string targetRefName, string title, string description)
        {
            var request = new AzureDevOpsPullRequestCreateRequest
            {
                SourceRefName = sourceRefName,
                TargetRefName = targetRefName,
                Title = title,
                Description = description
            };
            return await ExecuteAsync(
                async () => await _api.CreatePullRequest(_headers, _organization, _project, repositoryId, request));
        }

        public async Task<List<AzureDevOpsFeed>?> ListFeeds(int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListFeeds(_headers, _organization));
            var items = result?.Value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<List<AzureDevOpsFeed>?> ListProjectFeeds(int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListProjectFeeds(_headers, _organization, _project));
            var items = result?.Value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<AzureDevOpsFeed?> GetFeed(string feedId)
        {
            return await ExecuteAsync(
                async () => await _api.GetFeed(_headers, _organization, feedId));
        }

        public async Task<AzureDevOpsFeed?> GetProjectFeed(string feedId)
        {
            return await ExecuteAsync(
                async () => await _api.GetProjectFeed(_headers, _organization, _project, feedId));
        }

        public async Task<AzureDevOpsFeed?> CreateFeed(string name, string description = "")
        {
            var request = new AzureDevOpsFeedCreateRequest
            {
                Name = name,
                Description = description,
                HideDeletedPackageVersions = true
            };
            return await ExecuteAsync(
                async () => await _api.CreateFeed(_headers, _organization, request));
        }

        public async Task<AzureDevOpsFeed?> CreateProjectFeed(string name, string description = "")
        {
            var request = new AzureDevOpsFeedCreateRequest
            {
                Name = name,
                Description = description,
                HideDeletedPackageVersions = true
            };
            return await ExecuteAsync(
                async () => await _api.CreateProjectFeed(_headers, _organization, _project, request));
        }

        public async Task<List<AzureDevOpsPackage>?> ListPackages(string feedId, int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListPackages(_headers, _organization, feedId));
            var items = result?.Value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<List<AzureDevOpsPackage>?> ListProjectPackages(string feedId, int? maxItems = null)
        {
            var result = await ExecuteAsync(
                async () => await _api.ListProjectPackages(_headers, _organization, _project, feedId));
            var items = result?.Value.ToList();
            return maxItems.HasValue && items != null ? items.Take(maxItems.Value).ToList() : items;
        }

        public async Task<AzureDevOpsPackage?> GetPackage(string feedId, string packageId)
        {
            return await ExecuteAsync(
                async () => await _api.GetPackage(_headers, _organization, feedId, packageId));
        }

        public async Task<AzureDevOpsPackage?> GetProjectPackage(string feedId, string packageId)
        {
            return await ExecuteAsync(
                async () => await _api.GetProjectPackage(_headers, _organization, _project, feedId, packageId));
        }

    }
}
