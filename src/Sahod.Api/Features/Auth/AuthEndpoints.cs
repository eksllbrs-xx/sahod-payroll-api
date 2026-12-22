using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Users;

namespace Sahod.Api.Features.Auth;

public sealed record LoginRequest([property: Required] string Email, [property: Required] string Password);

public sealed record LoginResponse(string AccessToken, DateTime ExpiresUtc, UserResponse User);

public sealed record UserResponse(Guid Id, string Email, string FullName, UserRole Role, Guid? EmployeeId)
{
    public static UserResponse From(User user, Guid? employeeId) => new(user.Id, user.Email, user.FullName, user.Role, employeeId);
}

public static class AuthEndpoints
{
    // One message for every failure (unknown email, wrong password, locked account), so sign-in can't be
    // used to find out which emails have accounts.
    private const string InvalidCredentials = "Invalid email or password, or the account is temporarily locked.";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");
        group.MapPost("/login", Login).RequireRateLimiting(AuthSetup.SignInRateLimit).WithSummary("Sign in and receive an access token");
        group.MapGet("/me", Me).RequireAuthorization().WithSummary("The signed-in user");
        return app;
    }

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> Login(
        LoginRequest request,
        SahodDbContext db,
        IPasswordHasher<User> hasher,
        TokenService tokens,
        IOptions<AuthOptions> options,
        TimeProvider time,
        CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var email = User.NormalizeEmail(request.Email);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, ct);
        if (user is null || user.IsLockedOut(now))
        {
            return Failed();
        }

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            user.RegisterFailedLogin(now, options.Value.MaxFailedLogins, TimeSpan.FromMinutes(options.Value.LockoutMinutes));
            await db.SaveChangesAsync(ct);
            return Failed();
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.SetPasswordHash(hasher.HashPassword(user, request.Password));
        }

        user.RegisterSuccessfulLogin();
        await db.SaveChangesAsync(ct);

        var token = tokens.CreateAccessToken(user);
        var employeeId = await EmployeeIdOf(db, user.Id, ct);
        return TypedResults.Ok(new LoginResponse(token.Value, token.ExpiresUtc, UserResponse.From(user, employeeId)));

        static ProblemHttpResult Failed() => TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized, title: "Sign-in failed", detail: InvalidCredentials);
    }

    private static async Task<Results<Ok<UserResponse>, NotFound>> Me(ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct)
    {
        var id = principal.GetUserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        return user is null ? TypedResults.NotFound() : TypedResults.Ok(UserResponse.From(user, await EmployeeIdOf(db, id, ct)));
    }

    internal static Task<Guid?> EmployeeIdOf(SahodDbContext db, Guid userId, CancellationToken ct) =>
        db.Employees.Where(e => e.UserId == userId).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
}
