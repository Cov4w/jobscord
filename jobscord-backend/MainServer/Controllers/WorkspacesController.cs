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
    IWorkspaceMembershipRepository membership,
    IHostEnvironment environment) : ControllerBase
{
    private const int MaxWorkspaceNameLength = 50;
    private const int MaxRepositoryUrlLength = 500;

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

        if (!TryNormalizeRepositoryUrl(req.RepositoryUrl, out var repositoryUrl, out var error))
            return BadRequest(new { message = error });

        return Ok(await workspaces.CreateAsync(User.GetRequiredUserId(), name, repositoryUrl, ct));
    }

    // 워크스페이스 연동 레포지토리 주소 등록/수정 (빈 값이면 해제)
    [HttpPut("{workspaceId:guid}/repository")]
    public async Task<IActionResult> UpdateRepository(
        Guid workspaceId,
        UpdateWorkspaceRepositoryRequest req,
        CancellationToken ct)
    {
        if (!await membership.IsMemberAsync(workspaceId, User.GetRequiredUserId(), ct))
            return Forbid();

        if (!TryNormalizeRepositoryUrl(req.RepositoryUrl, out var repositoryUrl, out var error))
            return BadRequest(new { message = error });

        var updated = await workspaces.UpdateRepositoryUrlAsync(workspaceId, repositoryUrl, ct);
        return updated is null
            ? NotFound(new { message = "존재하지 않는 워크스페이스입니다." })
            : Ok(updated);
    }

    private static bool TryNormalizeRepositoryUrl(string? raw, out string? normalized, out string? error)
    {
        normalized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxRepositoryUrlLength)
        {
            error = $"레포지토리 주소는 {MaxRepositoryUrlLength}자 이하로 입력하세요.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "레포지토리 주소는 http:// 또는 https://로 시작하는 올바른 URL이어야 합니다.";
            return false;
        }

        normalized = trimmed;
        return true;
    }

    // 워크스페이스 ID(초대 코드)로 참가
    [HttpPost("{workspaceId:guid}/join")]
    public async Task<IActionResult> Join(Guid workspaceId, CancellationToken ct)
    {
        if (!environment.IsDevelopment()) return StatusCode(410, new { error = "DIRECT_JOIN_DISABLED" });
        var ws = await workspaces.JoinAsync(workspaceId, User.GetRequiredUserId(), ct);
        return ws is null
            ? NotFound(new { message = "존재하지 않는 워크스페이스입니다." })
            : Ok(ws);
    }

    // 워크스페이스 멤버 목록 (멤버만 조회 가능, 이메일·login 비노출)
    [HttpGet("{workspaceId:guid}/members")]
    public async Task<IActionResult> Members(Guid workspaceId, CancellationToken ct)
    {
        if (!await membership.IsMemberAsync(workspaceId, User.GetRequiredUserId(), ct))
            return Forbid();

        return Ok((await workspaces.GetMembersAsync(workspaceId, ct))
            .Select(u => new PublicUserDto(u.Id, u.Name, u.AvatarUrl))
            .ToList());
    }

    private Guid Actor => User.GetRequiredUserId();

    [HttpPut("{workspaceId:guid}/pms"), Mutation]
    public async Task<IActionResult> UpdatePms(Guid workspaceId, PmRequest req, CancellationToken ct)
    {
        if (req.UserIds is null) return BadRequest();
        var ids = req.UserIds.Distinct().ToArray();
        var error = await workspaces.UpdatePmsAsync(workspaceId, Actor, ids, ct);
        return error switch
        {
            "FORBIDDEN" => Forbid(),
            "INVALID_MEMBER" => BadRequest(),
            null => Ok(new { user_ids = ids }),
            _ => Conflict(new { error })
        };
    }

    private static object Link(Invite invite) =>
        new { invite_id = invite.Id, url = $"/invites/{invite.Id}", expires_at = invite.ExpiresAt };

    [HttpPost("{workspaceId:guid}/invites"), Mutation]
    public async Task<IActionResult> Invite(Guid workspaceId, InviteRequest req, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        if (req.ExpiresAt <= DateTimeOffset.UtcNow || req.ExpiresAt == DateTimeOffset.MaxValue) return BadRequest();
        var invite = await workspaces.IssueAsync(workspaceId, req.ExpiresAt.UtcDateTime, null, ct);
        return invite is null ? BadRequest() : StatusCode(201, Link(invite));
    }

    [HttpDelete("{workspaceId:guid}/invites/{inviteId:guid}"), Mutation]
    public async Task<IActionResult> Cancel(Guid workspaceId, Guid inviteId, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        return await workspaces.CancelAsync(workspaceId, inviteId, ct) ? NoContent() : NotFound();
    }

    [HttpPost("/api/invites/{inviteId:guid}/reissue-requests"), Mutation]
    public Task<IActionResult> RequestReissue(Guid inviteId, CancellationToken ct) => RequestInvite(inviteId, true, ct);

    [HttpPost("/api/invites/{inviteId:guid}/join-requests"), Mutation]
    public Task<IActionResult> RequestJoin(Guid inviteId, CancellationToken ct) => RequestInvite(inviteId, false, ct);

    private async Task<IActionResult> RequestInvite(Guid inviteId, bool reissue, CancellationToken ct)
    {
        var id = await workspaces.RequestAsync(inviteId, Actor, reissue, ct);
        if (id is null) return NotFound();
        return id == Guid.Empty ? Conflict() : Accepted(new { request_id = id });
    }

    [HttpPost("{workspaceId:guid}/reissue-requests/{requestId:guid}/approve"), Mutation]
    public async Task<IActionResult> ApproveReissue(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        var invite = await workspaces.IssueAsync(workspaceId, null, requestId, ct);
        return invite is null ? Conflict() : Ok(Link(invite));
    }

    [HttpPost("{workspaceId:guid}/join-requests/{requestId:guid}/approve"), Mutation]
    public async Task<IActionResult> ApproveJoin(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        var id = await workspaces.ApproveJoinAsync(workspaceId, requestId, ct);
        return id is null ? Conflict() : Ok(new { user_id = id });
    }

    [HttpPost("{workspaceId:guid}/archive"), Mutation]
    public async Task<IActionResult> Archive(Guid workspaceId, ArchiveRequest req, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        var category = req.Category?.Trim();
        if (string.IsNullOrEmpty(category) || category.Length > 50 || category.Contains('\0')) return BadRequest();
        return await workspaces.ArchiveAsync(workspaceId, category, ct)
            ? Ok(new { workspace_id = workspaceId, category }) : Conflict();
    }

    [HttpGet("{workspaceId:guid}/ai-config")]
    public async Task<IActionResult> GetAiConfig(Guid workspaceId, CancellationToken ct) =>
        await workspaces.AiConfigAsync(workspaceId, Actor, null, ct) is { } config ? Ok(config) : Forbid();

    [HttpPatch("{workspaceId:guid}/ai-config"), Mutation]
    public async Task<IActionResult> UpdateAiConfig(Guid workspaceId, AiConfigRequest req, CancellationToken ct)
    {
        if (!await workspaces.IsPmAsync(workspaceId, Actor, ct)) return Forbid();
        if (req.Provider != "local_pc2" || req.Model != "qwen4") return BadRequest();
        return await workspaces.AiConfigAsync(workspaceId, Actor, req, ct) is { } config ? Ok(config) : Forbid();
    }
}
