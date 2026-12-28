using MainServer.Models;

namespace MainServer.Repositories;

public interface IJoinRequestRepository
{
    Task<IReadOnlyList<PendingRequest>> ListAsync(Guid workspaceId, bool reissue, CancellationToken ct);
    Task<bool> RejectAsync(Guid workspaceId, Guid requestId, CancellationToken ct);
}
