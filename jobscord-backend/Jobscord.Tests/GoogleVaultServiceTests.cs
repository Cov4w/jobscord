using System.Net;
using MainServer.Models;
using MainServer.Options;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jobscord.Tests;

public class GoogleVaultServiceTests
{
    private readonly Guid user = Guid.NewGuid();
    private readonly Users users = new();
    private readonly Handler google = new();
    private readonly GoogleVaultService service;

    public GoogleVaultServiceTests()
    {
        service = new(new HttpClient(google), users, new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new GoogleOptions { ClientId = "login-id", ClientSecret = "login-secret" }),
            NullLogger<GoogleVaultService>.Instance);
    }

    [Theory]
    [InlineData("https://www.googleapis.com/auth/calendar.events", true)]
    [InlineData("openid email https://www.googleapis.com/auth/drive.file https://www.googleapis.com/auth/calendar.events", true)]
    [InlineData("https://www.googleapis.com/auth/drive.file", false)]
    [InlineData("https://www.googleapis.com/auth/calendar.events.readonly https://www.googleapis.com/auth/drive.file", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ScopeCheck(string? granted, bool ok) => Assert.Equal(ok, GoogleVaultService.HasAllScopes(granted));

    [Theory]
    [InlineData(null, "login-id")]
    [InlineData("vault-id", "vault-id")]
    public async Task ChallengeAsksForOfflineCalendarConsent(string? vaultClient, string expectedClient)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie()
            .AddGoogleVault(new GoogleOptions { ClientId = "login-id", ClientSecret = "s", VaultClientId = vaultClient, VaultClientSecret = "vs" });
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("puzzle.example");

        var props = new AuthenticationProperties { RedirectUri = "/?linked=google#settings" };
        props.Items["link_user_id"] = user.ToString();
        await http.ChallengeAsync(GoogleVaultService.Scheme, props);

        var url = new Uri(http.Response.Headers.Location.ToString());
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("accounts.google.com", url.Host);
        Assert.Equal(expectedClient, query["client_id"].ToString());
        Assert.Equal("https://puzzle.example/api/me/vault/google/callback", query["redirect_uri"].ToString());
        Assert.Equal("offline", query["access_type"].ToString());
        Assert.Equal("consent", query["prompt"].ToString());
        var scopes = query["scope"].ToString().Split(' ');
        Assert.Contains("https://www.googleapis.com/auth/calendar.events", scopes);
        Assert.DoesNotContain("https://www.googleapis.com/auth/drive.file", scopes);
        Assert.DoesNotContain(user.ToString(), url.ToString()); // 사용자 Id는 암호화된 state 안에만 있다
    }

    [Fact]
    public async Task NotConnected()
    {
        Assert.Null(await service.GetAccessTokenAsync(user, default));
        Assert.Empty(google.Requests);
    }

    [Fact]
    public async Task RefreshesOnceThenUsesCache()
    {
        users.Refresh = "refresh-1";
        google.Reply = (HttpStatusCode.OK, """{"access_token":"access-1","expires_in":3599,"token_type":"Bearer"}""");

        Assert.Equal("access-1", await service.GetAccessTokenAsync(user, default));
        Assert.Equal("access-1", await service.GetAccessTokenAsync(user, default));

        var request = Assert.Single(google.Requests);
        Assert.Equal(GoogleVaultService.TokenEndpoint, request.Url);
        Assert.Contains("grant_type=refresh_token", request.Body);
        Assert.Contains("refresh_token=refresh-1", request.Body);
        Assert.Contains("client_id=login-id", request.Body); // 금고용 클라이언트가 없으면 로그인 클라이언트 사용
    }

    [Fact]
    public async Task SavedAccessTokenIsReusedWithoutRefresh()
    {
        Assert.True(await service.SaveAsync(user, "refresh-2", "access-2", TimeSpan.FromHours(1), default));
        Assert.Equal("refresh-2", users.Refresh);
        Assert.Equal("access-2", await service.GetAccessTokenAsync(user, default));
        Assert.Empty(google.Requests);
    }

    [Fact]
    public async Task RevokedOnGoogleSideClearsVault()
    {
        users.Refresh = "refresh-1";
        google.Reply = (HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""");

        Assert.Null(await service.GetAccessTokenAsync(user, default));
        Assert.Null(users.Refresh);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "<html>oops</html>")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""")]
    [InlineData(HttpStatusCode.OK, """{"token_type":"Bearer"}""")]
    public async Task OtherFailuresKeepVaultAndThrow(HttpStatusCode status, string body)
    {
        users.Refresh = "refresh-1";
        google.Reply = (status, body);

        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetAccessTokenAsync(user, default));
        Assert.Equal("refresh-1", users.Refresh); // 일시 오류로 연결을 지우지 않는다
    }

    [Fact]
    public async Task DisconnectRevokesAtGoogleAndClearsVault()
    {
        await service.SaveAsync(user, "refresh-1", "access-1", TimeSpan.FromHours(1), default);

        Assert.True(await service.DisconnectAsync(user, default));

        var request = Assert.Single(google.Requests);
        Assert.Equal(GoogleVaultService.RevokeEndpoint, request.Url);
        Assert.Equal("token=refresh-1", request.Body);
        Assert.Null(users.Refresh);
        Assert.Null(await service.GetAccessTokenAsync(user, default)); // 캐시도 비움
    }

    [Fact]
    public async Task DisconnectStillClearsVaultWhenGoogleIsDown()
    {
        users.Refresh = "refresh-1";
        google.Error = new HttpRequestException("down");

        Assert.True(await service.DisconnectAsync(user, default));
        Assert.Null(users.Refresh);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(string Url, string Body)> Requests = [];
        public (HttpStatusCode Status, string Body) Reply = (HttpStatusCode.OK, "{}");
        public Exception? Error;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(ct)));
            if (Error is not null) throw Error;
            return new(Reply.Status) { Content = new StringContent(Reply.Body) };
        }
    }

    private sealed class Users : IUserRepository
    {
        public string? Refresh;
        public Task<bool> SaveGoogleVaultTokenAsync(Guid userId, string refreshToken, CancellationToken ct)
        {
            Refresh = refreshToken;
            return Task.FromResult(true);
        }
        public Task<string?> GetGoogleVaultTokenAsync(Guid userId, CancellationToken ct) => Task.FromResult(Refresh);
        public Task<bool> RevokeVaultAsync(Guid userId, string provider, CancellationToken ct)
        {
            Assert.Equal("google", provider);
            Refresh = null;
            return Task.FromResult(true);
        }
        public Task<Guid> UpsertGitHubUserAsync(long gitHubId, string gitHubUsername, string? name, string? avatarUrl, string? accessToken = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Guid> UpsertGoogleUserAsync(string googleId, string email, string? name, string? avatarUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> LinkGitHubAsync(Guid userId, long gitHubId, string gitHubUsername, string? avatarUrl, string? accessToken, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> UnlinkGitHubAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitHubLinkStatus> GetGitHubLinkAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetGitHubAccessTokenAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<UserDto?> GetAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAccountAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserSettings?> SettingsAsync(Guid userId, SettingsPatch? patch, CancellationToken ct) => throw new NotSupportedException();
    }
}
