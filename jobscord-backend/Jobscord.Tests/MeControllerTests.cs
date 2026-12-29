using System.Security.Claims;
using System.Text.Json;
using Jobscord.Shared.Security;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jobscord.Tests;

public class MeControllerTests
{
    private readonly Users users = new();
    private readonly FakeVault vault;
    private readonly MeController controller;

    internal static ControllerContext Context(Guid id) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimsPrincipalExtensions.UserIdClaim, id.ToString())], "Cookies"))
        }
    };

    public MeControllerTests()
    {
        vault = new(users);
        controller = new(users, null!, null!, vault) { ControllerContext = Context(Guid.NewGuid()) };
    }

    [Theory]
    [InlineData("""{"language":null}""")]
    [InlineData("""{"llm":null}""")]
    [InlineData("""{"token":"unexpected"}""")]
    public void InvalidSettingsBody(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SettingsPatch>(json, JsonSerializerOptions.Web));

    [Fact]
    public async Task SolePmKeepsSession()
    {
        var result = Assert.IsType<ConflictObjectResult>(await controller.Delete(default));
        Assert.Equal("SOLE_PM", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
    }

    [Fact]
    public async Task DeletesAndSignsOut()
    {
        users.Allowed = true;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication().AddCookie();
        using var provider = services.BuildServiceProvider();
        controller.HttpContext.RequestServices = provider;
        Assert.IsType<NoContentResult>(await controller.Delete(default));
        Assert.Contains(".AspNetCore.Cookies=", controller.Response.Headers.SetCookie.ToString());
    }

    [Theory]
    [InlineData("ko", null, true)]
    [InlineData("en", null, true)]
    [InlineData("fr", null, false)]
    public async Task Settings(string? language, string? model, bool valid)
    {
        var patch = JsonSerializer.Deserialize<SettingsPatch>(JsonSerializer.Serialize(new { Language = language, Llm = model },
            new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }))!;
        var result = await controller.UpdateSettings(patch, default);
        Assert.Equal(valid ? typeof(OkObjectResult) : typeof(BadRequestResult), result.GetType());
    }

    [Theory]
    [InlineData("qwen4")]
    [InlineData("external")]
    public async Task PersonalLlmSettingIsRejected(string model)
    {
        var patch = JsonSerializer.Deserialize<SettingsPatch>(JsonSerializer.Serialize(new { Llm = model }))!;
        var result = Assert.IsType<BadRequestObjectResult>(await controller.UpdateSettings(patch, default));
        Assert.Equal("WORKSPACE_AI_CONFIG_ONLY", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
    }

    [Fact]
    public void GitHubStandaloneLoginIsDisabled()
    {
        var result = Assert.IsType<ObjectResult>(new AccountController().LoginWithGitHub());
        Assert.Equal(StatusCodes.Status410Gone, result.StatusCode);
        Assert.Equal("GITHUB_LOGIN_DISABLED", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoogleLoginSetsPersistenceFromRememberFlag(bool remember)
    {
        var result = Assert.IsType<ChallengeResult>(new AccountController().Login(null, remember));
        Assert.Equal(remember, result.Properties?.IsPersistent);
        Assert.Equal(remember, result.Properties?.ExpiresUtc is not null);
    }

    [Theory]
    [InlineData("google", true, true)]
    [InlineData("github", true, true)]
    [InlineData("unknown", true, false)]
    [InlineData("google", false, false)]
    [InlineData("github", false, false)]
    public async Task Vault(string provider, bool allowed, bool valid)
    {
        users.Allowed = allowed;
        var result = await controller.Revoke(provider, default);
        Assert.Equal(valid ? typeof(NoContentResult) : typeof(BadRequestResult), result.GetType());
        // Google은 Google 쪽 권한 취소까지 하는 금고 서비스로만 끊는다.
        Assert.Equal(provider == "google" ? 1 : 0, vault.Disconnects);
    }

    [Fact]
    public void ConnectGoogleChallengesVaultSchemeWithUserInState()
    {
        var result = Assert.IsType<ChallengeResult>(controller.Connect("google"));
        Assert.Equal([MainServer.Services.GoogleVaultService.Scheme], result.AuthenticationSchemes);
        Assert.Equal(controller.User.GetRequiredUserId().ToString(), result.Properties!.Items["link_user_id"]);
        Assert.Equal("/?linked=google#settings", result.Properties.RedirectUri);
    }

    [Fact]
    public void ConnectGitHubUsesExistingLinkFlow() =>
        Assert.Equal("/Account/Link/GitHub", Assert.IsType<RedirectResult>(controller.Connect("github")).Url);

    [Fact]
    public void ConnectUnknownProvider() => Assert.IsType<BadRequestResult>(controller.Connect("slack"));

    private sealed class FakeVault(Users users) : MainServer.Services.IGoogleVaultService
    {
        public int Disconnects;
        public Task<bool> SaveAsync(Guid userId, string refreshToken, string? accessToken, TimeSpan? expiresIn, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DisconnectAsync(Guid userId, CancellationToken ct)
        {
            Disconnects++;
            return Task.FromResult(users.Allowed);
        }
    }

    private sealed class Users : IUserRepository
    {
        public bool Allowed;
        public Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct) => Task.FromResult(Allowed);
        public Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct) => Task.FromResult(Allowed);
        public Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct) => Task.FromResult(Allowed);
        public Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct) =>
            Task.FromResult<UserSettings?>(new(patch!.Language ?? "ko", patch.Llm ?? "qwen4", []));
        public Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct) => throw new NotSupportedException();
        public Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserDto?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
