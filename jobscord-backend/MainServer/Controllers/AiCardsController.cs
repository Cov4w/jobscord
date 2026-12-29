using System.Text.Json;
using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using MainServer.Models;
using MainServer.Repositories;
using MainServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MainServer.Controllers;

[ApiController, Authorize, Route("api/workspaces/{workspaceId:guid}/ai-cards")]
public sealed class AiCardsController(IWorkspaceMembershipRepository members, IAiCardRepository cards,
    IAiCardExecutionService execution) : ControllerBase
{
    private Task<bool> IsMember(Guid workspaceId, CancellationToken ct) =>
        members.IsMemberAsync(workspaceId, User.GetRequiredUserId(), ct);

    private ConflictObjectResult VersionConflict() => Conflict(new { error = "VERSION_CONFLICT" });
    private static ApprovalCard WithView(ApprovalCard card) => card.view is null ? card with { view = CardView.From(card) } : card;

    [HttpGet]
    public async Task<IActionResult> List(Guid workspaceId, string? status, string? source_type, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        var list = await cards.ListAsync(workspaceId, status, source_type, ct);
        return Ok(list.Select(WithView).ToList());
    }

    [HttpGet("{cardId:guid}")]
    public async Task<IActionResult> Detail(Guid workspaceId, Guid cardId, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        var detail = await cards.GetAsync(workspaceId, cardId, ct);
        return detail is null ? NotFound() : Ok(detail with { card = WithView(detail.card) });
    }

    [HttpPatch("{cardId:guid}"), Mutation]
    public async Task<IActionResult> Patch(Guid workspaceId, Guid cardId, EditCard request, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        if (request.expected_version <= 0 || request.form is not { ValueKind: JsonValueKind.Object }) return BadRequest();
        var card = await cards.UpdateAsync(workspaceId, cardId, request, false, ct);
        return card is null ? VersionConflict() : Ok(WithView(card));
    }

    [HttpPost("{cardId:guid}/approve"), Mutation]
    public async Task<IActionResult> Approve(Guid workspaceId, Guid cardId, EditCard request, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        if (request.form is { ValueKind: not JsonValueKind.Object }) return BadRequest();
        var detail = await cards.GetAsync(workspaceId, cardId, ct);
        if (detail?.card.status != "pending" || detail.card.version != request.expected_version) return VersionConflict();
        var assignee = detail.card.assignee_id;
        if (request.form is { } form && form.TryGetProperty("assignee_id", out var id))
        {
            if (id.ValueKind != JsonValueKind.String) return BadRequest();
            assignee = id.GetString();
        }
        else if (detail.form.ValueKind == JsonValueKind.Object &&
                 detail.form.TryGetProperty("assignee_id", out var stored) && stored.ValueKind == JsonValueKind.String && stored.ValueEquals("UNASSIGNED"))
            assignee = "UNASSIGNED";
        if (assignee == "UNASSIGNED") return BadRequest(new { error = "UNASSIGNED" });
        var card = await cards.UpdateAsync(workspaceId, cardId, request, true, ct);
        return card is null ? VersionConflict() : await Execute(card, ct);
    }

    [HttpPost("{cardId:guid}/reject"), Mutation]
    public async Task<IActionResult> Reject(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        var card = await cards.RejectAsync(workspaceId, cardId, request, ct);
        return card is null ? VersionConflict() : Ok(WithView(card));
    }

    [HttpPost("{cardId:guid}/correct"), Mutation]
    public async Task<IActionResult> Correct(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        var card = await cards.CorrectAsync(workspaceId, cardId, request, ct);
        return card is null ? VersionConflict() : Ok(WithView(card));
    }

    [HttpPost("{cardId:guid}/retry"), Mutation]
    public async Task<IActionResult> Retry(Guid workspaceId, Guid cardId, RetryCard request, CancellationToken ct)
    {
        if (!await IsMember(workspaceId, ct)) return Forbid();
        var card = await cards.RetryAsync(workspaceId, cardId, request, ct);
        return card is null ? VersionConflict() : await Execute(card, ct, retry: true);
    }

    private async Task<IActionResult> Execute(ApprovalCard card, CancellationToken ct, bool retry = false)
    {
        var outcome = await execution.ExecuteAsync(card, User.GetRequiredUserId(), ct);
        if (retry && outcome.BlockedUnknownResult) return Conflict(new { error = "UNKNOWN_RESULT" });
        var resultCard = WithView(outcome.Card with { execution_status = outcome.ExecutionStatus });
        return Accepted(new
        {
            card = resultCard, event_id = resultCard.IdempotencyKey,
            execution_status = outcome.ExecutionStatus, result_id = outcome.ResultId, error = outcome.ErrorCode
        });
    }
}
