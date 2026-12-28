using Jobscord.Shared.Security;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController(IUserRepository users) : ControllerBase
{
    // DM 상대 목록 및 메시지 발신자 이름 표시용 (Google 계정 · 같은 워크스페이스 멤버 한정)
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct) =>
        Ok(await users.GetVisibleAsync(User.GetRequiredUserId(), ct));
}
