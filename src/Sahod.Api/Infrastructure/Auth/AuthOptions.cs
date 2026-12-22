using System.ComponentModel.DataAnnotations;
using System.Text;

namespace Sahod.Api.Infrastructure.Auth;

/// <summary>JWT settings, bound from the "Jwt" configuration section.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required]
    public string Issuer { get; set; } = string.Empty;

    [Required]
    public string Audience { get; set; } = string.Empty;

    /// <summary>HMAC-SHA256 key, at least 32 bytes. Comes from the environment or a secret store, never from the repository.</summary>
    [Required]
    public string SigningKey { get; set; } = string.Empty;

    [Range(5, 480)]
    public int AccessTokenMinutes { get; set; } = 60;

    public bool HasStrongSigningKey => Encoding.UTF8.GetByteCount(SigningKey) >= 32;
}

/// <summary>Sign-in protection, bound from the "Auth" configuration section.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    [Range(1, 50)]
    public int MaxFailedLogins { get; set; } = 5;

    [Range(1, 1440)]
    public int LockoutMinutes { get; set; } = 15;

    /// <summary>Sign-in requests per client address per window.</summary>
    [Range(1, 100_000)]
    public int RateLimitPermitLimit { get; set; } = 10;

    [Range(1, 3600)]
    public int RateLimitWindowSeconds { get; set; } = 60;
}

/// <summary>The first administrator, created at startup if no user with that email exists.</summary>
public sealed class SeedAdminOptions
{
    public const string SectionName = "SeedAdmin";

    public string? Email { get; set; }

    public string? Password { get; set; }

    public string FullName { get; set; } = "Sahod Administrator";
}
