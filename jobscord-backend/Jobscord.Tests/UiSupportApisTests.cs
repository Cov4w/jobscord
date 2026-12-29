using System.Text.Json;
using Jobscord.Shared.Repositories;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jobscord.Tests;

public class UiSupportApisTests
{
    private readonly Guid workspace = Guid.NewGuid();
    private readonly Guid id = Guid.NewGuid();
    private readonly Stub repo = new();
    private readonly JoinRequestsController joins;
    private readonly AiCardsController cards;
    private static readonly JsonElement Form = JsonSerializer.SerializeToElement(new { title = "Meeting" });

    public UiSupportApisTests()
    {
        var context = MeControllerTests.Context(Guid.NewGuid());
        joins = new(repo, repo) { ControllerContext = context };
        cards = new(repo, repo, AiCardExecutionServiceTests.Service(repo, new())) { ControllerContext = context };
        repo.Card = new(id, workspace, "chat", JsonSerializer.SerializeToElement(Array.Empty<string>()),
            "create_event", "pending", "user", Form, null, JsonSerializer.SerializeToElement(Array.Empty<string>()), 1, "event");
    }

    private static void Conflict(IActionResult result, string error = "VERSION_CONFLICT")
    {
        var response = Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(error, JsonSerializer.SerializeToElement(response.Value).GetProperty("error").GetString());
    }

    [Fact]
    public async Task NonPmForbidden()
    {
        repo.Pm = false;
        Assert.IsType<ForbidResult>(await joins.List(workspace, default));
        Assert.IsType<ForbidResult>(await joins.Reissues(workspace, default));
        Assert.IsType<ForbidResult>(await joins.Reject(workspace, id, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PmListsRequestsWithoutEmail(bool reissue)
    {
        var result = reissue ? await joins.Reissues(workspace, default) : await joins.List(workspace, default);
        var rows = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(reissue, repo.Reissue);
        Assert.Equal("Alice", rows[0].GetProperty("name").GetString());
        Assert.False(rows[0].TryGetProperty("email", out _));
    }

    [Fact]
    public async Task RejectOnlyPending()
    {
        Assert.IsType<NoContentResult>(await joins.Reject(workspace, id, default));
        Conflict(await joins.Reject(workspace, id, default), "REQUEST_NOT_PENDING");
    }

    [Fact]
    public async Task NonMemberForbidden()
    {
        repo.Member = false;
        Assert.IsType<ForbidResult>(await cards.List(workspace, null, null, default));
        Assert.IsType<ForbidResult>(await cards.Detail(workspace, id, default));
        Assert.IsType<ForbidResult>(await cards.Patch(workspace, id, new(1, Form), default));
        Assert.IsType<ForbidResult>(await cards.Approve(workspace, id, new(1, null), default));
        Assert.IsType<ForbidResult>(await cards.Reject(workspace, id, new(1), default));
        Assert.IsType<ForbidResult>(await cards.Correct(workspace, id, new(1), default));
        Assert.IsType<ForbidResult>(await cards.Retry(workspace, id, new(1, "event"), default));
    }

    [Fact]
    public async Task ListAndDetail()
    {
        repo.Card = repo.Card with { execution_status = "failed" };
        var list = Assert.IsType<OkObjectResult>(await cards.List(workspace, "pending", "chat", default));
        var json = JsonSerializer.SerializeToElement(list.Value, JsonSerializerOptions.Web)[0];
        Assert.Equal(id, json.GetProperty("card_id").GetGuid());
        Assert.Equal("failed", json.GetProperty("execution_status").GetString());
        Assert.Equal("event_create", json.GetProperty("view").GetProperty("kind").GetString());
        Assert.Equal("Meeting", json.GetProperty("view").GetProperty("title").GetString());
        Assert.Equal("event", json.Deserialize<ApprovalCard>()!.IdempotencyKey);
        var detail = Assert.IsType<OkObjectResult>(await cards.Detail(workspace, id, default));
        var detailVal = Assert.IsType<CardDetail>(detail.Value);
        Assert.Equal(Form, detailVal.form);
        Assert.NotNull(detailVal.card.view);
        Assert.IsType<NotFoundResult>(await cards.Detail(workspace, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task PatchChecksVersion()
    {
        Assert.IsType<BadRequestResult>(await cards.Patch(workspace, id, new(0, Form), default));
        Conflict(await cards.Patch(workspace, id, new(2, Form), default));
        var result = Assert.IsType<OkObjectResult>(await cards.Patch(workspace, id, new(1, Form), default));
        Assert.Equal(2, Assert.IsType<ApprovalCard>(result.Value).version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnassignedBlocked(bool stored)
    {
        if (stored) repo.Card = repo.Card with { assignee_id = "UNASSIGNED" };
        JsonElement? form = stored ? null : JsonSerializer.SerializeToElement(new { assignee_id = "UNASSIGNED" });
        var result = Assert.IsType<BadRequestObjectResult>(await cards.Approve(workspace, id, new(1, form), default));
        Assert.Equal("UNASSIGNED", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
    }

    [Fact]
    public async Task ApprovalReturnsEventAndConflictsOnReplay()
    {
        repo.Card = repo.Card with { assignee_id = "UNASSIGNED" };
        var form = JsonSerializer.SerializeToElement(new { assignee_id = "user" });
        var result = Assert.IsType<AcceptedResult>(await cards.Approve(workspace, id, new(1, form), default));
        Assert.Equal("event", JsonSerializer.SerializeToElement(result.Value).GetProperty("event_id").GetString());
        Conflict(await cards.Approve(workspace, id, new(1, form), default));
    }

    [Fact]
    public async Task RejectChecksVersion()
    {
        Conflict(await cards.Reject(workspace, id, new(2), default));
        var result = Assert.IsType<OkObjectResult>(await cards.Reject(workspace, id, new(1, "reason"), default));
        Assert.Equal("rejected", Assert.IsType<ApprovalCard>(result.Value).status);
    }

    [Fact]
    public async Task CorrectChecksVersionAndChatSource()
    {
        Conflict(await cards.Correct(workspace, id, new(2), default));
        repo.Card = repo.Card with { source_type = "voice" };
        Conflict(await cards.Correct(workspace, id, new(1), default));
        repo.Card = repo.Card with { source_type = "chat" };
        var result = Assert.IsType<OkObjectResult>(await cards.Correct(workspace, id, new(1), default));
        var card = Assert.IsType<ApprovalCard>(result.Value);
        Assert.Equal("rejected", card.status);
        Assert.NotNull(card.view);
    }

    [Fact]
    public async Task RetryRequiresMatchingEvent()
    {
        repo.Card = repo.Card with { status = "approved" };
        Conflict(await cards.Retry(workspace, id, new(1, "wrong"), default));
        Assert.IsType<AcceptedResult>(await cards.Retry(workspace, id, new(1, "event"), default));
    }

    [Fact]
    public async Task RetryBlocksUnknownResult()
    {
        repo.Card = repo.Card with { status = "approved" };
        repo.Job = new("event", "calendar.create", "unknown_result", 0, null, "UNKNOWN_RESULT");
        Conflict(await cards.Retry(workspace, id, new(1, "event"), default), "UNKNOWN_RESULT");
    }

    internal sealed class Stub : IWorkspaceRepository, IWorkspaceMembershipRepository, IJoinRequestRepository, IAiCardRepository
    {
        public SyncJob? Job;
        public Task<SyncJob?> GetSyncJobAsync(Guid workspaceId, string idempotencyKey, CancellationToken ct) =>
            Task.FromResult(Job);

        public Task<SyncJob> UpsertSyncJobAsync(Guid workspaceId, Guid cardId, string toolName, string idempotencyKey, CancellationToken ct) =>
            Task.FromResult(Job ??= new(idempotencyKey, toolName, "queued", 0, null, null));

        public Task<ApprovalCard?> RecordExecutionResultAsync(Guid workspaceId, Guid cardId, string idempotencyKey,
            string jobStatus, string? resultId, string? lastError, CancellationToken ct)
        {
            if (Job != null) Job = Job with { Status = jobStatus, ResultId = resultId, LastError = lastError };
            if (jobStatus == "executed") Card = Card with { status = "executed" };
            return Task.FromResult<ApprovalCard?>(Card);
        }

        public bool Member = true, Pm = true, Reissue;
        private bool pending = true;
        public ApprovalCard Card = null!;
        public Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult(Member);
        public Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult(Pm);
        public Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
            Task.FromResult<WorkspaceAccess?>(Member ? new(Pm, false) : null);
        public Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<PendingRequest>> ListAsync(Guid workspaceId, bool reissue, CancellationToken ct)
        {
            Reissue = reissue;
            return Task.FromResult<IReadOnlyList<PendingRequest>>([new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Alice", null)]);
        }

        public Task<bool> RejectAsync(Guid workspaceId, Guid requestId, CancellationToken ct)
        {
            var result = pending;
            pending = false;
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<ApprovalCard>> ListAsync(Guid workspaceId, string? status, string? sourceType, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ApprovalCard>>(status == Card.status && sourceType == Card.source_type ? [Card] : []);

        public Task<CardDetail?> GetAsync(Guid workspaceId, Guid cardId, CancellationToken ct) =>
            Task.FromResult<CardDetail?>(cardId == Card.card_id ? new(Card, Card.proposal, null) : null);

        private Task<ApprovalCard?> Change(int version, string status) =>
            Task.FromResult<ApprovalCard?>(Card.version == version && Card.status == "pending"
                ? Card = Card with { version = version + 1, status = status } : null);

        public Task<ApprovalCard?> UpdateAsync(Guid workspaceId, Guid cardId, EditCard edit, bool approve, CancellationToken ct) =>
            Change(edit.expected_version, approve ? "approved" : "pending");

        public Task<ApprovalCard?> RejectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct) =>
            Change(request.expected_version, "rejected");

        public Task<ApprovalCard?> CorrectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct) =>
            Card.source_type == "chat" ? Change(request.expected_version, "rejected") : Task.FromResult<ApprovalCard?>(null);

        public Task<ApprovalCard?> RetryAsync(Guid workspaceId, Guid cardId, RetryCard request, CancellationToken ct) =>
            Task.FromResult(Card.status == "approved" && Card.version == request.expected_version &&
                Card.IdempotencyKey == request.event_id ? Card : null);

        public Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct) => throw new NotSupportedException();
        public Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceListItem>> GetMineAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceMember>> GetMembersAsync(Guid workspaceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct) => throw new NotSupportedException();
    }
}
