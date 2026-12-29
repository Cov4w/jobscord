using System.Text.Json;
using Jobscord.Shared.Security;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Xunit;

namespace Jobscord.Tests;

public class ContactsControllerTests
{
    private readonly Contacts repo = new();
    private readonly Pm pm = new();
    private readonly ContactsController controller;
    private readonly Guid me = Guid.NewGuid();

    public ContactsControllerTests() =>
        controller = new(repo, pm) { ControllerContext = MeControllerTests.Context(me) };

    [Theory]
    [InlineData("friend@example.com", null, StatusCodes.Status202Accepted)]
    [InlineData("  friend@example.com ", "안녕하세요", StatusCodes.Status202Accepted)]
    [InlineData("not-an-email", null, StatusCodes.Status400BadRequest)]
    [InlineData("a@b@c", null, StatusCodes.Status400BadRequest)]
    [InlineData("@example.com", null, StatusCodes.Status400BadRequest)]
    [InlineData("friend@", null, StatusCodes.Status400BadRequest)]
    [InlineData("fri end@example.com", null, StatusCodes.Status400BadRequest)]
    [InlineData("", null, StatusCodes.Status400BadRequest)]
    public async Task SendValidatesEmail(string email, string? message, int status)
    {
        var result = (IStatusCodeActionResult)await controller.Send(new(email, message), default);
        Assert.Equal(status, result.StatusCode);
        if (status == StatusCodes.Status202Accepted) Assert.Equal(email.Trim(), repo.SentTo);
    }

    [Fact]
    public async Task SendRejectsLongMessage()
    {
        var result = Assert.IsType<BadRequestObjectResult>(await controller.Send(new("a@b.c", new string('가', 201)), default));
        Assert.Equal("MESSAGE_TOO_LONG", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
        Assert.Null(repo.SentTo);
    }

    [Fact]
    public void BodyRejectsUnknownFields() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContactRequestBody>("""{"email":"a@b.c","user_id":"x"}""", JsonSerializerOptions.Web));

    [Fact]
    public async Task CannotBlockSelf() =>
        Assert.IsType<BadRequestObjectResult>(await controller.Block(me, default));

    [Fact]
    public async Task BlockUnknownUserIs404() =>
        Assert.IsType<NotFoundResult>(await controller.Block(Guid.NewGuid(), default));

    [Fact]
    public async Task AcceptMissingRequestIs404() =>
        Assert.IsType<NotFoundResult>(await controller.Accept(Guid.NewGuid(), default));

    [Fact]
    public async Task OnlyPmCanInvite()
    {
        Assert.IsType<ForbidResult>(await controller.Invite(Guid.NewGuid(), new(Guid.NewGuid()), default));
        Assert.Equal(0, repo.Invites);
    }

    // 완료한 워크스페이스에는 PM도 초대할 수 없다 (409 WORKSPACE_COMPLETED)
    [Fact]
    public async Task NoInviteToCompletedWorkspace()
    {
        pm.Allowed = pm.Completed = true;
        var result = Assert.IsType<ConflictObjectResult>(await controller.Invite(Guid.NewGuid(), new(Guid.NewGuid()), default));
        Assert.Equal("WORKSPACE_COMPLETED", JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
        Assert.Equal(0, repo.Invites);
    }

    [Theory]
    [InlineData(InviteContactResult.Created, StatusCodes.Status201Created)]
    [InlineData(InviteContactResult.NotContact, StatusCodes.Status400BadRequest)]
    [InlineData(InviteContactResult.AlreadyMember, StatusCodes.Status409Conflict)]
    public async Task InviteResults(InviteContactResult outcome, int status)
    {
        pm.Allowed = true;
        repo.InviteOutcome = outcome;
        var result = (IStatusCodeActionResult)await controller.Invite(Guid.NewGuid(), new(Guid.NewGuid()), default);
        Assert.Equal(status, result.StatusCode);
    }

    [Fact]
    public async Task AcceptInvitationReturnsJoinRequest()
    {
        Assert.IsType<NotFoundObjectResult>(await controller.AcceptInvitation(Guid.NewGuid(), default));
        repo.JoinRequest = Guid.NewGuid();
        var result = Assert.IsType<AcceptedResult>(await controller.AcceptInvitation(Guid.NewGuid(), default));
        Assert.Equal(repo.JoinRequest, JsonSerializer.SerializeToElement(result.Value).GetProperty("request_id").GetGuid());
    }

    private sealed class Pm : IWorkspaceRepository
    {
        public bool Allowed;
        public bool Completed;
        public Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult(Allowed);
        public Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
            Task.FromResult<WorkspaceAccess?>(new(Allowed, Completed));
        public Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceListItem>> GetMineAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceMember>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Contacts : IContactRepository
    {
        public string? SentTo;
        public int Invites;
        public InviteContactResult InviteOutcome;
        public Guid? JoinRequest;

        public Task SendRequestAsync(Guid senderId, string email, string? message, CancellationToken ct)
        {
            SentTo = email;
            return Task.CompletedTask;
        }
        public Task<(InviteContactResult Result, Guid InvitationId)> InviteAsync(Guid workspaceId, Guid inviterId, Guid inviteeId, CancellationToken ct)
        {
            Invites++;
            return Task.FromResult((InviteOutcome, Guid.NewGuid()));
        }
        public Task<Guid?> AcceptInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct) => Task.FromResult(JoinRequest);
        public Task<bool> AcceptRequestAsync(Guid userId, Guid requestId, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> BlockAsync(Guid userId, Guid targetId, CancellationToken ct) => Task.FromResult(false);
        public Task<IReadOnlyList<ReceivedContactRequest>> ReceivedAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SentContactRequest>> SentAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RejectRequestAsync(Guid userId, Guid requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContactUser>> ContactsAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveContactAsync(Guid userId, Guid contactId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ContactUser>> BlocksAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsBlockedAsync(Guid userId, Guid targetId, CancellationToken ct) => throw new NotSupportedException();
        public Task UnblockAsync(Guid userId, Guid targetId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ReceivedInvitation>> InvitationsAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RejectInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct) => throw new NotSupportedException();
    }
}
