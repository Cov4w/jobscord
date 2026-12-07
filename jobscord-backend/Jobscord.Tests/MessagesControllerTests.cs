using System.Security.Claims;
using Jobscord.Shared.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RtcServer.Constants;
using RtcServer.Controllers;
using RtcServer.Models;
using RtcServer.Repositories;

namespace Jobscord.Tests;

public sealed class MessagesControllerTests
{
    private static MessagesController CreateController(
        IMessageRepository messages,
        IWorkspaceMembershipRepository membership,
        Guid userId)
    {
        return new MessagesController(messages, membership)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                    ], "jwt"))
                }
            }
        };
    }

    [Fact]
    public async Task GetWorkspaceMessages_ReturnsForbidWhenNotMember()
    {
        var repo = new FakeMessageRepository();
        var controller = CreateController(repo, new FakeMembershipRepository(false), Guid.NewGuid());

        var result = await controller.GetWorkspaceMessages(Guid.NewGuid(), 50, CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Theory]
    [InlineData(-10, ChatConstraints.MinMessageLimit)]
    [InlineData(0, ChatConstraints.MinMessageLimit)]
    [InlineData(25, 25)]
    [InlineData(9999, ChatConstraints.MaxMessageLimit)]
    public async Task GetWorkspaceMessages_ClampsLimit(int requestedLimit, int expectedLimit)
    {
        var repo = new FakeMessageRepository();
        var controller = CreateController(repo, new FakeMembershipRepository(true), Guid.NewGuid());

        var result = await controller.GetWorkspaceMessages(Guid.NewGuid(), requestedLimit, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(expectedLimit, repo.LastLimit);
    }

    [Fact]
    public async Task GetDirectMessages_MarksReadAndClampsLimit()
    {
        var repo = new FakeMessageRepository();
        var myId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var controller = CreateController(repo, new FakeMembershipRepository(true), myId);

        var result = await controller.GetDirectMessages(otherId, 500, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        Assert.True(repo.MarkedAsRead);
        Assert.Equal(ChatConstraints.MaxMessageLimit, repo.LastLimit);
    }

    private sealed class FakeMessageRepository : IMessageRepository
    {
        public int LastLimit { get; private set; }
        public bool MarkedAsRead { get; private set; }

        public Task<IReadOnlyList<WorkspaceMessageDto>> GetWorkspaceMessagesAsync(Guid workspaceId, int limit, CancellationToken ct = default)
        {
            LastLimit = limit;
            return Task.FromResult<IReadOnlyList<WorkspaceMessageDto>>([]);
        }

        public Task MarkDirectMessagesAsReadAsync(Guid senderId, Guid receiverId, CancellationToken ct = default)
        {
            MarkedAsRead = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DirectMessageDto>> GetDirectMessagesAsync(Guid userId, Guid otherUserId, int limit, CancellationToken ct = default)
        {
            LastLimit = limit;
            return Task.FromResult<IReadOnlyList<DirectMessageDto>>([]);
        }

        public Task<WorkspaceMessageDto> CreateWorkspaceMessageAsync(Guid workspaceId, Guid senderId, string content, CancellationToken ct = default) =>
            Task.FromResult(new WorkspaceMessageDto(1, workspaceId, senderId, content, DateTime.UtcNow));

        public Task<DirectMessageDto> CreateDirectMessageAsync(Guid senderId, Guid receiverId, string content, CancellationToken ct = default) =>
            Task.FromResult(new DirectMessageDto(1, senderId, receiverId, content, false, DateTime.UtcNow));
    }

    private sealed class FakeMembershipRepository(bool isMember) : IWorkspaceMembershipRepository
    {
        public Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult(isMember);
    }
}
