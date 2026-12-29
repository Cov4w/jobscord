namespace MainServer.Services;

// WBS 4.3 · Google 캘린더·문서 실행 권한 금고 (로그인과 별개)
// refresh token만 암호화해 저장하고, 실행할 때 짧게 쓰는 access token을 받아 준다.
public interface IGoogleVaultService
{
    Task<bool> SaveAsync(Guid userId, string refreshToken, string? accessToken, TimeSpan? expiresIn, CancellationToken ct);

    // 연결이 없거나 Google에서 권한을 끊었으면 null. Google 응답 오류는 HttpRequestException.
    Task<string?> GetAccessTokenAsync(Guid userId, CancellationToken ct);

    // Google에도 권한 취소를 요청한 뒤(실패해도 계속) 금고에서 지운다.
    Task<bool> DisconnectAsync(Guid userId, CancellationToken ct);
}
