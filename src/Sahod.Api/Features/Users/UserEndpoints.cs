using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Features.Auth;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Users;

namespace Sahod.Api.Features.Users;

/// <param name="EmployeeId">Required for the Employee role: the employee whose payslips this account may read.</param>
public sealed record CreateUserRequest(
    [property: Required, EmailAddress, StringLength(User.EmailMaxLength)] string Email,
    [property: Required, StringLength(User.FullNameMaxLength)] string FullName,
    UserRole Role,
    [property: Required, StringLength(128, MinimumLength = 12)] string Password,
    Guid? EmployeeId = null);

public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/users").WithTags("Users").RequireAuthorization(AuthSetup.AdminPolicy);
        group.MapGet("/", List).WithSummary("All user accounts");
        group.MapPost("/", Create).WithSummary("Create an account; an Employee account is linked to its employee");
        return app;
    }

    private static async Task<Ok<List<UserResponse>>> List(SahodDbContext db, CancellationToken ct)
    {
        var users = await (
            from u in db.Users.AsNoTracking()
            orderby u.Email
            select new UserResponse(u.Id, u.Email, u.FullName, u.Role,
                db.Employees.Where(e => e.UserId == u.Id).Select(e => (Guid?)e.Id).FirstOrDefault()))
            .ToListAsync(ct);
        return TypedResults.Ok(users);
    }

    private static async Task<Results<Created<UserResponse>, ValidationProblem, ProblemHttpResult>> Create(
        CreateUserRequest request,
        ClaimsPrincipal principal,
        SahodDbContext db,
        IPasswordHasher<User> hasher,
        TimeProvider time,
        CancellationToken ct)
    {
        if ((request.Role == UserRole.Employee) != (request.EmployeeId is not null))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["employeeId"] = ["An Employee account needs an employeeId, and only an Employee account can have one."],
            });
        }

        var employee = request.EmployeeId is { } employeeId
            ? await db.Employees.SingleOrDefaultAsync(e => e.Id == employeeId, ct)
            : null;
        if (request.EmployeeId is not null && employee is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["employeeId"] = ["No such employee."] });
        }

        var now = time.GetUtcNow().UtcDateTime;
        var user = new User(request.Email, request.FullName, request.Role, now);
        user.SetPasswordHash(hasher.HashPassword(user, request.Password));
        db.Users.Add(user);
        employee?.LinkUser(user.Id); // 400 if the employee already has an account
        db.Record("User", user.Id, "UserCreated", principal.GetUserId(), now, new { user.Email, Role = user.Role.ToString(), request.EmployeeId });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Already exists",
                detail: "An account with this email exists, or the employee already has an account.");
        }

        return TypedResults.Created($"/api/users/{user.Id}", UserResponse.From(user, employee?.Id));
    }
}
