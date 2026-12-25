using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Features.RateTables;
using Sahod.Api.Features.Reports;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Features.TaxSummaries;

/// <summary>
/// An employee's year with this employer, as the BIR Form 2316 reports it (ADR-012). Built from approved payslips only.
/// <see cref="YearEndAdjusted"/> is true once the payslip that made the year-end adjustment is approved: from then on
/// <see cref="TaxWithheld"/> equals <see cref="TaxDue"/>.
/// </summary>
public sealed record TaxSummary(
    int Year,
    Guid EmployeeId,
    string EmployeeNo,
    string EmployeeName,
    DateOnly From,
    DateOnly To,
    decimal GrossCompensation,
    decimal NonTaxableBenefits,
    decimal MandatoryContributions,
    decimal TaxableCompensation,
    decimal TaxDue,
    decimal TaxWithheld,
    bool YearEndAdjusted);

public static class TaxSummaryEndpoints
{
    private static readonly string[] ContributionCodes = ["SSS_EE", "PHIC_EE", "HDMF_EE"];

    public static IEndpointRouteBuilder MapTaxSummaryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/employees/{id:guid}/tax-summary/{year:int:range(2000,2100)}", ForEmployee).WithTags("Tax summaries")
            .RequireAuthorization(AuthSetup.PayrollStaffPolicy)
            .WithSummary("An employee's year-end tax summary (the figures of BIR Form 2316), once the year-end adjustment is approved");
        app.MapGet("/api/me/tax-summary/{year:int:range(2000,2100)}", Mine).WithTags("Tax summaries")
            .RequireAuthorization(AuthSetup.EmployeePolicy)
            .WithSummary("The signed-in employee's year-end tax summary, once the year-end adjustment is approved");
        app.MapGet("/api/reports/annual-tax/{year:int:range(2000,2100)}.csv", Report).WithTags("Reports")
            .RequireAuthorization(AuthSetup.PayrollStaffPolicy)
            .WithSummary("Every employee's year-end tax summary for a year, once its second December run is approved");
        return app;
    }

    private static async Task<Results<Ok<TaxSummary>, NotFound, ProblemHttpResult>> ForEmployee(Guid id, int year, SahodDbContext db, CancellationToken ct) =>
        Final(await SummariesAsync(db, year, id, ct), year);

    private static async Task<Results<Ok<TaxSummary>, NotFound, ProblemHttpResult>> Mine(int year, ClaimsPrincipal principal, SahodDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var employeeId = await db.Employees.AsNoTracking().Where(e => e.UserId == userId).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
        return employeeId is { } own ? Final(await SummariesAsync(db, year, own, ct), year) : TypedResults.NotFound();
    }

    private static Results<Ok<TaxSummary>, NotFound, ProblemHttpResult> Final(List<TaxSummary> summaries, int year) =>
        summaries switch
        {
            [] => TypedResults.NotFound(),
            [{ YearEndAdjusted: true } summary] => TypedResults.Ok(summary),
            _ => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Year not finished",
                detail: $"The year-end tax adjustment for {year} is not approved yet: it is made in the second December run, or in the run in which the employee leaves."),
        };

    private static async Task<Results<FileContentHttpResult, ProblemHttpResult>> Report(int year, SahodDbContext db, CancellationToken ct)
    {
        var lastRun = new DateOnly(year, 12, 16);
        if (!await db.PayRuns.AnyAsync(r => r.PeriodStart == lastRun && r.Status == PayRunStatus.Approved, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Year not finished",
                detail: $"The second December run of {year} must be approved before the year's tax summaries can be reported.");
        }

        var csv = new Csv().Row(
            "employee_no", "employee_name", "from", "to", "gross_compensation", "non_taxable_benefits", "mandatory_contributions",
            "taxable_compensation", "tax_due", "tax_withheld", "year_end_adjusted");
        foreach (var s in await SummariesAsync(db, year, null, ct))
        {
            csv.Row(s.EmployeeNo, s.EmployeeName, s.From, s.To, s.GrossCompensation, s.NonTaxableBenefits,
                s.MandatoryContributions, s.TaxableCompensation, s.TaxDue, s.TaxWithheld, s.YearEndAdjusted ? "yes" : "no");
        }

        return TypedResults.File(csv.ToBytes(), "text/csv", $"annual-tax-{year}.csv");
    }

    /// <summary>The year's summaries from approved payslips, for one employee or for all, by employee number.</summary>
    private static async Task<List<TaxSummary>> SummariesAsync(SahodDbContext db, int year, Guid? employeeId, CancellationToken ct)
    {
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        var slips = await (
                from slip in db.Payslips.AsNoTracking().Include(p => p.Lines)
                join run in db.PayRuns.AsNoTracking() on slip.PayRunId equals run.Id
                where run.Status == PayRunStatus.Approved && run.PeriodStart >= yearStart && run.PeriodStart <= yearEnd
                      && (employeeId == null || slip.EmployeeId == employeeId)
                select new { Slip = slip, run.PeriodStart, run.PeriodEnd })
            .ToListAsync(ct);
        if (slips.Count == 0)
        {
            return [];
        }

        var ids = slips.Select(s => s.Slip.EmployeeId).Distinct().ToList();
        var endedOn = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.EndedOn, ct);
        var annual = (await RateTableStore.InEffectOnAsync(db, yearEnd, ct)).Rates.AnnualIncomeTax;

        return slips.GroupBy(s => s.Slip.EmployeeId).Select(g =>
            {
                var ordered = g.OrderBy(s => s.PeriodStart).ToList();
                var last = ordered[^1];
                decimal Sum(params string[] codes) => g.SelectMany(s => s.Slip.Lines).Where(l => codes.Contains(l.Code)).Sum(l => l.Amount);
                var taxable = g.Sum(s => s.Slip.TaxablePay);

                // The adjustment is made in the second December run, or in the run that holds the employee's last day.
                var adjusted = last.PeriodStart == new DateOnly(year, 12, 16)
                    || (endedOn[g.Key] is { } end && end >= last.PeriodStart && end <= last.PeriodEnd);
                return new TaxSummary(year, g.Key, last.Slip.EmployeeNo, last.Slip.EmployeeName, ordered[0].PeriodStart, last.PeriodEnd,
                    g.Sum(s => s.Slip.Gross), Math.Min(Sum("THIRTEENTH"), PayCalculator.ThirteenthMonthExemption), Sum(ContributionCodes),
                    taxable, annual.TaxOn(taxable), Sum("TAX"), adjusted);
            })
            .OrderBy(s => s.EmployeeNo, StringComparer.Ordinal)
            .ToList();
    }
}
