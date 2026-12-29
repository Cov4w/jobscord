using System.Text.Json.Serialization;

namespace MainServer.Models;

// GET /user 응답 중 필요한 필드만
// (추후 UserDB 저장 대상: Id, Login, HtmlUrl)
public sealed class GitHubUser
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("login")]
    public string Login { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("avatar_url")]
    public string? AvatarUrl { get; set; }

    [JsonPropertyName("public_repos")]
    public int PublicRepos { get; set; }

    [JsonPropertyName("total_private_repos")]
    public int? TotalPrivateRepos { get; set; }
}

// GET /user/repos 응답 항목 중 필요한 필드만
public sealed class GitHubRepo
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    [JsonPropertyName("private")]
    public bool Private { get; set; }

    [JsonPropertyName("fork")]
    public bool Fork { get; set; }

    [JsonPropertyName("stargazers_count")]
    public int StargazersCount { get; set; }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GitHubReposViewModel
{
    public GitHubUser User { get; set; } = new();
    public IReadOnlyList<GitHubRepo> Repos { get; set; } = [];
}

public sealed record GitHubActivityItem(string Type, string Ref, string Title, string? Author,
    string? Branch, string Url, DateTimeOffset OccurredAt, string? State = null);

public sealed record WorkspaceGitHubActivitiesResponse(string? Repository, string? SelectedBranch,
    IReadOnlyList<string> Branches, IReadOnlyList<GitHubActivityItem> Items);
