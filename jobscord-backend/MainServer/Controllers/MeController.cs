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

        return Ok(new MeResponse(me, rtcOptions.Value.BaseUrl));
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
