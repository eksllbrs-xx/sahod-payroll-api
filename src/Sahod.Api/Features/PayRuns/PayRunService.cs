using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Features.RateTables;
using Sahod.Domain;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;
using Sahod.Domain.Pay;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Features.PayRuns;

/// <summary>Loads what a period's payslips are computed from, runs the calculator, and stores the results.</summary>
public sealed class PayRunService(SahodDbContext db, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Replaces the run's payslips with freshly computed ones. Call inside a transaction.</summary>
    public async Task ComputeAsync(PayRun run, Guid actor, CancellationToken ct, bool isNew = false)
    {
        run.EnsureDraft("recomputed"); // before deleting anything: the triggers would refuse it, but as a 500
        var inputs = await LoadInputsAsync(run.Period, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var payslips = new List<Payslip>();
        var exclusions = new List<Exclusion>(inputs.Exclusions);
        foreach (var (employee, input) in inputs.ToPay)
        {
            try
            {
                payslips.Add(new Payslip(run.Id, employee.Id, employee.EmployeeNo, employee.FullName, input.MonthlyBasic, PayCalculator.Compute(input), now));
            }
            catch (PayrollRuleException ex)
            {
                exclusions.Add(new Exclusion(employee.Id, employee.EmployeeNo, ex.Message));
            }
        }

        // A new run has nothing to delete, and deleting nothing still takes range locks (ADR-009), so skip it.
        // Otherwise lines first: nothing cascades, so each delete is explicit and the triggers see each one (ADR-004).
        if (!isNew)
        {
            await db.PayslipLines.Where(l => db.Payslips.Any(p => p.Id == l.PayslipId && p.PayRunId == run.Id)).ExecuteDeleteAsync(ct);
            await db.Payslips.Where(p => p.PayRunId == run.Id).ExecuteDeleteAsync(ct);
            await db.PayRunRateTables.Where(x => x.PayRunId == run.Id).ExecuteDeleteAsync(ct);
        }

        db.Payslips.AddRange(payslips);
        db.PayRunRateTables.AddRange(inputs.RateTableIds.Select(id => new PayRunRateTable { PayRunId = run.Id, RateTableId = id }));
        run.MarkComputed(actor, now, exclusions, inputs.Hash);
    }

    /// <summary>The fingerprint of the period's inputs as they are now.</summary>
    public async Task<string> CurrentInputsHashAsync(PayPeriod period, CancellationToken ct) => (await LoadInputsAsync(period, ct)).Hash;

    private async Task<Inputs> LoadInputsAsync(PayPeriod period, CancellationToken ct)
    {
        var (rates, rateTableIds) = await RateTableStore.InEffectOnAsync(db, period.End, ct);
        var employees = await db.Employees.AsNoTracking().Include(e => e.Salaries)
            .Where(e => e.HiredOn <= period.End && (e.EndedOn == null || e.EndedOn >= period.Start))
            .OrderBy(e => e.EmployeeNo)
            .ToListAsync(ct);
        var holidays = await db.Holidays.AsNoTracking()
            .Where(h => h.Date >= period.Start && h.Date <= period.End)
            .ToDictionaryAsync(h => h.Date, h => h.Kind, ct);
        var days = (await db.TimesheetEntries.AsNoTracking()
                .Where(t => t.WorkDate >= period.Start && t.WorkDate <= period.End)
                .ToListAsync(ct))
            .ToLookup(t => t.EmployeeId, t => t.ToWorkDay());

        var earlier = await BasicEarnedEarlierInYearAsync(period, ct);
        var earlierInMonth = await ContributionsEarlierInMonthAsync(period, ct);
        var lastRunOfYear = period.Start.Month == 12 && period.IsSecondHalf;
        bool LastRunOfEmployment(Employee e) => lastRunOfYear || (e.EndedOn is { } end && end >= period.Start && end <= period.End);
        var earlierInYear = employees.Any(LastRunOfEmployment) ? await YearToDateAsync(period, ct) : null;
        var toPay = new List<(Employee, PayInput)>();
        var exclusions = new List<Exclusion>();
        foreach (var employee in employees)
        {
            var salary = employee.SalaryOn(period.Start);
            if (salary is null)
            {
                exclusions.Add(new Exclusion(employee.Id, employee.EmployeeNo, "No salary in effect on the period's first day. Pay this period outside the run."));
                continue;
            }

            // Joiners and leavers are paid for the working days they were employed (ADR-011).
            DateOnly? hiredOn = employee.HiredOn > period.Start ? employee.HiredOn : null;
            DateOnly? endedOn = employee.EndedOn < period.End ? employee.EndedOn : null;
            var calendar = new WorkCalendar(employee.RestDays, holidays);
            toPay.Add((employee, new PayInput(period, salary.MonthlyBasic, ContributionBase(employee, period), calendar,
                [.. days[employee.Id].OrderBy(d => d.Date)], rates,
                earlier?.GetValueOrDefault(employee.Id, 0m), hiredOn, endedOn, earlierInMonth?.GetValueOrDefault(employee.Id),
                LastRunOfEmployment(employee) ? earlierInYear!.GetValueOrDefault(employee.Id, new YearToDate(0, 0)) : null)));
        }

        return new Inputs(toPay, exclusions, rateTableIds, Fingerprint(toPay, exclusions, rateTableIds, holidays));
    }

    /// <summary>
    /// The monthly salary that contributions are computed on (ADR-006): the salary on the month's first day. In a
    /// month the employee only partly works, it is the basic pay they earn in it, which is what SSS and
    /// PhilHealth base contributions on (ADR-011). The tables' floors still apply to it.
    /// </summary>
    private static decimal ContributionBase(Employee employee, PayPeriod period)
    {
        var first = PayPeriod.StartingOn(period.MonthStart);
        var second = PayPeriod.StartingOn(first.End.AddDays(1));
        var wholeMonth = employee.HiredOn <= first.Start && (employee.EndedOn is null || employee.EndedOn >= second.End);
        if (wholeMonth)
        {
            return employee.SalaryOn(first.Start)!.MonthlyBasic;
        }

        var until = employee.EndedOn ?? second.End;
        var earned = 0m;
        foreach (var half in new[] { first, second })
        {
            if (employee.SalaryOn(half.Start) is { } salary)
            {
                earned += PayCalculator.BasicFor(half, salary.MonthlyBasic, employee.RestDays, employee.HiredOn, until).Amount;
            }
        }

        return earned;
    }

    /// <summary>
    /// For the year-end tax adjustment (ADR-012): each employee's taxable pay and tax withheld in the year's
    /// approved runs before this one. Refused (<c>409</c>) while an earlier run of the year is still a draft,
    /// since its payslips would be left out of the year's tax.
    /// </summary>
    private async Task<Dictionary<Guid, YearToDate>> YearToDateAsync(PayPeriod period, CancellationToken ct)
    {
        var yearStart = new DateOnly(period.Start.Year, 1, 1);
        var drafts = await db.PayRuns.AsNoTracking()
            .Where(r => r.PeriodStart >= yearStart && r.PeriodStart < period.Start && r.Status == PayRunStatus.Draft)
            .Select(r => r.PeriodStart).OrderBy(d => d).ToListAsync(ct);
        if (drafts.Count > 0)
        {
            throw new PayRunStateException(
                $"The run for {PayPeriod.StartingOn(drafts[0])} is still a draft. Approve or discard the year's earlier runs before the year-end tax adjustment.");
        }

        var slips = await (
                from slip in db.Payslips.AsNoTracking()
                join run in db.PayRuns.AsNoTracking() on slip.PayRunId equals run.Id
                where run.Status == PayRunStatus.Approved && run.PeriodStart >= yearStart && run.PeriodStart < period.Start
                select new { slip.Id, slip.EmployeeId, slip.TaxablePay })
            .ToListAsync(ct);
        var ids = slips.Select(s => s.Id).ToList();
        var tax = await db.PayslipLines.AsNoTracking()
            .Where(l => l.Code == "TAX" && ids.Contains(l.PayslipId))
            .GroupBy(l => l.PayslipId).Select(g => new { PayslipId = g.Key, Amount = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(x => x.PayslipId, x => x.Amount, ct);

        return slips.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key,
            g => new YearToDate(g.Sum(s => s.TaxablePay), g.Sum(s => tax.GetValueOrDefault(s.Id))));
    }

    /// <summary>
    /// For a second-half run: what each employee's payslip in the month's approved first-half run deducted, so
    /// this run takes the rest of the month (ADR-011). Null for a first-half run or when that run isn't approved.
    /// </summary>
    private async Task<Dictionary<Guid, MonthContributions>?> ContributionsEarlierInMonthAsync(PayPeriod period, CancellationToken ct)
    {
        if (!period.IsSecondHalf)
        {
            return null;
        }

        var lines = await (
                from line in db.PayslipLines.AsNoTracking()
                join slip in db.Payslips.AsNoTracking() on line.PayslipId equals slip.Id
                join run in db.PayRuns.AsNoTracking() on slip.PayRunId equals run.Id
                where run.PeriodStart == period.MonthStart && run.Status == PayRunStatus.Approved
                select new { slip.EmployeeId, line.Code, line.Amount })
            .ToListAsync(ct);

        return lines.GroupBy(l => l.EmployeeId).ToDictionary(g => g.Key, g =>
        {
            decimal Of(string code) => g.Where(l => l.Code == code).Sum(l => l.Amount);
            return new MonthContributions(Of("SSS_EE"), Of("SSS_ER"), Of("SSS_EC"), Of("PHIC_EE"), Of("PHIC_ER"), Of("HDMF_EE"), Of("HDMF_ER"));
        });
    }

    /// <summary>
    /// For the second December run: each employee's basic pay, less absences, on the year's approved payslips
    /// (FR-7). Null for any other run. Refuses while an earlier run of the year is still a draft, because its
    /// basic pay would be left out of the 13th-month pay.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>?> BasicEarnedEarlierInYearAsync(PayPeriod period, CancellationToken ct)
    {
        if (period.Start.Month != 12 || !period.IsSecondHalf)
        {
            return null;
        }

        var yearStart = new DateOnly(period.Start.Year, 1, 1);
        var drafts = await db.PayRuns.AsNoTracking()
            .Where(r => r.PeriodStart >= yearStart && r.PeriodStart < period.Start && r.Status == PayRunStatus.Draft)
            .Select(r => r.PeriodStart).OrderBy(d => d).ToListAsync(ct);
        if (drafts.Count > 0)
        {
            throw new PayRunStateException(
                $"The run for {PayPeriod.StartingOn(drafts[0])} is still a draft. Approve or discard the year's earlier runs before computing 13th-month pay.");
        }

        return await (
                from line in db.PayslipLines
                join slip in db.Payslips on line.PayslipId equals slip.Id
                join run in db.PayRuns on slip.PayRunId equals run.Id
                where run.Status == PayRunStatus.Approved && run.PeriodStart >= yearStart && run.PeriodStart < period.Start
                      && (line.Code == "BASIC" || line.Code == "ABSENCE")
                group line.Amount by slip.EmployeeId into g
                select new { EmployeeId = g.Key, Basic = g.Sum() })
            .ToDictionaryAsync(x => x.EmployeeId, x => x.Basic, ct);
    }

    private static string Fingerprint(
        List<(Employee Employee, PayInput Input)> toPay, List<Exclusion> exclusions, IReadOnlyList<int> rateTableIds, Dictionary<DateOnly, HolidayKind> holidays)
    {
        var canonical = new
        {
            rateTableIds,
            holidays = holidays.OrderBy(h => h.Key).Select(h => $"{h.Key:yyyy-MM-dd}:{h.Value}"),
            exclusions,
            employees = toPay.Select(p => new
            {
                p.Employee.Id,
                p.Employee.EmployeeNo,
                p.Employee.FullName,
                p.Employee.RestDayMask,
                p.Input.MonthlyBasic,
                p.Input.ContributionBase,
                p.Input.Days,
                p.Input.BasicEarnedEarlierInYear,
                p.Input.HiredOn,
                p.Input.EndedOn,
                p.Input.EarlierInMonth,
                p.Input.EarlierInYear,
            }),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, Json))));
    }

    private sealed record Inputs(List<(Employee Employee, PayInput Input)> ToPay, List<Exclusion> Exclusions, IReadOnlyList<int> RateTableIds, string Hash);
}
