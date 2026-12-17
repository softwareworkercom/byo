using System.Text.Json.Serialization;

namespace SoftwareWorker.BYO.Integrations.GitHub.Model
{
    /// <summary>
    /// A commit as returned by <c>GET /repos/{owner}/{repo}/commits</c>.
    /// </summary>
    /// <remarks>
    /// <see cref="GitHubCommit"/> types its top-level <c>author</c> and <c>committer</c> as git identities
    /// (name, email, date), but GitHub returns the matching GitHub <em>account</em> there, so the login is lost.
    /// This type keeps both: <see cref="Author"/> is the GitHub account (null when the commit email is not linked to one)
    /// and <see cref="GitCommit"/> holds the git author, committer and message.
    /// </remarks>
    public class GitHubRepositoryCommit
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; } = string.Empty;

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        /// <summary>The git commit: message plus author and committer identity and timestamps.</summary>
        [JsonPropertyName("commit")]
        public GitHubCommitInfo? GitCommit { get; set; }

        /// <summary>The GitHub account of the author; null when the commit email is not linked to an account.</summary>
        [JsonPropertyName("author")]
        public GitHubUser? Author { get; set; }

        /// <summary>The GitHub account of the committer; null when the commit email is not linked to an account.</summary>
        [JsonPropertyName("committer")]
        public GitHubUser? Committer { get; set; }

        [JsonPropertyName("parents")]
        public List<GitHubParent> Parents { get; set; } = [];
    }
}
