using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Rbs.Application.Abstractions;
using Rbs.Domain.Entities;

namespace Rbs.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    /// <summary>HMAC signing key, at least 32 characters. Set it with the Jwt__Key environment variable in production (NFR-SEC-02).</summary>
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "rbs-api";
    public string Audience { get; set; } = "rbs-web";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 7;
}

public static class RbsClaims
{
    public const string Outlet = "outlet";
    public const string Role = "role";
    public const string Tenant = "tenant";
}

/// <summary>PBKDF2 hashing from ASP.NET Core Identity for passwords and PINs (NFR-SEC-02).</summary>
public sealed class PasswordService : IPasswordService
{
    private readonly PasswordHasher<User> _hasher = new();

    public string Hash(User user, string secret) => _hasher.HashPassword(user, secret);

    public bool Verify(User user, string hash, string secret) =>
        _hasher.VerifyHashedPassword(user, hash, secret) is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
}

public sealed class TokenService(IOptions<JwtOptions> options, IClock clock, ITenantContext tenant) : ITokenService
{
    private readonly JwtOptions _o = options.Value;

    public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(_o.RefreshTokenDays);

    public (string Token, DateTime ExpiresAt) CreateAccessToken(User user)
    {
        var now = clock.UtcNow;
        var expires = now.AddMinutes(_o.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(RbsClaims.Outlet, user.OutletId.ToString()),
            new(RbsClaims.Role, user.RoleId.ToString()),
            new(RbsClaims.Tenant, tenant.TenantCode),
        };
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_o.Key)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(_o.Issuer, _o.Audience, claims, now, expires, creds);
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public string CreateRandomToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));

    public string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
