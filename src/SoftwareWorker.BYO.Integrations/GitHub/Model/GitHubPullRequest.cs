using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    public class GitHubPullRequest
    {
        public string url { get; set; }
        public string repository_url { get; set; }
        public string labels_url { get; set; }
        public string comments_url { get; set; }
        public string events_url { get; set; }
        public string html_url { get; set; }
        public long id { get; set; }
        public string node_id { get; set; }
        public int number { get; set; }
        public string title { get; set; }
        public GitHubUser user { get; set; }
        public object[] labels { get; set; }
        public string state { get; set; }
        public bool locked { get; set; }
        public GitHubAssignee assignee { get; set; }
        public GitHubAssignee[] assignees { get; set; }
        public object milestone { get; set; }
        public int comments { get; set; }
        public DateTime created_at { get; set; }
        public DateTime updated_at { get; set; }
        public object closed_at { get; set; }
        public string author_association { get; set; }
        public object active_lock_reason { get; set; }
        public bool draft { get; set; }
        public GitHubPullRequest pull_request { get; set; }
        public string body { get; set; }
        public GitHubReactions reactions { get; set; }
        public string timeline_url { get; set; }
        public object performed_via_github_app { get; set; }
        public object state_reason { get; set; }
        public float score { get; set; }

        // The members below are filled by the pull request endpoints (list and get). Search results do not carry them.

        /// <summary>When the pull request was merged; null while it is open or when it was closed without merging.</summary>
        [JsonPropertyName("merged_at")]
        public DateTime? MergedAt { get; set; }

        /// <summary>Only returned by the single pull request endpoint; the list endpoint omits it (use <see cref="MergedAt"/>).</summary>
        [JsonPropertyName("merged")]
        public bool? Merged { get; set; }

        /// <summary>Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("merged_by")]
        public GitHubUser? MergedBy { get; set; }

        [JsonPropertyName("merge_commit_sha")]
        public string? MergeCommitSha { get; set; }

        /// <summary>The source branch.</summary>
        [JsonPropertyName("head")]
        public GitHubPullRequestRef? Head { get; set; }

        /// <summary>The target branch.</summary>
        [JsonPropertyName("base")]
        public GitHubPullRequestRef? Base { get; set; }

        [JsonPropertyName("requested_reviewers")]
        public List<GitHubUser> RequestedReviewers { get; set; } = [];

        /// <summary>Lines added. Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("additions")]
        public int? Additions { get; set; }

        /// <summary>Lines removed. Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("deletions")]
        public int? Deletions { get; set; }

        /// <summary>Files changed. Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("changed_files")]
        public int? ChangedFiles { get; set; }

        /// <summary>Number of commits in the pull request. Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("commits")]
        public int? CommitCount { get; set; }

        /// <summary>Number of review (inline) comments. Only returned by the single pull request endpoint.</summary>
        [JsonPropertyName("review_comments")]
        public int? ReviewComments { get; set; }
    }
}
