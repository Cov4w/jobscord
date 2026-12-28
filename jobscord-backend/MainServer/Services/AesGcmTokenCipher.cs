using System.Security.Cryptography;
using System.Text;
using MainServer.Options;
using Microsoft.Extensions.Options;

namespace MainServer.Services;

public sealed class AesGcmTokenCipher : ITokenCipher
{
    private readonly byte[] key = new byte[32];

    public AesGcmTokenCipher(IOptions<TokenVaultOptions> options)
    {
        if (!Convert.TryFromBase64String(options.Value.EncryptionKeyBase64 ?? "", key, out var length)
            || length != key.Length)
            throw new InvalidOperationException("TokenVault:EncryptionKeyBase64 requires a Base64-encoded 32-byte key.");
    }

    public string Encrypt(string plaintext)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var payload = new byte[28 + bytes.Length];
        var nonce = payload.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, bytes, payload.AsSpan(28), payload.AsSpan(12, 16));
        return "v1:" + Convert.ToBase64String(payload);
    }

    public string Decrypt(string stored)
    {
        // shortcut: legacy plaintext fallback during migration, remove after backfill
        if (!stored.StartsWith("v1:", StringComparison.Ordinal)) return stored;

        var payload = Convert.FromBase64String(stored[3..]);
        if (payload.Length < 28) throw new CryptographicException("Truncated vault entry.");
        var bytes = new byte[payload.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16), bytes);
        return Encoding.UTF8.GetString(bytes);
    }
}
