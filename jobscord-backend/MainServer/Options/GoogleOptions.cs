using System.ComponentModel.DataAnnotations;

namespace MainServer.Options;

public sealed class GoogleOptions
{
    public const string SectionName = "Google";

    [Required(ErrorMessage = "Google:ClientId 설정이 필요합니다.")]
    public string ClientId { get; init; } = string.Empty;

    [Required(ErrorMessage = "Google:ClientSecret 설정이 필요합니다.")]
    public string ClientSecret { get; init; } = string.Empty;

    // 캘린더·문서 연결(금고)용 OAuth 클라이언트. 비워 두면 로그인 클라이언트를 같이 쓴다.
    // 어느 쪽이든 Google Cloud Console에 리디렉션 URI /api/me/vault/google/callback 을 등록해야 한다.
    public string? VaultClientId { get; init; }
    public string? VaultClientSecret { get; init; }

    public string VaultId => string.IsNullOrWhiteSpace(VaultClientId) ? ClientId : VaultClientId;
    public string VaultSecret => string.IsNullOrWhiteSpace(VaultClientId) ? ClientSecret : VaultClientSecret ?? string.Empty;
}
