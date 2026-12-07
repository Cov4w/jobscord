using System.Security.Claims;
using Jobscord.Shared.Repositories;
using Jobscord.Shared.Security;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jobscord.Tests;

public sealed class WorkspacesControllerTests
{
    private static WorkspacesController CreateController(
        IWorkspaceRepository repo,
        IWorkspaceMembershipRepository membership,
        Guid userId)
    {
        var controller = new WorkspacesController(repo, membership)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimsPrincipalExtensions.UserIdClaim, userId.ToString())
                    ], "test"))
                }
            }
        };
        return controller;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_ReturnsBadRequestWhenNameIsEmpty(string name)
    {
        var controller = CreateController(new FakeWorkspaceRepository(), new FakeMembershipRepository(true), Guid.NewGuid());

        var result = await controller.Create(new CreateWorkspaceRequest(name), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Create_ReturnsBadRequestWhenNameExceedsMaxLength()
    {
        var controller = CreateController(new FakeWorkspaceRepository(), new FakeMembershipRepository(true), Guid.NewGuid());
        var tooLong = new string('a', 51);

        var result = await controller.Create(new CreateWorkspaceRequest(tooLong), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Members_ReturnsForbidWhenNotMember()
    {
        var controller = CreateController(new FakeWorkspaceRepository(), new FakeMembershipRepository(false), Guid.NewGuid());

        var result = await controller.Members(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task Join_ReturnsNotFoundWhenWorkspaceMissing()
    {
        var controller = CreateController(new FakeWorkspaceRepository(), new FakeMembershipRepository(false), Guid.NewGuid());

        var result = await controller.Join(Guid.NewGuid(), CancellationToken.None);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    private sealed class FakeWorkspaceRepository : IWorkspaceRepository
    {
        public Task<IReadOnlyList<WorkspaceDto>> GetMineAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceDto>>([]);

        public Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, CancellationToken ct = default) =>
            Task.FromResult(new WorkspaceDto(Guid.NewGuid(), name, ownerId, DateTime.UtcNow));

        public Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult<WorkspaceDto?>(null);

        public Task<IReadOnlyList<UserDto>> GetMembersAsync(Guid workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserDto>>([]);
    }

    private sealed class FakeMembershipRepository(bool isMember) : IWorkspaceMembershipRepository
    {
        public Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct = default) =>
            Task.FromResult(isMember);
    }
}
