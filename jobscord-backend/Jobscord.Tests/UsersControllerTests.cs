using System.Security.Claims;
using Jobscord.Shared.Security;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jobscord.Tests;

public class UsersControllerTests
{
    [Fact]
    public async Task GetAllUsesScopedVisibleUsersForCurrentUser()
    {
        var currentUserId = Guid.NewGuid();
        var repo = new StubUserRepository();
        var controller = new UsersController(repo)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([
                        new Claim(ClaimsPrincipalExtensions.UserIdClaim, currentUserId.ToString())
                    ], "test"))
                }
            }
        };

        var result = Assert.IsType<OkObjectResult>(await controller.GetAll(default));
        var list = Assert.IsAssignableFrom<IReadOnlyList<PublicUserDto>>(result.Value);
        Assert.Equal(currentUserId, repo.RequestedUserId);
        Assert.Single(list);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(list[0], System.Text.Json.JsonSerializerOptions.Web);
        Assert.False(json.TryGetProperty("login", out _));
        Assert.Equal("Member", json.GetProperty("name").GetString());
    }

    private sealed class StubUserRepository : IUserRepository
    {
        public Guid? RequestedUserId { get; private set; }

        public Task<IReadOnlyList<UserDto>> GetVisibleAsync(Guid currentUserId, CancellationToken ct = default)
        {
            RequestedUserId = currentUserId;
            return Task.FromResult<IReadOnlyList<UserDto>>([new(currentUserId, "member", "Member", null)]);
        }

        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    }
}
