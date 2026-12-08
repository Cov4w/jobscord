using System.ComponentModel.DataAnnotations;

namespace MainServer.Options;

public sealed class GoogleOptions
{
    public const string SectionName = "Google";

    [Required(ErrorMessage = "Google:ClientId 설정이 필요합니다.")]
    public string ClientId { get; init; } = string.Empty;

    [Required(ErrorMessage = "Google:ClientSecret 설정이 필요합니다.")]
    public string ClientSecret { get; init; } = string.Empty;
}
