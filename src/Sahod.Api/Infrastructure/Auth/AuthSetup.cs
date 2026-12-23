using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Sahod.Domain.Users;

namespace Sahod.Api.Infrastructure.Auth;

public static class AuthSetup
{
    public const string SignInRateLimit = "sign-in";

    /// <summary>User accounts and rate tables.</summary>
    public const string AdminPolicy = "Admin";

    /// <summary>Reading employees, salaries, timesheets and pay runs: payroll officers and approvers.</summary>
    public const string PayrollStaffPolicy = "PayrollStaff";

    /// <summary>An employee reading their own payslips.</summary>
    public const string EmployeePolicy = "Employee";

    /// <summary>Approving pay runs.</summary>
    public const string ApproverPolicy = "Approver";

    /// <summary>Reading the rate tables: administrators maintain them, payroll staff check them.</summary>
    public const string RateReaderPolicy = "RateReader";

    /// <summary>Changing employees, salaries, holidays and timesheets.</summary>
    public const string PayrollOfficerPolicy = "PayrollOfficer";

    public static IServiceCollection AddSahodAuth(this IServiceCollection services)
    {
        // Validated at startup, so a missing or weak key stops the app instead of failing later.
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.HasStrongSigningKey, "Jwt:SigningKey must be at least 32 bytes.")
            .ValidateOnStart();
        services.AddOptions<AuthOptions>().BindConfiguration(AuthOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<SeedAdminOptions>().BindConfiguration(SeedAdminOptions.SectionName);

        services.AddSingleton<TokenService>();
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                bearer.MapInboundClaims = false; // keep "sub", "role" and "name" as issued
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Value.Issuer,
                    ValidAudience = jwt.Value.Audience,
                    IssuerSigningKey = TokenService.CreateSigningKey(jwt.Value.SigningKey),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = TokenService.NameClaim,
                    RoleClaimType = TokenService.RoleClaim,
                    ClockSkew = TimeSpan.FromSeconds(30),
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicy, p => p.RequireRole(nameof(UserRole.Admin)))
            .AddPolicy(PayrollStaffPolicy, p => p.RequireRole(nameof(UserRole.PayrollOfficer), nameof(UserRole.Approver)))
            .AddPolicy(PayrollOfficerPolicy, p => p.RequireRole(nameof(UserRole.PayrollOfficer)))
            .AddPolicy(ApproverPolicy, p => p.RequireRole(nameof(UserRole.Approver)))
            .AddPolicy(EmployeePolicy, p => p.RequireRole(nameof(UserRole.Employee)))
            .AddPolicy(RateReaderPolicy, p => p.RequireRole(nameof(UserRole.Admin), nameof(UserRole.PayrollOfficer), nameof(UserRole.Approver)));

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(SignInRateLimit, http =>
            {
                var auth = http.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = auth.RateLimitPermitLimit,
                        Window = TimeSpan.FromSeconds(auth.RateLimitWindowSeconds),
                        QueueLimit = 0,
                    });
            });
            limiter.OnRejected = async (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                await TypedResults.Problem(
                        statusCode: StatusCodes.Status429TooManyRequests,
                        title: "Too many requests",
                        detail: "Too many sign-in attempts. Please wait and try again.")
                    .ExecuteAsync(context.HttpContext);
            };
        });

        return services;
    }
}
