using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController]
[Route("api/workspaces")]
[Authorize]
public sealed class WorkspacesController(
    IWorkspaceRepository workspaces,
    IWorkspaceMembershipRepository membership,
    IHostEnvironment environment,
    IContactRepository contacts,
    IRtcEventPublisher rtcEvents) : ControllerBase
{
    private const int MaxWorkspaceNameLength = 50;
    private const int MaxRepositoryUrlLength = 500;
    private const int MaxCreateInvites = 50;

    // 내가 속한 워크스페이스 목록 (완료한 워크스페이스 포함, my_role·status)
    [HttpGet]
    public async Task<IActionResult> GetMine(CancellationToken ct) =>
        Ok(await workspaces.GetMineAsync(User.GetRequiredUserId(), ct));

    // 워크스페이스 생성 (FN-002·FN-004): 만든 사람이 PM, 기본 채널 생성,
    // 고른 상호 연락처에게 초대 발송. 초대가 일부 실패해도 생성은 유지하고 실패한 사람을 알려준다.
    [HttpPost]
    public async Task<IActionResult> Create(CreateWorkspaceRequest req, CancellationToken ct)
    {
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxWorkspaceNameLength)
            return BadRequest(new { message = $"이름은 1~{MaxWorkspaceNameLength}자로 입력하세요." });

        if (!TryNormalizeRepositoryUrl(req.RepositoryUrl, out var repositoryUrl, out var error))
            return BadRequest(new { message = error });

        var me = User.GetRequiredUserId();
        var invitees = (req.InviteUserIds ?? []).Where(id => id != me).Distinct().ToArray();
        if (invitees.Length > MaxCreateInvites)
            return BadRequest(new { message = $"한 번에 {MaxCreateInvites}명까지 초대할 수 있습니다." });

        var ws = await workspaces.CreateAsync(me, name, repositoryUrl, ct);
        var failed = new List<Guid>();
        foreach (var id in invitees)
            if ((await contacts.InviteAsync(ws.Id, me, id, ct)).Result != InviteContactResult.Created)
                failed.Add(id);

        return Ok(new
        {
            ws.Id, ws.Name, ws.OwnerId, ws.CreatedAt, ws.RepositoryUrl,
            my_role = "pm", status = "active", failed_invite_user_ids = failed,
        });
    }

    // 워크스페이스 연동 레포지토리 주소 등록/수정 (빈 값이면 해제)
    [HttpPut("{workspaceId:guid}/repository")]
    public async Task<IActionResult> UpdateRepository(
        Guid workspaceId,
        UpdateWorkspaceRepositoryRequest req,
        CancellationToken ct)
    {
        var access = await workspaces.AccessAsync(workspaceId, User.GetRequiredUserId(), ct);
        if (access is null) return Forbid();
        if (access.Completed) return this.Completed();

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

    // 워크스페이스 멤버 목록 (멤버만 조회 가능, 이메일·login 비노출, role은 pm 또는 member)
    [HttpGet("{workspaceId:guid}/members")]
    public async Task<IActionResult> Members(Guid workspaceId, CancellationToken ct)
    {
        if (!await membership.IsMemberAsync(workspaceId, User.GetRequiredUserId(), ct))
            return Forbid();

        return Ok((await workspaces.GetMembersAsync(workspaceId, ct))
            .Select(u => new { u.Id, u.Name, u.AvatarUrl, role = u.IsPm ? "pm" : "member" })
            .ToList());
    }

    private Guid Actor => User.GetRequiredUserId();

    [HttpPut("{workspaceId:guid}/pms"), Mutation]
    public async Task<IActionResult> UpdatePms(Guid workspaceId, PmRequest req, CancellationToken ct)
    {
        if (req.UserIds is null) return BadRequest();
        var ids = req.UserIds.Distinct().ToArray();
        var error = await workspaces.UpdatePmsAsync(workspaceId, Actor, ids, ct);
        // FN-003 PM 위임 통지. [Mutation]이 커밋한 뒤에 보내야 하므로 응답이 끝난 다음 보낸다.
        // 자기 자신을 지정하면 바뀐 것이 없고, 커밋에 실패하면 500이라 보내지 않는다.
        if (error is null && ids[0] != Actor)
            Response.OnCompleted(() =>
            {
                if (Response.StatusCode == StatusCodes.Status200OK) _ = rtcEvents.PmChangedAsync(workspaceId, ids[0]);
                return Task.CompletedTask;
            });
        return error switch
        {
            "FORBIDDEN" => Forbid(),
            "INVALID_MEMBER" => BadRequest(),
            "SINGLE_PM_REQUIRED" => BadRequest(new { error }),
            "WORKSPACE_COMPLETED" => this.Completed(),
            null => Ok(new { user_ids = ids }),
            _ => Conflict(new { error })
        };
    }

    private static object Link(Invite invite) =>
        new { invite_id = invite.Id, url = $"/invites/{invite.Id}", expires_at = invite.ExpiresAt };

    [HttpPost("{workspaceId:guid}/invites"), Mutation]
    public async Task<IActionResult> Invite(Guid workspaceId, InviteRequest req, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
        if (req.ExpiresAt <= DateTimeOffset.UtcNow || req.ExpiresAt == DateTimeOffset.MaxValue) return BadRequest();
        var invite = await workspaces.IssueAsync(workspaceId, req.ExpiresAt.UtcDateTime, null, ct);
        return invite is null ? BadRequest() : StatusCode(201, Link(invite));
    }

    [HttpDelete("{workspaceId:guid}/invites/{inviteId:guid}"), Mutation]
    public async Task<IActionResult> Cancel(Guid workspaceId, Guid inviteId, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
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
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
        var invite = await workspaces.IssueAsync(workspaceId, null, requestId, ct);
        return invite is null ? Conflict() : Ok(Link(invite));
    }

    [HttpPost("{workspaceId:guid}/join-requests/{requestId:guid}/approve"), Mutation]
    public async Task<IActionResult> ApproveJoin(Guid workspaceId, Guid requestId, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
        var id = await workspaces.ApproveJoinAsync(workspaceId, requestId, ct);
        return id is null ? Conflict() : Ok(new { user_id = id });
    }

    [HttpPost("{workspaceId:guid}/archive"), Mutation]
    public async Task<IActionResult> Archive(Guid workspaceId, ArchiveRequest req, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
        var category = req.Category?.Trim();
        if (string.IsNullOrEmpty(category) || category.Length > 50 || category.Contains('\0')) return BadRequest();
        return await workspaces.ArchiveAsync(workspaceId, category, ct)
            ? Ok(new { workspace_id = workspaceId, category }) : this.Completed();
    }

    // D-9: 완료한 워크스페이스를 PM이 다시 진행 중으로 돌린다.
    [HttpPost("{workspaceId:guid}/reopen"), Mutation]
    public async Task<IActionResult> Reopen(Guid workspaceId, CancellationToken ct)
    {
        var access = await workspaces.AccessAsync(workspaceId, Actor, ct);
        if (access is not { IsPm: true }) return Forbid();
        if (!access.Completed) return Conflict(new { error = "WORKSPACE_NOT_COMPLETED" });
        return await workspaces.ReopenAsync(workspaceId, ct)
            ? Ok(new { workspace_id = workspaceId, status = "active" })
            : Conflict(new { error = "WORKSPACE_NOT_COMPLETED" });
    }

    [HttpGet("{workspaceId:guid}/ai-config")]
    public async Task<IActionResult> GetAiConfig(Guid workspaceId, CancellationToken ct) =>
        await workspaces.AiConfigAsync(workspaceId, Actor, null, ct) is { } config ? Ok(config) : Forbid();

    [HttpPatch("{workspaceId:guid}/ai-config"), Mutation]
    public async Task<IActionResult> UpdateAiConfig(Guid workspaceId, AiConfigRequest req, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Actor, ct) is { } denied) return denied;
        if (req.Provider != "local_pc2" || req.Model != "qwen4") return BadRequest();
        return await workspaces.AiConfigAsync(workspaceId, Actor, req, ct) is { } config ? Ok(config) : Forbid();
    }
}

// 완료한 워크스페이스는 보기만 가능하다(FN-003). 변경 요청은 409 WORKSPACE_COMPLETED (재개·포트폴리오 반영 제외).
internal static class WorkspaceGuard
{
    public static IActionResult Completed(this ControllerBase controller) =>
        controller.Conflict(new { error = "WORKSPACE_COMPLETED" });

    // PM이 아니면 403, 완료한 워크스페이스면 409, 통과하면 null
    public static async Task<IActionResult?> ActivePmAsync(this ControllerBase controller,
        IWorkspaceRepository workspaces, Guid workspaceId, Guid actor, CancellationToken ct)
    {
        var access = await workspaces.AccessAsync(workspaceId, actor, ct);
        if (access is not { IsPm: true }) return controller.Forbid();
        return access.Completed ? controller.Completed() : null;
    }
}
