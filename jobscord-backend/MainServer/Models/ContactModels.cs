using System.Text.Json.Serialization;

namespace MainServer.Models;

// WBS 4.4 연락처 (FN-005~007). 응답 필드 이름은 API 명세서대로 snake_case
public record ContactUser(Guid user_id, string? name, string? avatar_url);

public record ReceivedContactRequest(Guid request_id, Guid user_id, string? name, string? avatar_url, string? message, DateTime created_at);

// 보낸 사람에게는 받는 사람의 가입 여부를 보여 주지 않는다 (입력한 이메일과 상태만)
public record SentContactRequest(Guid request_id, string email, string status, DateTime created_at);

public record ReceivedInvitation(Guid invitation_id, Guid workspace_id, string workspace_name,
    Guid inviter_id, string? inviter_name, string? inviter_avatar_url, DateTime created_at, DateTime expires_at);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ContactRequestBody(string Email, string? Message);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ContactInvitationBody([property: JsonPropertyName("user_id")] Guid UserId);

public enum InviteContactResult { Created, NotContact, AlreadyMember }
