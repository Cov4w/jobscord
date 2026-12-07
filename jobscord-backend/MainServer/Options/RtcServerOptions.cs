using System.ComponentModel.DataAnnotations;

namespace MainServer.Options;

public sealed class RtcServerOptions
{
    public const string SectionName = "RtcServer";

    [Required]
    [Url(ErrorMessage = "RtcServer:BaseUrl은 유효한 URL이어야 합니다.")]
    public string BaseUrl { get; init; } = "http://localhost:5130";
}
