using System.ComponentModel.DataAnnotations;

namespace Jobscord.Shared.Options;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required(ErrorMessage = "Jwt:SecretKey 설정이 필요합니다.")]
    public string SecretKey { get; init; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Issuer 설정이 필요합니다.")]
    public string Issuer { get; init; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Audience 설정이 필요합니다.")]
    public string Audience { get; init; } = string.Empty;

    [Range(1, 168)]
    public int ExpirationHours { get; init; } = 6;
}
