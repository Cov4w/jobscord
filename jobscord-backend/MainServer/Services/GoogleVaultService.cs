using System.Net;
using System.Text.Json;
using MainServer.Options;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MainServer.Services;

public static class GoogleVaultAuthentication
{
    // Google 캘린더·문서 실행 권한 연결(금고). 로그인과 별개이며 로그인 쿠키를 다시 만들지 않는다.
    // 시작: POST /api/me/vault/google/connect (MeController). 사용자 Id는 보호된 state(link_user_id)로 넘어온다.
    // 인증 쿠키가 SameSite=Strict라 Google에서 돌아오는 콜백에는 쿠키가 없으므로 state의 사용자 Id를 쓴다.
    public static AuthenticationBuilder AddGoogleVault(this AuthenticationBuilder builder, GoogleOptions google) =>
        builder.AddGoogle(GoogleVaultService.Scheme, options =>
        {
            options.ClientId = google.VaultId;
            options.ClientSecret = google.VaultSecret;
            options.CallbackPath = GoogleVaultService.CallbackPath;
            options.AccessType = "offline"; // refresh token 받기
            foreach (var scope in GoogleVaultService.Scopes) options.Scope.Add(scope);

            options.Events.OnRedirectToAuthorizationEndpoint = ctx =>
            {
                // prompt=consent: 다시 연결할 때도 refresh token을 새로 받는다.
                ctx.Response.Redirect(ctx.RedirectUri + "&prompt=consent&include_granted_scopes=true");
                return Task.CompletedTask;
            };
            options.Events.OnCreatingTicket = async ctx =>
            {
                void Back(string query) => ctx.Properties.RedirectUri = "/?" + query + "#settings";
                if (!ctx.Properties.Items.TryGetValue("link_user_id", out var raw) || !Guid.TryParse(raw, out var userId))
                {
                    Back("error=google_connect_failed");
                    return;
                }
                var granted = ctx.TokenResponse.Response?.RootElement.TryGetProperty("scope", out var s) == true ? s.GetString() : null;
                if (!GoogleVaultService.HasAllScopes(granted) || string.IsNullOrEmpty(ctx.RefreshToken))
                {
                    Back("error=google_scope_missing");
                    return;
                }
                var vault = ctx.HttpContext.RequestServices.GetRequiredService<IGoogleVaultService>();
                var saved = await vault.SaveAsync(userId, ctx.RefreshToken, ctx.AccessToken, ctx.ExpiresIn, ctx.HttpContext.RequestAborted);
                Back(saved ? "linked=google" : "error=google_connect_failed");
            };
            // 로그인 쿠키를 새로 발급하지 않고 화면으로 돌려보낸다.
            options.Events.OnTicketReceived = ctx =>
            {
                ctx.Response.Redirect(ctx.ReturnUri ?? "/");
                ctx.HandleResponse();
                return Task.CompletedTask;
            };
            // 동의 화면에서 [취소]했거나 state가 맞지 않을 때
            options.Events.OnRemoteFailure = ctx =>
            {
                ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(GoogleVaultAuthentication))
                    .LogInformation(ctx.Failure, "Google vault connect was not completed");
                ctx.Response.Redirect("/?error=google_connect_failed#settings");
                ctx.HandleResponse();
                return Task.CompletedTask;
            };
        });
}

public sealed class GoogleVaultService(HttpClient http, IUserRepository users, IMemoryCache cache,
    IOptions<GoogleOptions> options, ILogger<GoogleVaultService> logger) : IGoogleVaultService
{
    public const string Scheme = "GoogleVault";
    public const string CallbackPath = "/api/me/vault/google/callback";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    // 일정 추가·수정·삭제와 Puzzle이 만든 문서만 다룬다 (calendar 전체·drive 전체 권한은 받지 않음)
    public static readonly string[] Scopes =
    [
        "https://www.googleapis.com/auth/calendar.events",
        "https://www.googleapis.com/auth/drive.file",
    ];

    // Google 동의 화면에서 사용자가 일부 권한의 체크를 풀 수 있으므로 실제로 받은 권한을 확인한다.
    public static bool HasAllScopes(string? granted)
    {
        var set = (granted ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return Scopes.All(set.Contains);
    }

    private static string Key(Guid userId) => $"google-vault:{userId}";

    public async Task<bool> SaveAsync(Guid userId, string refreshToken, string? accessToken, TimeSpan? expiresIn, CancellationToken ct)
    {
        cache.Remove(Key(userId));
        if (!await users.SaveGoogleVaultTokenAsync(userId, refreshToken, ct)) return false;
        if (accessToken is not null && expiresIn is { } ttl) Remember(userId, accessToken, ttl);
        return true;
    }

    public async Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken ct)
    {
        if (cache.TryGetValue(Key(userId), out string? cached)) return cached;
        var refresh = await users.GetGoogleVaultTokenAsync(userId, ct);
        if (refresh is null) return null;

        var o = options.Value;
        using var res = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = o.VaultId,
            ["client_secret"] = o.VaultSecret,
            ["refresh_token"] = refresh,
            ["grant_type"] = "refresh_token",
        }), ct);
        using var body = Parse(await res.Content.ReadAsStringAsync(ct));

        if (res.StatusCode == HttpStatusCode.BadRequest && body is not null
            && body.RootElement.TryGetProperty("error", out var error) && error.GetString() == "invalid_grant")
        {
            // 사용자가 Google 계정 설정에서 권한을 끊었거나 토큰이 만료됨 → 연결 끊김으로 표시해 다시 연결하게 한다.
            logger.LogInformation("Google vault token for {UserId} is no longer valid; clearing it", userId);
            await users.RevokeVaultAsync(userId, "google", ct);
            return null;
        }
        if (!res.IsSuccessStatusCode || body is null
            || !body.RootElement.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } token)
            throw new HttpRequestException("GOOGLE_TOKEN_REFRESH_FAILED", null, res.StatusCode);

        var seconds = body.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
        Remember(userId, token, TimeSpan.FromSeconds(seconds));
        return token;
    }

    public async Task<bool> DisconnectAsync(Guid userId, CancellationToken ct)
    {
        cache.Remove(Key(userId));
        var refresh = await users.GetGoogleVaultTokenAsync(userId, ct);
        if (refresh is not null)
        {
            try
            {
                using var res = await http.PostAsync(RevokeEndpoint,
                    new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refresh }), ct);
                if (!res.IsSuccessStatusCode)
                    logger.LogWarning("Google token revoke returned {Status} for {UserId}", (int)res.StatusCode, userId);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // 금고에서 지우는 것이 우선이다. Google 쪽 취소는 실패해도 계속한다.
                logger.LogWarning(ex, "Google token revoke failed for {UserId}", userId);
            }
        }
        return await users.RevokeVaultAsync(userId, "google", ct);
    }

    private static JsonDocument? Parse(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
    }

    // 만료 1분 전까지만 재사용한다.
    private void Remember(Guid userId, string token, TimeSpan ttl)
    {
        var keep = ttl - TimeSpan.FromMinutes(1);
        if (keep > TimeSpan.Zero) cache.Set(Key(userId), token, keep);
    }
}
