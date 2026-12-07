namespace Jobscord.Shared.Repositories;

public interface IWorkspaceMembershipRepository
{
    Task<bool> IsMemberAsync(Guid workspaceId, Guid userId, CancellationToken ct = default);
}
