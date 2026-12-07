using System.Security.Claims;
using Jobscord.Shared.Security;

namespace Jobscord.Tests;

public sealed class ClaimsPrincipalExtensionsTests
{
    [Fact]
    public void TryGetUserId_PrefersJobscordUserIdClaim()
    {
        var expected = Guid.NewGuid();
        var fallback = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimsPrincipalExtensions.UserIdClaim, expected.ToString()),
            new Claim(ClaimTypes.NameIdentifier, fallback.ToString())
        ]));

        var ok = principal.TryGetUserId(out var actual);

        Assert.True(ok);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TryGetUserId_FallsBackToNameIdentifier()
    {
        var expected = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, expected.ToString())
        ]));

        var ok = principal.TryGetUserId(out var actual);

        Assert.True(ok);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GetRequiredUserId_ThrowsUnauthorizedWhenMissingOrInvalid()
    {
        var empty = new ClaimsPrincipal(new ClaimsIdentity());
        var invalid = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "not-a-guid")
        ]));

        Assert.Throws<UnauthorizedAccessException>(() => empty.GetRequiredUserId());
        Assert.Throws<UnauthorizedAccessException>(() => invalid.GetRequiredUserId());
    }
}
