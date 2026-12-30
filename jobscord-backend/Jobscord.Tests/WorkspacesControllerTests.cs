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
        controller = new(repo, null!, null!, null!, null!) { ControllerContext = MeControllerTests.Context(repo.Members[0]) };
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

    // FN-003·D-8: PM은 항상 1명. 0명·2명 이상은 400 SINGLE_PM_REQUIRED
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task SinglePmRequired(int count)
    {
        var result = Assert.IsType<BadRequestObjectResult>(await controller.UpdatePms(workspace, new(repo.Members[..count]), default));
        Assert.Equal("SINGLE_PM_REQUIRED", Error(result.Value));
    }

    // 두 명인 팀도 PM을 넘길 수 있다(예전 절반 규칙 폐지)
    [Fact]
    public async Task DelegateInTwoPersonTeam()
    {
        repo.Members = repo.Members[..2];
        var result = Assert.IsType<OkObjectResult>(await controller.UpdatePms(workspace, new([repo.Members[1]]), default));
        Assert.Equal(repo.Members[1], JsonSerializer.SerializeToElement(result.Value).GetProperty("user_ids").EnumerateArray().Single().GetGuid());
    }

    // 완료한 워크스페이스는 보기만 가능: PM의 변경 요청은 409 WORKSPACE_COMPLETED
    [Fact]
    public async Task CompletedWorkspaceIsReadOnly()
    {
        repo.Completed = true;
        foreach (var result in new[]
        {
            await controller.UpdatePms(workspace, new([repo.Members[1]]), default),
            await controller.Invite(workspace, new(DateTimeOffset.UtcNow.AddDays(1)), default),
            await controller.Cancel(workspace, Guid.NewGuid(), default),
            await controller.ApproveJoin(workspace, Guid.NewGuid(), default),
            await controller.ApproveReissue(workspace, Guid.NewGuid(), default),
            await controller.Archive(workspace, new("done"), default),
            await controller.UpdateAiConfig(workspace, new("local_pc2", "qwen4"), default),
            await controller.UpdateRepository(workspace, new("https://github.com/a/b"), default),
        })
            Assert.Equal("WORKSPACE_COMPLETED", Error(Assert.IsType<ConflictObjectResult>(result).Value));
    }

    // D-9: PM만 재개할 수 있고, 진행 중인 워크스페이스는 재개할 것이 없다
    [Fact]
    public async Task Reopen()
    {
        Assert.Equal("WORKSPACE_NOT_COMPLETED", Error(Assert.IsType<ConflictObjectResult>(await controller.Reopen(workspace, default)).Value));
        repo.Completed = true;
        repo.Pm = false;
        Assert.IsType<ForbidResult>(await controller.Reopen(workspace, default));
        repo.Pm = true;
        var ok = Assert.IsType<OkObjectResult>(await controller.Reopen(workspace, default));
        Assert.Equal("active", JsonSerializer.SerializeToElement(ok.Value).GetProperty("status").GetString());
        Assert.False(repo.Completed);
    }

    private static string? Error(object? value) => JsonSerializer.SerializeToElement(value).GetProperty("error").GetString();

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

    internal sealed class Workspaces : IWorkspaceRepository
    {
        public bool Pm = true, Completed;
        public Guid[] Members = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        public Task<bool> IsPmAsync(Guid workspaceId, Guid userId, CancellationToken ct) => Task.FromResult(Pm && !Completed);
        public Task<WorkspaceAccess?> AccessAsync(Guid workspaceId, Guid userId, CancellationToken ct) =>
            Task.FromResult<WorkspaceAccess?>(new(Pm, Completed));
        public Task<bool> ReopenAsync(Guid workspaceId, CancellationToken ct)
        {
            var was = Completed;
            Completed = false;
            return Task.FromResult(was);
        }
        public Task<string?> UpdatePmsAsync(Guid workspaceId, Guid actor, Guid[] ids, CancellationToken ct) =>
            Task.FromResult(!Pm ? "FORBIDDEN" : Completed ? "WORKSPACE_COMPLETED" : WorkspaceRepository.ValidatePms(ids, Members.ToHashSet()));
        public Task<bool> ArchiveAsync(Guid workspaceId, string category, CancellationToken ct) => Task.FromResult(true);
        public Task<Invite?> IssueAsync(Guid workspaceId, DateTime? expiresAt, Guid? requestId, CancellationToken ct) =>
            Task.FromResult<Invite?>(new(Guid.NewGuid(), expiresAt!.Value));
        public Task<AiConfig?> AiConfigAsync(Guid workspaceId, Guid userId, AiConfigRequest? patch, CancellationToken ct) =>
            Task.FromResult<AiConfig?>(new(patch!.Provider, patch.Model, true));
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
