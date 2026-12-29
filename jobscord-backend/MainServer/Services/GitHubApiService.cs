using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using MainServer.Models;

namespace MainServer.Services;

// GitHub REST API 호출 담당.
// 토큰을 매개변수로 받으므로, 나중에 토큰 출처를 쿠키 → UserDB로 바꿔도 이 클래스는 그대로 사용 가능.
public sealed class GitHubApiService(HttpClient http) : IGitHubApiService
{
    // 로그인한 사용자 정보: GET /user
    public async Task<GitHubUser> GetUserAsync(string accessToken, CancellationToken ct = default)
    {
        return await GetAsync<GitHubUser>("user", accessToken, ct)
            ?? throw new InvalidOperationException("GitHub 사용자 정보를 읽지 못했습니다.");
    }

    // 로그인한 사용자의 레포 목록 (비공개 포함, 소유/협업/조직 레포 전부): GET /user/repos
    // 레포가 100개를 넘을 수 있으므로 page를 올려가며 모두 가져옴
    public async Task<List<GitHubRepo>> GetReposAsync(string accessToken, CancellationToken ct = default)
    {
        const int perPage = 100;
        const int maxPages = 10; // 안전장치: 최대 1000개
        var result = new List<GitHubRepo>();

        for (var page = 1; page <= maxPages; page++)
        {
            var url = $"user/repos?visibility=all&sort=updated&per_page={perPage}&page={page}";
            var repos = await GetAsync<List<GitHubRepo>>(url, accessToken, ct) ?? [];
            result.AddRange(repos);

            if (repos.Count < perPage) break; // 마지막 페이지
        }

        return result;
    }

    private record Branch(string Name);
    private record Signature(string? Name, DateTimeOffset Date);
    private record CommitInfo(string Message, Signature Author, Signature Committer);
    private record Commit(string Sha, [property: JsonPropertyName("commit")] CommitInfo CommitData, GitHubUser? Author,
        [property: JsonPropertyName("html_url")] string Url);
    private record PullRef(string Ref);
    private record Pull(int Number, string Title, GitHubUser? User, PullRef Head, PullRef Base, string State,
        [property: JsonPropertyName("html_url")] string Url,
        [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt);

    public async Task<IReadOnlyList<string>> GetBranchesAsync(string repository, string? accessToken, CancellationToken ct)
    {
        var branches = await GetAsync<Branch[]>($"repos/{repository}/branches?per_page=100", accessToken, ct);
        return (branches ?? []).Select(b => b.Name).ToArray();
    }

    public async Task<IReadOnlyList<GitHubActivityItem>> GetCommitsAsync(string repository, string? branch, string? accessToken, CancellationToken ct)
    {
        var url = $"repos/{repository}/commits?per_page=30";
        if (branch != null) url += $"&sha={Uri.EscapeDataString(branch)}";
        try
        {
            var commits = await GetAsync<Commit[]>(url, accessToken, ct);
            return (commits ?? []).Select(c => new GitHubActivityItem("commit", c.Sha[..7],
                c.CommitData.Message.Split('\n', 2)[0].TrimEnd(), c.Author?.Login ?? c.CommitData.Author.Name,
                branch, c.Url, c.CommitData.Committer.Date)).ToArray();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            return []; // 커밋이 없는 새 저장소
        }
    }

    public async Task<IReadOnlyList<GitHubActivityItem>> GetPullsAsync(string repository, string? branch, string? accessToken, CancellationToken ct)
    {
        var pulls = await GetAsync<Pull[]>($"repos/{repository}/pulls?state=all&sort=updated&direction=desc&per_page=30", accessToken, ct);
        return (pulls ?? []).Where(p => branch == null || p.Head.Ref == branch || p.Base.Ref == branch)
            .Select(p => new GitHubActivityItem("pr", $"#{p.Number}", p.Title, p.User?.Login,
                p.Head.Ref, p.Url, p.UpdatedAt, p.State)).ToArray();
    }

    private async Task<T?> GetAsync<T>(string url, string? accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(accessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode(); // 401(토큰 만료/취소) 등은 HttpRequestException으로 던짐

        return await response.Content.ReadFromJsonAsync<T>(ct);
    }
}
