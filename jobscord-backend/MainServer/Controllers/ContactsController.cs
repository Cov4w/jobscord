using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

// WBS 4.4 연락처 (FN-005~007) · API 명세서 §3
[ApiController, Authorize]
public sealed class ContactsController(IContactRepository contacts, IWorkspaceRepository workspaces) : ControllerBase
{
    private Guid Me => User.GetRequiredUserId();

    // ── 친구 요청 ──
    [HttpGet("api/me/contact-requests")]
    public async Task<IActionResult> Received(CancellationToken ct) => Ok(await contacts.ReceivedAsync(Me, ct));

    [HttpGet("api/me/contact-requests/sent")]
    public async Task<IActionResult> Sent(CancellationToken ct) => Ok(await contacts.SentAsync(Me, ct));

    // 가입 여부와 관계없이 항상 같은 202 빈 응답 (이메일로 가입자를 알아내지 못하게)
    [HttpPost("api/me/contact-requests"), Mutation]
    public async Task<IActionResult> Send(ContactRequestBody body, CancellationToken ct)
    {
        var email = body.Email?.Trim() ?? "";
        var message = string.IsNullOrWhiteSpace(body.Message) ? null : body.Message.Trim();
        if (!IsEmail(email)) return BadRequest(new { error = "INVALID_EMAIL" });
        if (message is { Length: > 200 }) return BadRequest(new { error = "MESSAGE_TOO_LONG" });
        await contacts.SendRequestAsync(Me, email, message, ct);
        return Accepted();
    }

    [HttpPost("api/me/contact-requests/{requestId:guid}/accept"), Mutation]
    public async Task<IActionResult> Accept(Guid requestId, CancellationToken ct) =>
        await contacts.AcceptRequestAsync(Me, requestId, ct) ? NoContent() : NotFound();

    [HttpPost("api/me/contact-requests/{requestId:guid}/reject"), Mutation]
    public async Task<IActionResult> Reject(Guid requestId, CancellationToken ct) =>
        await contacts.RejectRequestAsync(Me, requestId, ct) ? NoContent() : NotFound();

    // ── 상호 연락처 ──
    [HttpGet("api/me/contacts")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await contacts.ContactsAsync(Me, ct));

    [HttpDelete("api/me/contacts/{userId:guid}"), Mutation]
    public async Task<IActionResult> Remove(Guid userId, CancellationToken ct)
    {
        await contacts.RemoveContactAsync(Me, userId, ct);
        return NoContent();
    }

    // ── 차단 ──
    [HttpGet("api/me/blocks")]
    public async Task<IActionResult> Blocks(CancellationToken ct) => Ok(await contacts.BlocksAsync(Me, ct));

    [HttpGet("api/me/blocks/{userId:guid}")]
    public async Task<IActionResult> IsBlocked(Guid userId, CancellationToken ct) =>
        Ok(new { blocked = await contacts.IsBlockedAsync(Me, userId, ct) });

    [HttpPut("api/me/blocks/{userId:guid}"), Mutation]
    public async Task<IActionResult> Block(Guid userId, CancellationToken ct)
    {
        if (userId == Me) return BadRequest(new { error = "INVALID_TARGET" });
        return await contacts.BlockAsync(Me, userId, ct) ? NoContent() : NotFound();
    }

    [HttpDelete("api/me/blocks/{userId:guid}"), Mutation]
    public async Task<IActionResult> Unblock(Guid userId, CancellationToken ct)
    {
        await contacts.UnblockAsync(Me, userId, ct);
        return NoContent();
    }

    // ── 연락처를 팀에 초대 ──
    [HttpPost("api/workspaces/{workspaceId:guid}/contact-invitations"), Mutation]
    public async Task<IActionResult> Invite(Guid workspaceId, ContactInvitationBody body, CancellationToken ct)
    {
        if (await this.ActivePmAsync(workspaces, workspaceId, Me, ct) is { } denied) return denied;
        var (result, id) = await contacts.InviteAsync(workspaceId, Me, body.UserId, ct);
        return result switch
        {
            InviteContactResult.NotContact => BadRequest(new { error = "NOT_CONTACT" }),
            InviteContactResult.AlreadyMember => Conflict(new { error = "ALREADY_MEMBER" }),
            _ => StatusCode(StatusCodes.Status201Created, new { invitation_id = id }),
        };
    }

    [HttpGet("api/me/invitations")]
    public async Task<IActionResult> Invitations(CancellationToken ct) => Ok(await contacts.InvitationsAsync(Me, ct));

    // 수락하면 PM 최종 승인을 기다리는 가입 요청이 된다 (W/join-requests)
    [HttpPost("api/me/invitations/{invitationId:guid}/accept"), Mutation]
    public async Task<IActionResult> AcceptInvitation(Guid invitationId, CancellationToken ct) =>
        await contacts.AcceptInvitationAsync(Me, invitationId, ct) is { } requestId
            ? Accepted(new { request_id = requestId })
            : NotFound(new { error = "INVITATION_NOT_PENDING" });

    [HttpPost("api/me/invitations/{invitationId:guid}/reject"), Mutation]
    public async Task<IActionResult> RejectInvitation(Guid invitationId, CancellationToken ct) =>
        await contacts.RejectInvitationAsync(Me, invitationId, ct) ? NoContent() : NotFound();

    internal static bool IsEmail(string email) =>
        email.Length is > 2 and <= 254 && email.IndexOf('@') is var at && at > 0 && at < email.Length - 1
        && email.IndexOf('@', at + 1) < 0 && !email.Any(char.IsWhiteSpace);
}
