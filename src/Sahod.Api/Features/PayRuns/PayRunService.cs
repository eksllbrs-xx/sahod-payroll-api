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
        var toPay = new List<(Employee, PayInput)>();
        var exclusions = new List<Exclusion>();
        foreach (var employee in employees)
        {
            var salary = employee.SalaryOn(period.Start);
            var reason =
                employee.HiredOn > period.Start ? $"Hired on {employee.HiredOn:yyyy-MM-dd}, during the period." :
                employee.EndedOn < period.End ? $"Left on {employee.EndedOn:yyyy-MM-dd}, during the period." :
                salary is null ? "No salary in effect on the period's first day." :
                null;
            if (reason is not null)
            {
                // v1 pays only full periods (requirements §8): the officer pays these outside the run.
                exclusions.Add(new Exclusion(employee.Id, employee.EmployeeNo, reason + " Pay this period outside the run."));
                continue;
            }

            var contributionBase = employee.SalaryOn(period.MonthStart)?.MonthlyBasic ?? salary!.MonthlyBasic;
            var calendar = new WorkCalendar(employee.RestDays, holidays);
            toPay.Add((employee, new PayInput(period, salary!.MonthlyBasic, contributionBase, calendar, [.. days[employee.Id].OrderBy(d => d.Date)], rates,
                earlier?.GetValueOrDefault(employee.Id, 0m))));
        }

        return new Inputs(toPay, exclusions, rateTableIds, Fingerprint(toPay, exclusions, rateTableIds, holidays));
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
            }),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, Json))));
    }

    private sealed record Inputs(List<(Employee Employee, PayInput Input)> ToPay, List<Exclusion> Exclusions, IReadOnlyList<int> RateTableIds, string Hash);
}
