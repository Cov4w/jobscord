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
    IOptions<RtcServerOptions> rtcOptions) : ControllerBase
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
}
