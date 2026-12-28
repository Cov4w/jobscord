using MainServer.Models;

namespace MainServer.Repositories;

public interface IAiCardRepository
{
    Task<IReadOnlyList<ApprovalCard>> ListAsync(Guid workspaceId, string? status, string? sourceType, CancellationToken ct);
    Task<CardDetail?> GetAsync(Guid workspaceId, Guid cardId, CancellationToken ct);
    Task<ApprovalCard?> UpdateAsync(Guid workspaceId, Guid cardId, EditCard edit, bool approve, CancellationToken ct);
    Task<ApprovalCard?> RejectAsync(Guid workspaceId, Guid cardId, RejectCard request, CancellationToken ct);
    Task<ApprovalCard?> RetryAsync(Guid workspaceId, Guid cardId, RetryCard request, CancellationToken ct);
}
