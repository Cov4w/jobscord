using System.Text.Json;
using MainServer.Controllers;
using MainServer.Models;
using MainServer.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Xunit;

namespace Jobscord.Tests;

public class WorkspacesControllerTests
{
    private readonly Workspaces repo = new();
    private readonly WorkspacesController controller;
    private readonly Guid workspace = Guid.NewGuid();

    public WorkspacesControllerTests()
    {
        controller = new(repo, null!, null!) { ControllerContext = MeControllerTests.Context(repo.Members[0]) };
    }

    [Fact]
    public async Task NonPmForbidden()
    {
        repo.Pm = false;
        Assert.IsType<ForbidResult>(await controller.UpdatePms(workspace, new(repo.Members), default));
        Assert.IsType<ForbidResult>(await controller.Invite(workspace, new(DateTimeOffset.UtcNow.AddDays(1)), default));
        Assert.IsType<ForbidResult>(await controller.Archive(workspace, new("done"), default));
        Assert.IsType<ForbidResult>(await controller.UpdateAiConfig(workspace, new("local_pc2", "qwen4"), default));
        Assert.IsType<ForbidResult>(await controller.ApproveJoin(workspace, Guid.NewGuid(), default));
        Assert.IsType<ForbidResult>(await controller.ApproveReissue(workspace, Guid.NewGuid(), default));
        Assert.IsType<ForbidResult>(await controller.Cancel(workspace, Guid.NewGuid(), default));
    }

    [Theory]
    [InlineData(0, "PM_REQUIRED")]
    [InlineData(2, "PM_MAJORITY_VIOLATION")]
    [InlineData(3, "PM_MAJORITY_VIOLATION")]
    public async Task PmConflict(int count, string error)
    {
        var result = Assert.IsType<ConflictObjectResult>(await controller.UpdatePms(workspace, new(repo.Members[..count]), default));
        Assert.Equal(error, JsonSerializer.SerializeToElement(result.Value).GetProperty("error").GetString());
    }

    [Fact]
    public async Task OnlyDistinctMembers()
    {
        Assert.IsType<BadRequestResult>(await controller.UpdatePms(workspace, new([Guid.NewGuid()]), default));
        var id = repo.Members[1];
        var result = Assert.IsType<OkObjectResult>(await controller.UpdatePms(workspace, new([id, id]), default));
        Assert.Equal(id, JsonSerializer.SerializeToElement(result.Value).GetProperty("user_ids").EnumerateArray().Single().GetGuid());
    }

    [Theory]
    [InlineData(-1, 400)]
    [InlineData(1, 201)]
    public async Task InviteExpiry(int days, int status)
    {
        var result = await controller.Invite(workspace, new(DateTimeOffset.UtcNow.AddDays(days)), default);
        Assert.Equal(status, ((IStatusCodeActionResult)result).StatusCode);
    }

    [Fact]
    public async Task ArchiveTrimsCategory()
    {
        Assert.IsType<BadRequestResult>(await controller.Archive(workspace, new(" "), default));
        Assert.IsType<BadRequestResult>(await controller.Archive(workspace, new(new string('x', 51)), default));
        var result = Assert.IsType<OkObjectResult>(await controller.Archive(workspace, new(" done "), default));
        Assert.Equal("done", JsonSerializer.SerializeToElement(result.Value).GetProperty("category").GetString());
    }

    [Fact]
    public async Task LocalOnly()
    {
        Assert.IsType<BadRequestResult>(await controller.UpdateAiConfig(workspace, new("external", "qwen4"), default));
        Assert.IsType<BadRequestResult>(await controller.UpdateAiConfig(workspace, new("local_pc2", "unknown"), default));
        Assert.IsType<OkObjectResult>(await controller.UpdateAiConfig(workspace, new("local_pc2", "qwen4"), default));
    }

    private sealed class Workspaces : IWorkspaceRepository
    {
        public bool Pm = true;
        public Guid[] Members = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        public Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult(Pm);
        public Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct) =>
            Task.FromResult(Pm ? WorkspaceRepository.ValidatePms(ids, Members.ToHashSet()) : "FORBIDDEN");
        public Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct) => Task.FromResult(true);
        public Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct) =>
            Task.FromResult<Invite?>(new(Guid.NewGuid(), expiresAt!.Value));
        public Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct) =>
            Task.FromResult<AiConfig?>(new(patch!.Provider, patch.Model, true));
        public Task<IReadOnlyList<WorkspaceDto>> GetMineAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto> CreateAsync(Guid ownerId, string name, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> JoinAsync(Guid workspaceId, Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<WorkspaceDto?> UpdateRepositoryUrlAsync(Guid workspaceId, string? repositoryUrl, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetMembersAsync(Guid workspaceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> CancelAsync(Guid workspaceId, Guid inviteId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> RequestAsync(Guid inviteId, Guid userId, bool reissue, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> ApproveJoinAsync(Guid workspaceId, Guid requestId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ArchivedWorkspace>> ArchivesAsync(Guid userId, string? category, CancellationToken ct) => throw new NotSupportedException();
    }
}
