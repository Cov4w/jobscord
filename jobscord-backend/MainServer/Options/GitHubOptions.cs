using System.ComponentModel.DataAnnotations;

namespace MainServer.Options;

public sealed class GitHubOptions
{
    public const string SectionName = "GitHub";

    [Required(ErrorMessage = "GitHub:ClientId 설정이 필요합니다.")]
    public string ClientId { get; init; } = string.Empty;

    [Required(ErrorMessage = "GitHub:ClientSecret 설정이 필요합니다.")]
    public string ClientSecret { get; init; } = string.Empty;
}
