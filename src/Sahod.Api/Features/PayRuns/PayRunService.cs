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
            toPay.Add((employee, new PayInput(period, salary!.MonthlyBasic, contributionBase, calendar, [.. days[employee.Id].OrderBy(d => d.Date)], rates)));
        }

        return new Inputs(toPay, exclusions, rateTableIds, Fingerprint(toPay, exclusions, rateTableIds, holidays));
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
            }),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, Json))));
    }

    private sealed record Inputs(List<(Employee Employee, PayInput Input)> ToPay, List<Exclusion> Exclusions, IReadOnlyList<int> RateTableIds, string Hash);
}
