namespace RtcServer.Options;

public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    public string[] AllowedOrigins { get; init; } =
    [
        "http://localhost:5173",
        "http://localhost:3000",
        "http://localhost:5000",
        "http://localhost:5088",
        "https://localhost:7008"
    ];
}
