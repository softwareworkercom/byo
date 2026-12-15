using SoftwareWorker.BYO.SDK.Services;
using SoftwareWorker.BYO.Integrations.Helpers;
using SoftwareWorker.BYO.Integrations.JIRA.Model;
using SoftwareWorker.BYO.Integrations.JIRA.Model.Request;
using SoftwareWorker.BYO.Integrations.JIRA.Model.Response;
using System.Text;

namespace SoftwareWorker.BYO.Integrations.JIRA
{
    public class JiraConnector
    {
        Dictionary<string, string> _headers;
        IJiraAPI _api;

        public JiraConnector(string baseUrl, string user, string key, bool isVerbose)
        {
            var atlassianAuth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{key}"));

            _headers = new Dictionary<string, string> {
                                                            { "Authorization", $"Basic {atlassianAuth}" }
                                                      };

            var settings = RestHelper.GetSettings(isVerbose, "Jira");
            _api = RestService.For<IJiraAPI>(baseUrl, settings);
        }

        /// <summary>
        /// Connects with an access token sent as a bearer token (OAuth 2.0), instead of an account's email and API token.
        /// </summary>
        public JiraConnector(string baseUrl, string accessToken, bool isVerbose)
        {
            _headers = new Dictionary<string, string> {
                                                            { "Authorization", $"Bearer {accessToken}" }
                                                      };

            var settings = RestHelper.GetSettings(isVerbose, "Jira");
            _api = RestService.For<IJiraAPI>(baseUrl, settings);
        }

        public async Task<List<JiraIssue>> SearchIssuesAsync(string jql)
        {
            var allJiraIssues = new List<JiraIssue>();

            var jiraQueryResponse = new JiraIssueQueryResponse
            {
                IsLast = false,
                NextPageToken = null,
            };

            while (!jiraQueryResponse.IsLast)
            {
                var request = new JqlRequest
                {
                    Jql = jql,
                    MaxResults = 100,
                    Fields = ["summary", "status", "issuetype", "priority", "assignee", "reporter", "creator",
                              "project", "created", "updated", "resolution", "resolutiondate", "duedate", "labels", "components", "fixVersions",
                              "versions", "timeoriginalestimate", "timeestimate", "timespent", "progress", "description", "watches", "comment",
                              "customfield_10007", "customfield_10005", "subtasks", "parent", "issuelinks"],
                    Expand = "changelog",
                    NextPageToken = jiraQueryResponse?.NextPageToken
                };

                jiraQueryResponse = await _api.SearchIssuesAsync(_headers, request);

                allJiraIssues.AddRange(jiraQueryResponse.Issues);
            }

            return allJiraIssues;
        }

        /// <summary>
        /// Reads one issue with the fields asked for, by their Jira field ids (custom fields included), as Jira sent
        /// them; null reads Jira's default set. Throws <see cref="SoftwareWorker.BYO.SDK.Http.ApiException"/> (404) when
        /// Jira has no such issue or the account cannot see it.
        /// </summary>
        public async Task<JiraRawIssue> GetRawIssueAsync(string issueIdOrKey, IEnumerable<string>? fields = null)
        {
            return await _api.GetRawIssueAsync(_headers, issueIdOrKey, fields == null ? null : string.Join(",", fields));
        }

        /// <summary>
        /// Reads one page of a JQL search with the request's own fields and page size, as Jira sent them. Pass the
        /// page's <see cref="JiraRawIssuePage.NextPageToken"/> in the next request to read the page after it.
        /// </summary>
        public async Task<JiraRawIssuePage> SearchRawIssuesAsync(JqlRequest request)
        {
            return await _api.SearchRawIssuesAsync(_headers, request);
        }

        /// <summary>Finds the users whose display name or email matches <paramref name="query"/>.</summary>
        public async Task<List<JiraUser>> SearchUsersAsync(string query)
        {
            return await _api.SearchUsersAsync(_headers, query) ?? [];
        }

        public async Task<JiraUser> GetCurrentUserAsync()
        {
            return await _api.GetCurrentUserAsync(_headers);
        }

        /// <summary>
        /// Creates an issue from a JSON body (<c>{"fields": {...}}</c>), for fields
        /// <see cref="JiraIssueCreateRequest"/> does not cover, such as a site's custom fields.
        /// </summary>
        public async Task<JiraIssueCreateResponse> CreateIssueAsync(string body)
        {
            var request = new StringContent(body, Encoding.UTF8, "application/json");
            return await _api.CreateIssueAsync(_headers, request);
        }

        public async Task<JiraIssueCreateResponse> CreateIssueAsync(JiraIssueCreateRequest jiraIssueCreateRequest)
        {
            var jiraResponse = await _api.CreateIssueAsync(_headers, jiraIssueCreateRequest);
            return jiraResponse;
        }

        public async Task UpdateIssueAssigneeAsync(string jiraId, JiraUser jiraUser)
        {
            await _api.UpdateIssueAssigneeAsync(_headers, jiraId, jiraUser);
        }
        public async Task<List<JiraSprint>> ListSprintsAsync(int boardId)
        {
            var allJiraSprints = new List<JiraSprint>();

            var increment = 50; //JIRA API max limit
            var startAt = 0;
            var finishAt = 1;

            while (startAt <= finishAt)
            {
                var response = await _api.ListSprintsAsync(_headers, boardId, startAt);
                startAt += increment;
                finishAt = (int)response.Total - 1;
                allJiraSprints.AddRange(response.Values);
            }

            return allJiraSprints;
        }


        public async Task<List<JiraRelease>> ListFixVersionsAsync(string projectId)
        {
            return await _api.ListFixVersionsAsync(_headers, projectId);
        }

        public async Task<List<JiraComment>> ListCommentsAsync(string issueId)
        {
            var allComments = new List<JiraComment>();
            var startAt = 0;
            var maxResults = 50;

            while (true)
            {
                var response = await _api.ListCommentsAsync(_headers, issueId);
                if (response?.Comments == null || response.Comments.Count == 0)
                    break;

                allComments.AddRange(response.Comments);

                if (startAt + response.Comments.Count >= response.total)
                    break;

                startAt += maxResults;
            }

            return allComments;
        }

        public async Task<List<JiraUser>> ListGroupMembersAsync(string groupName)
        {
            var allUsers = new List<JiraUser>();
            var startAt = 0;
            var maxResults = 50;

            while (true)
            {
                var response = await _api.ListGroupMembersAsync(_headers, groupName);
                if (response?.Users == null || response.Users.Length == 0)
                    break;

                allUsers.AddRange(response.Users);

                if (response.isLast)
                    break;

                startAt += maxResults;
            }

            return allUsers;
        }

        public async Task CreateCommentAsync(string issueId, string comment)
        {
            var body = $"{{\"body\":\"{comment}\"}}";
            await _api.CreateCommentAsync(_headers, issueId, body);
        }

        /// <summary>
        /// Reads the most recent comments of an issue, newest first: at most <paramref name="limit"/> of them (Jira
        /// answers with up to 100 at a time). Each comment's body is in the Atlassian Document Format.
        /// </summary>
        public async Task<List<JiraComment>> ListRecentCommentsAsync(string issueId, int limit)
        {
            var response = await _api.ListCommentsPageAsync(_headers, issueId, 0, limit, "-created");
            return response?.Comments ?? [];
        }

        /// <summary>
        /// Adds a comment in the Atlassian Document Format (which the REST API v3 takes) and returns it as Jira stored
        /// it, with its id and creation time.
        /// </summary>
        public async Task<JiraComment> CreateCommentAsync(string issueId, AtlassianDocument body)
        {
            return await _api.CreateCommentAsync(_headers, issueId, new JiraCommentCreateRequest { Body = body });
        }

        public async Task UpdateIssueAsync(string issueId, string body)
        {
            var request = new StringContent(body, Encoding.UTF8, "application/json");
            await _api.UpdateIssueAsync(_headers, issueId, request);
        }

        public async Task ChangeIssueFieldListAsync(string issueId, string fieldCollection, string fieldName, string fieldValue)
        {
            var body = @"{
                          ""update"": {
                            ""{fieldCollection}"": [
                              {
                                ""add"": {
                                  ""id"": ""fixVersionId""
                                }
                              }
                            ]
                          }
                        }
                        ";

            var request = new StringContent(body, Encoding.UTF8, "application/json");
            await _api.UpdateIssueAsync(_headers, issueId, request);
        }

        public async Task CreateWatcherAsync(string issueId, string accountId)
        {
            string watcherAccountId = $"\"{accountId}\"";
            var watcherAccountIdStringContent = new StringContent(watcherAccountId, Encoding.UTF8, "application/json");
            await _api.CreateWatcherAsync(_headers, issueId, watcherAccountIdStringContent);
        }

        public async Task<List<JiraComponentResponse>> ListComponentsAsync(string projectId)
        {
            var response = await _api.ListComponentsAsync(_headers, projectId);
            return response;
        }

        public async Task<JiraComponentResponse> CreateComponentAsync(ComponentRequest componentRequest)
        {
            var response = await _api.CreateComponentAsync(_headers, componentRequest);
            return response;
        }


        public async Task<JiraSprintCreateResponse> CreateSprintAsync(SprintCreateRequest sprintCreateRequest)
        {
            var response = await _api.CreateSprintAsync(_headers, sprintCreateRequest);
            return response;
        }

        public async Task<JiraTransitionsResponse> ListTransitionsAsync(string issueId)
        {
            return await _api.ListTransitionsAsync(_headers, issueId);
        }

        public async Task TransitionIssueAsync(string issueId, string transitionId)
        {
            var request = new JiraTransitionRequest
            {
                Transition = new JiraTransitionInfo { Id = transitionId }
            };
            await _api.TransitionIssueAsync(_headers, issueId, request);
        }

        public async Task<List<JiraAttachment>> ListAttachmentsAsync(string issueId)
        {
            return await _api.ListAttachmentsAsync(_headers, issueId);
        }

        public async Task<JiraServiceDeskRequest> GetServiceDeskRequestAsync(string issueIdOrKey)
        {
            return await _api.GetServiceDeskRequestAsync(_headers, issueIdOrKey);
        }

        public async Task CreateIssueLinkAsync(string inwardIssueKey, string outwardIssueKey, string linkTypeName = "Relates")
        {
            var request = new JiraIssueLink
            {
                Type = new JiraIssueLinkType { Name = linkTypeName },
                InwardIssue = new JiraLinkedIssue { Key = inwardIssueKey },
                OutwardIssue = new JiraLinkedIssue { Key = outwardIssueKey }
            };
            await _api.CreateIssueLinkAsync(_headers, request);
        }
    }
}
