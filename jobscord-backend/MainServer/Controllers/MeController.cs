using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Options;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MainServer.Controllers;

[ApiController]
[Route("api/me")]
[Authorize]
public sealed class MeController(
    IUserRepository users,
    IJwtTokenService jwt,
    IOptions<RtcServerOptions> rtcOptions,
    IGoogleVaultService googleVault) : ControllerBase
{
    // 로그인 상태 확인 + 내 정보 + RtcServer 주소
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId)) return Unauthorized();

        var me = await users.GetAsync(userId, ct);
        if (me is null) return Unauthorized();

        var gitHubLink = await users.GetGitHubLinkAsync(userId, ct);
        return Ok(new MeResponse(me, rtcOptions.Value.BaseUrl, gitHubLink));
    }

    // 프로필 설정에서 GitHub 계정 연동 해제
    [HttpDelete("github")]
    public async Task<IActionResult> UnlinkGitHub(CancellationToken ct)
    {
        var unlinked = await users.UnlinkGitHubAsync(User.GetRequiredUserId(), ct);
        if (!unlinked)
            return BadRequest(new { message = "Google 계정이 연결된 상태에서만 GitHub 연동을 해제할 수 있습니다." });

        return NoContent();
    }

    // RtcServer(SignalR / 메시지 API) 접속용 JWT 발급
    [HttpPost("rtc-token")]
    public IActionResult RtcToken()
    {
        var userId = User.GetRequiredUserId();
        var (token, expiresAt) = jwt.Issue(userId, User.Identity?.Name ?? string.Empty);
        return Ok(new RtcTokenResponse(token, expiresAt));
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        if (!await users.DeleteAccountAsync(User.GetRequiredUserId(), ct))
            return Conflict(new { error = "SOLE_PM", message = "단독 PM인 워크스페이스가 있어 탈퇴할 수 없습니다. PM을 위임한 뒤 다시 시도해 주세요." });

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }

    [HttpGet("settings")]
    public async Task<IActionResult> Settings(CancellationToken ct) =>
        await users.SettingsAsync(User.GetRequiredUserId(), null, ct) is { } settings ? Ok(settings) : Unauthorized();

    [HttpPatch("settings"), Mutation]
    public async Task<IActionResult> UpdateSettings(SettingsPatch req, CancellationToken ct)
    {
        if (req.Llm is not null)
            return BadRequest(new { error = "WORKSPACE_AI_CONFIG_ONLY", message = "AI 모델 설정은 PM이 워크스페이스 설정(/ai-config)에서 변경합니다." });
        if (req.Language is not (null or "ko" or "en"))
            return BadRequest();
        return await users.SettingsAsync(User.GetRequiredUserId(), req, ct) is { } settings ? Ok(settings) : Unauthorized();
    }

    // WBS 4.3 · 설정 화면의 [연결하기] (form POST) → Google 동의 화면으로 302.
    // 인증 쿠키가 SameSite=Strict라 다른 사이트에서 보낸 POST에는 쿠키가 실리지 않는다.
    // Google 콜백(/api/me/vault/google/callback)은 GoogleVault 인증 핸들러가 처리한다(GoogleVaultService.cs의 AddGoogleVault).
    [HttpPost("vault/{provider}/connect")]
    public IActionResult Connect(string provider)
    {
        if (provider == "github") return Redirect("/Account/Link/GitHub");
        if (provider != "google") return BadRequest();

        var props = new AuthenticationProperties { RedirectUri = "/?linked=google#settings" };
        props.Items["link_user_id"] = User.GetRequiredUserId().ToString();
        return Challenge(props, GoogleVaultService.Scheme);
    }

    [HttpDelete("vault/{provider}"), Mutation]
    public async Task<IActionResult> Revoke(string provider, CancellationToken ct)
    {
        var id = User.GetRequiredUserId();
        if (provider is not ("google" or "github")) return BadRequest();
        var revoked = provider == "google"
            ? await googleVault.DisconnectAsync(id, ct)
            : await users.RevokeVaultAsync(id, provider, ct);
        return revoked ? NoContent() : BadRequest();
    }

    [HttpGet("archives")]
    public async Task<IActionResult> Archives([FromServices] IWorkspaceRepository workspaces,
        [FromQuery] string? category, CancellationToken ct) =>
        Ok(await workspaces.ArchivesAsync(User.GetRequiredUserId(), category?.Trim(), ct));
}
