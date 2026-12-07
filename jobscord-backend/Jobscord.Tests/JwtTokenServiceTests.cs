using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Jobscord.Shared.Options;
using MainServer.Services;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Jobscord.Tests;

public sealed class JwtTokenServiceTests
{
    [Fact]
    public void Issue_GeneratesValidTokenWithExpectedClaims()
    {
        var options = new JwtOptions
        {
            SecretKey = "super-secret-test-key-for-jobscord-unit-tests-1234",
            Issuer = "jobscord-main",
            Audience = "jobscord-client",
            ExpirationHours = 2
        };

        var service = new JwtTokenService(Microsoft.Extensions.Options.Options.Create(options));
        var userId = Guid.NewGuid();

        var (token, expiresAt) = service.Issue(userId, "octocat");

        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.InRange(expiresAt, DateTime.UtcNow.AddHours(1.9), DateTime.UtcNow.AddHours(2.1));

        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(token, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = options.Issuer,
            ValidAudience = options.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SecretKey))
        }, out _);

        Assert.Equal(userId.ToString(), principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("octocat", principal.FindFirstValue(ClaimTypes.Name));
    }
}
