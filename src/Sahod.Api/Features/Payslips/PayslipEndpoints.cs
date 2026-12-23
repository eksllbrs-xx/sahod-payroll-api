using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Features.PayRuns;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.PayRuns;
using Sahod.Domain.Users;

namespace Sahod.Api.Features.Payslips;

public sealed record MyPayslip(Guid Id, DateOnly PeriodStart, DateOnly PeriodEnd, decimal Gross, decimal Deductions, decimal Net);

public static class PayslipEndpoints
{
    public static IEndpointRouteBuilder MapPayslipEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/payslips").WithTags("Payslips").RequireAuthorization();
        group.MapGet("/{id:guid}", Get).WithSummary("A payslip with its lines: payroll staff, or the employee it belongs to once approved");
        group.MapGet("/{id:guid}.pdf", Pdf).WithSummary("The same payslip as a PDF");

        app.MapGet("/api/me/payslips", Mine).WithTags("Payslips").RequireAuthorization(AuthSetup.EmployeePolicy)
            .WithSummary("The signed-in employee's approved payslips, newest first");
        return app;
    }

    private static async Task<Results<Ok<PayslipResponse>, NotFound, ForbidHttpResult>> Get(
        Guid id, ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct) =>
        await VisibleAsync(id, principal, db, ct) switch
        {
            (Access.Allowed, { } payslip) => TypedResults.Ok(payslip),
            (Access.Forbidden, _) => TypedResults.Forbid(),
            _ => TypedResults.NotFound(),
        };

    private static async Task<Results<FileContentHttpResult, NotFound, ForbidHttpResult>> Pdf(
        Guid id, ClaimsPrincipal principal, SahodDbContext db, IConfiguration config, CancellationToken ct)
    {
        var (access, payslip) = await VisibleAsync(id, principal, db, ct);
        if (access == Access.Forbidden)
        {
            return TypedResults.Forbid();
        }

        if (payslip is null)
        {
            return TypedResults.NotFound();
        }

        var pdf = PayslipDocument.Render(payslip, config["Company:Name"] ?? "Sahod");
        return TypedResults.File(pdf, "application/pdf", $"payslip-{payslip.EmployeeNo}-{payslip.PeriodStart:yyyy-MM-dd}.pdf");
    }

    private static async Task<Ok<List<MyPayslip>>> Mine(ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct)
    {
        var employeeId = await OwnEmployeeIdAsync(principal, db, ct);
        return TypedResults.Ok(await (
                from slip in db.Payslips.AsNoTracking()
                join run in db.PayRuns.AsNoTracking() on slip.PayRunId equals run.Id
                where slip.EmployeeId == employeeId && run.Status == PayRunStatus.Approved
                orderby run.PeriodStart descending
                select new MyPayslip(slip.Id, run.PeriodStart, run.PeriodEnd, slip.Gross, slip.Deductions, slip.Net))
            .ToListAsync(ct));
    }

    private enum Access
    {
        Allowed,
        Forbidden,
        NotFound,
    }

    /// <summary>
    /// Payroll staff see every payslip. An employee sees only their own, and only once the run is approved;
    /// anyone else's is "not found", so ids can't be probed. Administrators manage accounts and see no pay.
    /// </summary>
    private static async Task<(Access, PayslipResponse?)> VisibleAsync(Guid id, ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct)
    {
        if (principal.IsInRole(nameof(UserRole.PayrollOfficer)) || principal.IsInRole(nameof(UserRole.Approver)))
        {
            var payslip = await PayRunEndpoints.PayslipAsync(db, id, ct);
            return (payslip is null ? Access.NotFound : Access.Allowed, payslip);
        }

        if (!principal.IsInRole(nameof(UserRole.Employee)))
        {
            return (Access.Forbidden, null);
        }

        var own = await PayRunEndpoints.PayslipAsync(db, id, ct);
        var employeeId = await OwnEmployeeIdAsync(principal, db, ct);
        return own is not null && own.EmployeeId == employeeId && own.Status == PayRunStatus.Approved
            ? (Access.Allowed, own)
            : (Access.NotFound, null);
    }

    private static async Task<Guid?> OwnEmployeeIdAsync(ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        return await db.Employees.AsNoTracking().Where(e => e.UserId == userId).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
    }
}
