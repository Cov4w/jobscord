using System.Net;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jobscord.Tests;

public class GitHubControllerTests
{
    private readonly Store store = new();

    private async Task<IActionResult> Load(string? branch = null, HttpStatusCode status = HttpStatusCode.OK)
    {
        using var client = new HttpClient(new GitHub(status, store.Token, branch)) { BaseAddress = new("https://api.github.com/") };
        var controller = new GitHubController(new GitHubApiService(client), store, store)
        {
            ControllerContext = MeControllerTests.Context(store.UserId)
        };
        return await controller.Activities(store.Id, branch, default);
    }

    [Fact]
    public async Task NonMemberForbidden()
    {
        store.Member = false;
        Assert.IsType<ForbidResult>(await Load());
    }

    [Fact]
    public async Task MissingWorkspaceNotFound()
    {
        store.Member = false;
        store.Exists = false;
        Assert.IsType<NotFoundResult>(await Load());
    }

    [Fact]
    public async Task NoRepositoryReturnsEmptyFeed()
    {
        store.Url = null;
        var feed = Assert.IsType<WorkspaceGitHubActivitiesResponse>(Assert.IsType<OkObjectResult>(await Load()).Value);
        Assert.Null(feed.Repository);
        Assert.Empty(feed.Branches);
        Assert.Empty(feed.Items);
    }

    [Theory]
    [InlineData("https://github.com.example.org/a/b")]
    [InlineData("https://github.com/a/b/tree/main")]
    [InlineData("https://github.com/a/..")]
    public async Task RejectsInvalidRepository(string url)
    {
        store.Url = url;
        Assert.IsType<BadRequestObjectResult>(await Load());
    }

    [Fact]
    public async Task BranchFiltersPullsAndMergesNewestFirst()
    {
        var result = Assert.IsType<OkObjectResult>(await Load("develop"));
        var feed = Assert.IsType<WorkspaceGitHubActivitiesResponse>(result.Value);
        Assert.Equal("team/project", feed.Repository);
        Assert.Equal("develop", feed.SelectedBranch);
        Assert.Equal(["main", "develop"], feed.Branches);
        Assert.Equal(["#49", "abcdef0", "#47"], feed.Items.Select(i => i.Ref));
        Assert.Equal("Title", feed.Items[1].Title);
        Assert.Equal("develop", feed.Items[1].Branch);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task MapsGitHubErrors(HttpStatusCode status)
    {
        store.Token = "token";
        Assert.IsType<BadRequestObjectResult>(await Load(status: status));
    }

    private sealed class GitHub(HttpStatusCode status, string? token, string? branch) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(token == null ? null : $"Bearer {token}", request.Headers.Authorization?.ToString());
            var path = request.RequestUri!.PathAndQuery;
            Assert.StartsWith("/repos/team/project/", path);
            var json = path.Split('/').Last() switch
            {
                "branches?per_page=100" => """[{"name":"main"},{"name":"develop"}]""",
                "pulls?state=all&sort=updated&direction=desc&per_page=30" => """
                    [
                      {"number":47,"head":{"ref":"develop"},"base":{"ref":"main"},"updated_at":"2026-01-01T00:00:00Z"},
                      {"number":48,"head":{"ref":"other"},"base":{"ref":"main"},"updated_at":"2026-01-04T00:00:00Z"},
                      {"number":49,"head":{"ref":"fix"},"base":{"ref":"develop"},"updated_at":"2026-01-03T00:00:00Z"}
                    ]
                    """,
                _ => Commit(path)
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }

        private string Commit(string path)
        {
            Assert.Equal("/repos/team/project/commits?per_page=30" + (branch == null ? "" : "&sha=" + Uri.EscapeDataString(branch)), path);
            return """
                [{"sha":"abcdef012345","commit":{"message":"Title\nBody","author":{"name":"Dev"},"committer":{"date":"2026-01-02T00:00:00Z"}}}]
                """;
        }
    }

    private sealed class Store : IWorkspaceRepository, IUserRepository
    {
        public Guid Id = Guid.NewGuid();
        public Guid UserId = Guid.NewGuid();
        public string? Url = "https://github.com/team/project.git/";
        public string? Token;
        public bool Member = true;
        public bool Exists = true;

        public Task<IReadOnlyList<WorkspaceListItem>> GetMineAsync(Guid userId, CancellationToken ct)
        {
            Assert.Equal(UserId, userId);
            return Task.FromResult<IReadOnlyList<WorkspaceListItem>>(Member
                ? [new(Id, "Team", UserId, default, Url, "member", "active", null)] : []);
        }

        public Task<IReadOnlyList<WorkspaceMember>> GetMembersAsync(Guid workspaceId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkspaceMember>>(Exists ? [new(Guid.NewGuid(), null, null, true)] : []);

        public Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct)
        {
            Assert.True(Member && Url != null);
            Assert.Equal(UserId, userId);
            return Task.FromResult(Token);
        }

        public Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserDto?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    }
}
