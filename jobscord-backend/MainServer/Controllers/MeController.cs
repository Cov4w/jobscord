using MainServer.Models;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/me")]
[Authorize]
public class MeController(UserRepository users, JwtTokenService jwt, IConfiguration config) : ControllerBase
{
    // 로그인 상태 확인 + 내 정보 + RtcServer 주소
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var me = await users.GetAsync(User.GetUserId());
        if (me is null) return Unauthorized();

        return Ok(new MeResponse(me, config["RtcServer:BaseUrl"] ?? "http://localhost:5130"));
    }

    // RtcServer(SignalR / 메시지 API) 접속용 JWT 발급
    [HttpPost("rtc-token")]
    public IActionResult RtcToken()
    {
        var (token, expiresAt) = jwt.Issue(User.GetUserId(), User.Identity?.Name ?? "");
        return Ok(new RtcTokenResponse(token, expiresAt));
    }
}
