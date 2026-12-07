using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/workspaces")]
[Authorize]
public sealed class WorkspacesController(
    IWorkspaceRepository workspaces,
    IWorkspaceMembershipRepository membership) : ControllerBase
{
    private const int MaxWorkspaceNameLength = 50;

    // 내가 속한 워크스페이스 목록
    [HttpGet]
    public async Task<IActionResult> GetMine(CancellationToken ct) =>
        Ok(await workspaces.GetMineAsync(User.GetRequiredUserId(), ct));

    // 워크스페이스 생성 (만든 사람이 자동으로 멤버가 됨)
    [HttpPost]
    public async Task<IActionResult> Create(CreateWorkspaceRequest req, CancellationToken ct)
    {
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxWorkspaceNameLength)
            return BadRequest(new { message = $"이름은 1~{MaxWorkspaceNameLength}자로 입력하세요." });

        return Ok(await workspaces.CreateAsync(User.GetRequiredUserId(), name, ct));
    }

    // 워크스페이스 ID(초대 코드)로 참가
    [HttpPost("{workspaceId:guid}/join")]
    public async Task<IActionResult> Join(Guid workspaceId, CancellationToken ct)
    {
        var ws = await workspaces.JoinAsync(workspaceId, User.GetRequiredUserId(), ct);
        return ws is null
            ? NotFound(new { message = "존재하지 않는 워크스페이스입니다." })
            : Ok(ws);
    }

    // 워크스페이스 멤버 목록 (멤버만 조회 가능)
    [HttpGet("{workspaceId:guid}/members")]
    public async Task<IActionResult> Members(Guid workspaceId, CancellationToken ct)
    {
        if (!await membership.IsMemberAsync(workspaceId, User.GetRequiredUserId(), ct))
            return Forbid();

        return Ok(await workspaces.GetMembersAsync(workspaceId, ct));
    }
}
