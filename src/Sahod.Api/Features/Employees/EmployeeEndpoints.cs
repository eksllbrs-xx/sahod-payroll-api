using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;
using Sahod.Domain.Users;

namespace Sahod.Api.Features.Employees;

/// <param name="RestDays">Defaults to Saturday and Sunday.</param>
/// <param name="MonthlyBasic">The starting salary, effective from the first day of the pay period the employee was hired in.</param>
public sealed record CreateEmployeeRequest(
    [property: Required, StringLength(Employee.EmployeeNoMaxLength)] string EmployeeNo,
    [property: Required, StringLength(Employee.NameMaxLength)] string FullName,
    [property: EmailAddress, StringLength(User.EmailMaxLength)] string? Email,
    DateOnly HiredOn,
    decimal MonthlyBasic,
    DayOfWeek[]? RestDays = null);

public sealed record UpdateEmployeeRequest(
    [property: Required, StringLength(Employee.NameMaxLength)] string FullName,
    [property: EmailAddress, StringLength(User.EmailMaxLength)] string? Email,
    [property: Required] DayOfWeek[] RestDays,
    DateOnly? EndedOn);

public sealed record AddSalaryRequest(DateOnly EffectiveFrom, decimal MonthlyBasic);

public sealed record SalaryResponse(DateOnly EffectiveFrom, decimal MonthlyBasic, DateTime CreatedUtc)
{
    public static SalaryResponse From(Salary s) => new(s.EffectiveFrom, s.MonthlyBasic, s.CreatedUtc);
}

public sealed record EmployeeResponse(
    Guid Id,
    string EmployeeNo,
    string FullName,
    string? Email,
    DateOnly HiredOn,
    DateOnly? EndedOn,
    IReadOnlyList<DayOfWeek> RestDays,
    bool HasUserAccount,
    IReadOnlyList<SalaryResponse> Salaries)
{
    public static EmployeeResponse From(Employee e) => new(
        e.Id, e.EmployeeNo, e.FullName, e.Email, e.HiredOn, e.EndedOn, [.. e.RestDays.Order()], e.UserId is not null,
        [.. e.Salaries.OrderBy(s => s.EffectiveFrom).Select(SalaryResponse.From)]);
}

public static class EmployeeEndpoints
{
    public static IEndpointRouteBuilder MapEmployeeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/employees").WithTags("Employees").RequireAuthorization(AuthSetup.PayrollStaffPolicy);
        group.MapGet("/", List).WithSummary("Employees with their salary history; leavers only if includeEnded=true");
        group.MapGet("/{id:guid}", Get);
        group.MapPost("/", Create).RequireAuthorization(AuthSetup.PayrollOfficerPolicy).WithSummary("Add an employee with a starting salary");
        group.MapPut("/{id:guid}", Update).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Change name, email, rest days or end date (not the employee number or hire date)");
        group.MapPost("/{id:guid}/salaries", AddSalary).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Add a salary from the 1st or 16th; history can't be edited");
        return app;
    }

    private static async Task<Ok<List<EmployeeResponse>>> List(SahodDbContext db, bool includeEnded = false, CancellationToken ct = default)
    {
        var employees = await db.Employees.AsNoTracking().Include(e => e.Salaries)
            .Where(e => includeEnded || e.EndedOn == null)
            .OrderBy(e => e.EmployeeNo)
            .ToListAsync(ct);
        return TypedResults.Ok(employees.Select(EmployeeResponse.From).ToList());
    }

    private static async Task<Results<Ok<EmployeeResponse>, NotFound>> Get(Guid id, SahodDbContext db, CancellationToken ct) =>
        await db.Employees.AsNoTracking().Include(e => e.Salaries).SingleOrDefaultAsync(e => e.Id == id, ct) is { } employee
            ? TypedResults.Ok(EmployeeResponse.From(employee))
            : TypedResults.NotFound();

    private static async Task<Results<Created<EmployeeResponse>, ProblemHttpResult>> Create(
        CreateEmployeeRequest request, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var actor = principal.GetUserId();
        var employee = new Employee(request.EmployeeNo, request.FullName, request.Email, request.HiredOn,
            RestDaysOf(request.RestDays) ?? WorkCalendar.Weekend, now);
        var salary = employee.AddSalary(PayPeriod.Containing(request.HiredOn).Start, request.MonthlyBasic, actor, now);
        db.Employees.Add(employee);
        db.Record("Employee", employee.Id, "EmployeeCreated", actor, now, new { employee.EmployeeNo, employee.HiredOn });
        db.Record("Employee", employee.Id, "SalaryAdded", actor, now, new { salary.EffectiveFrom, salary.MonthlyBasic });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Employee number taken",
                detail: $"Another employee already has number {employee.EmployeeNo}.");
        }

        return TypedResults.Created($"/api/employees/{employee.Id}", EmployeeResponse.From(employee));
    }

    private static async Task<Results<Ok<EmployeeResponse>, NotFound>> Update(
        Guid id, UpdateEmployeeRequest request, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        var employee = await db.Employees.Include(e => e.Salaries).SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null)
        {
            return TypedResults.NotFound();
        }

        var oldEnd = employee.EndedOn;
        employee.Update(request.FullName, request.Email, RestDaysOf(request.RestDays)!, request.EndedOn);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (oldEnd != request.EndedOn)
        {
            // Setting, moving or clearing an end date changes the pay of the period that holds the earlier date: from
            // the day after it, and that period's run settles the month's contributions and the year's tax (ADR-011, ADR-012).
            var earlier = (oldEnd, request.EndedOn) switch
            {
                ({ } a, { } b) => a < b ? a : b,
                ({ } a, null) => a,
                (null, { } b) => b,
                _ => throw new InvalidOperationException(),
            };
            await PeriodLocks.EnsureNothingApprovedFromAsync(db, earlier, ct); // 409
        }

        db.Record("Employee", employee.Id, "EmployeeUpdated", principal.GetUserId(), time.GetUtcNow().UtcDateTime,
            new { employee.FullName, RestDays = employee.RestDays.Order().Select(d => d.ToString()), employee.EndedOn });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(EmployeeResponse.From(employee));
    }

    private static async Task<Results<Created<SalaryResponse>, NotFound, ProblemHttpResult>> AddSalary(
        Guid id, AddSalaryRequest request, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        var employee = await db.Employees.Include(e => e.Salaries).SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null)
        {
            return TypedResults.NotFound();
        }

        var now = time.GetUtcNow().UtcDateTime;
        var actor = principal.GetUserId();
        var salary = employee.AddSalary(request.EffectiveFrom, request.MonthlyBasic, actor, now); // 400 if a rule is broken
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PeriodLocks.EnsureNothingApprovedFromAsync(db, request.EffectiveFrom, ct); // 409: it would change an approved run
        db.Record("Employee", employee.Id, "SalaryAdded", actor, now, new { salary.EffectiveFrom, salary.MonthlyBasic });

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // Two salaries for the same date added at the same moment: the unique index lets one through.
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Salary already exists",
                detail: $"There is already a salary from {request.EffectiveFrom:yyyy-MM-dd}.");
        }

        return TypedResults.Created($"/api/employees/{id}", SalaryResponse.From(salary));
    }

    private static HashSet<DayOfWeek>? RestDaysOf(DayOfWeek[]? days) => days is null ? null : [.. days];
}
