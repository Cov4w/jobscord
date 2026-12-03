using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/users")]
[Authorize]
public class UsersController(UserRepository users) : ControllerBase
{
    // DM 상대 목록 및 메시지 발신자 이름 표시용
    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await users.GetAllAsync());
}
