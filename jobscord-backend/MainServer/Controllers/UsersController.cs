using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public sealed class UsersController(IUserRepository users) : ControllerBase
{
    // DM 상대 목록 및 메시지 발신자 이름 표시용 (이메일·login 비노출)
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct) =>
        Ok((await users.GetVisibleAsync(User.GetRequiredUserId(), ct))
            .Select(u => new PublicUserDto(u.Id, u.Name, u.AvatarUrl))
            .ToList());
}
