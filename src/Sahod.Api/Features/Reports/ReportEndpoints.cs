using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Features.Reports;

public static class ReportEndpoints
{
    /// <summary>
    /// Fixed positions for the usual codes. Columns go earnings, deductions, employer shares; the hour-based
    /// earnings (premiums, overtime, night differential) sit between ABSENCE and THIRTEENTH, alphabetically.
    /// </summary>
    private static readonly string[] CodeOrder =
    [
        "BASIC", "ABSENCE", "*", "THIRTEENTH", "SSS_EE", "PHIC_EE", "HDMF_EE", "TAX", "SSS_ER", "SSS_EC", "PHIC_ER", "HDMF_ER",
    ];

    private static readonly string[] RemittanceCodes = ["SSS_EE", "SSS_ER", "SSS_EC", "PHIC_EE", "PHIC_ER", "HDMF_EE", "HDMF_ER"];

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pay-runs/{id:guid}/register.csv", Register).WithTags("Reports").RequireAuthorization(AuthSetup.PayrollStaffPolicy)
            .WithSummary("Payroll register: one row per payslip with every amount, and a totals row (FR-14)");
        app.MapGet("/api/reports/remittances/{year:int:range(2000,2100)}/{month:int:range(1,12)}.csv", Remittances).WithTags("Reports")
            .RequireAuthorization(AuthSetup.PayrollStaffPolicy)
            .WithSummary("SSS, PhilHealth and Pag-IBIG shares for a month, across its two approved runs (FR-15)");
        return app;
    }

    private static async Task<Results<FileContentHttpResult, NotFound>> Register(Guid id, SahodDbContext db, CancellationToken ct)
    {
        var run = await db.PayRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        var payslips = await db.Payslips.AsNoTracking().Include(p => p.Lines).Where(p => p.PayRunId == id).OrderBy(p => p.EmployeeNo).ToListAsync(ct);
        var present = payslips.SelectMany(p => p.Lines).Select(l => l.Code).Distinct();
        var codes = present
            .OrderBy(c => Array.IndexOf(CodeOrder, c) is var i and >= 0 ? i : Array.IndexOf(CodeOrder, "*"))
            .ThenBy(c => c, StringComparer.Ordinal)
            .ToList();
        var money = codes.Concat(["GROSS", "DEDUCTIONS", "NET", "EMPLOYER_CONTRIBUTIONS"]).ToList();

        var csv = new Csv().Row(["employee_no", "employee_name", "monthly_basic", .. money.Select(c => c.ToLowerInvariant())]);
        var totals = new decimal[money.Count];
        foreach (var p in payslips)
        {
            var amounts = codes.Select(c => p.Lines.Where(l => l.Code == c).Sum(l => l.Amount))
                .Concat([p.Gross, p.Deductions, p.Net, p.EmployerContributions]).ToList();
            for (var i = 0; i < amounts.Count; i++)
            {
                totals[i] += amounts[i];
            }

            csv.Row([p.EmployeeNo, p.EmployeeName, p.MonthlyBasic, .. amounts.Cast<object>()]);
        }

        csv.Row(["TOTAL", payslips.Count == 1 ? "1 payslip" : $"{payslips.Count} payslips", null, .. totals.Cast<object>()]);
        var status = run.Status == PayRunStatus.Approved ? "approved" : "draft";
        return TypedResults.File(csv.ToBytes(), "text/csv", $"register-{run.PeriodStart:yyyy-MM-dd}-{status}.csv");
    }

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> Remittances(int year, int month, SahodDbContext db, CancellationToken ct)
    {
        var first = PayPeriod.StartingOn(new DateOnly(year, month, 1));
        var second = PayPeriod.StartingOn(new DateOnly(year, month, 16));
        var approved = await db.PayRuns.AsNoTracking()
            .Where(r => (r.PeriodStart == first.Start || r.PeriodStart == second.Start) && r.Status == PayRunStatus.Approved)
            .OrderBy(r => r.PeriodStart).Select(r => r.Id).ToListAsync(ct);
        if (approved.Count < 2)
        {
            // Contributions are split across the month's two runs (ADR-006): half a month would be the wrong amount to remit.
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Month not finished",
                detail: $"Both pay runs of {year}-{month:00} must be approved before its remittances can be reported.");
        }

        var rows = await (
                from line in db.PayslipLines.AsNoTracking()
                join slip in db.Payslips.AsNoTracking() on line.PayslipId equals slip.Id
                where approved.Contains(slip.PayRunId) && RemittanceCodes.Contains(line.Code)
                select new { slip.EmployeeId, slip.EmployeeNo, slip.EmployeeName, slip.PayRunId, line.Code, line.Amount })
            .ToListAsync(ct);

        var csv = new Csv().Row(["employee_no", "employee_name", .. RemittanceCodes.Select(c => c.ToLowerInvariant()), "total"]);
        var totals = new decimal[RemittanceCodes.Length + 1];
        foreach (var employee in rows.GroupBy(r => r.EmployeeId).OrderBy(g => g.First().EmployeeNo, StringComparer.Ordinal))
        {
            // The name as on the month's later payslip.
            var latest = employee.OrderByDescending(r => r.PayRunId == approved[^1]).First();
            var amounts = RemittanceCodes.Select(c => employee.Where(r => r.Code == c).Sum(r => r.Amount)).ToList();
            amounts.Add(amounts.Sum());
            for (var i = 0; i < amounts.Count; i++)
            {
                totals[i] += amounts[i];
            }

            csv.Row([latest.EmployeeNo, latest.EmployeeName, .. amounts.Cast<object>()]);
        }

        csv.Row(["TOTAL", null, .. totals.Cast<object>()]);
        return TypedResults.File(csv.ToBytes(), "text/csv", $"remittances-{year}-{month:00}.csv");
    }
}
