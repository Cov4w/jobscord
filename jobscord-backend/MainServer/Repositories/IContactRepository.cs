using MainServer.Models;

namespace MainServer.Repositories;

public interface IContactRepository
{
    // 받는 사람이 없거나 자기 자신이어도 조용히 기록만 한다(가입 여부 노출 금지). 차단 관계면 받은 목록에 보이지 않는다.
    Task SendRequestAsync(Guid senderId, string email, string? message, CancellationToken ct);
    Task<IReadOnlyList<ReceivedContactRequest>> ReceivedAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<SentContactRequest>> SentAsync(Guid userId, CancellationToken ct);
    Task<bool> AcceptRequestAsync(Guid userId, Guid requestId, CancellationToken ct);
    Task<bool> RejectRequestAsync(Guid userId, Guid requestId, CancellationToken ct);

    Task<IReadOnlyList<ContactUser>> ContactsAsync(Guid userId, CancellationToken ct);
    Task RemoveContactAsync(Guid userId, Guid contactId, CancellationToken ct);

    Task<IReadOnlyList<ContactUser>> BlocksAsync(Guid userId, CancellationToken ct);
    Task<bool> IsBlockedAsync(Guid userId, Guid targetId, CancellationToken ct);
    // 대상이 없으면 false. 차단하면 서로의 연락처·대기 중인 요청·팀 초대를 정리한다.
    Task<bool> BlockAsync(Guid userId, Guid targetId, CancellationToken ct);
    Task UnblockAsync(Guid userId, Guid targetId, CancellationToken ct);

    // PM 권한은 호출 전에 확인한다.
    Task<(InviteContactResult Result, Guid InvitationId)> InviteAsync(Guid workspaceId, Guid inviterId, Guid inviteeId, CancellationToken ct);
    Task<IReadOnlyList<ReceivedInvitation>> InvitationsAsync(Guid userId, CancellationToken ct);
    // 수락하면 가입 요청을 만든다. 초대가 없거나 만료·취소됐으면 null
    Task<Guid?> AcceptInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct);
    Task<bool> RejectInvitationAsync(Guid userId, Guid invitationId, CancellationToken ct);
}
