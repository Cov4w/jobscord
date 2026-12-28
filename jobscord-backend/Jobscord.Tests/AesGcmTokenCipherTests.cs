using System.Security.Cryptography;
using MainServer.Options;
using MainServer.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jobscord.Tests;

public class AesGcmTokenCipherTests
{
    private static AesGcmTokenCipher Cipher(int length = 32) => new(Options.Create(new TokenVaultOptions
    {
        EncryptionKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(length))
    }));

    [Fact]
    public void RoundTripWithFreshNonce()
    {
        var cipher = Cipher();
        var stored = cipher.Encrypt("토큰");
        Assert.StartsWith("v1:", stored);
        Assert.NotEqual(stored, cipher.Encrypt("토큰"));
        Assert.Equal("토큰", cipher.Decrypt(stored));
    }

    [Fact]
    public void RejectsTamperingAndWrongKey()
    {
        var cipher = Cipher();
        var stored = cipher.Encrypt("sample");
        Assert.ThrowsAny<CryptographicException>(() => Cipher().Decrypt(stored));
        var bytes = Convert.FromBase64String(stored[3..]);
        bytes[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt("v1:" + Convert.ToBase64String(bytes)));
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt("v1:"));
    }

    [Fact]
    public void LegacyPlaintext() => Assert.Equal("legacy", Cipher().Decrypt("legacy"));

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(33)]
    public void RejectsInvalidKey(int length) => Assert.Throws<InvalidOperationException>(() => Cipher(length));
}
