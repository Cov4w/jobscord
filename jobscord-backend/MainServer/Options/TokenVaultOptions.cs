namespace MainServer.Options;

public sealed class TokenVaultOptions
{
    public const string SectionName = "TokenVault";
    public string? EncryptionKeyBase64 { get; set; }
}
