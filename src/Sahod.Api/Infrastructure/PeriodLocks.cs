using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Domain.Calendar;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Infrastructure;

/// <summary>
/// Keeps approved periods closed (FR-11). Call inside the transaction that makes the change: the pay-run rows are
/// read with a shared lock, so an approval of the same period waits for this change to commit, or this change waits
/// for the approval and then sees it (ADR-009).
/// </summary>
internal static class PeriodLocks
{
    /// <summary>Throws if any date from <paramref name="from"/> to <paramref name="to"/> is in an approved period.</summary>
    public static async Task EnsureOpenAsync(SahodDbContext db, DateOnly from, DateOnly to, CancellationToken ct)
    {
        // Raw SQL bypasses the DateOnly converter (ADR-008), so dates go in and come out as DateTime.
        var first = PayPeriod.Containing(from).Start.ToDateTime(TimeOnly.MinValue);
        var last = PayPeriod.Containing(to).Start.ToDateTime(TimeOnly.MinValue);
        var approved = (await db.Database
            .SqlQuery<DateTime>($"SELECT PeriodStart AS Value FROM pay_runs WHERE PeriodStart BETWEEN {first} AND {last} AND Status = 'Approved' FOR SHARE")
            .ToListAsync(ct)).Select(DateOnly.FromDateTime).ToList();
        if (approved.Count > 0)
        {
            throw new PayRunStateException(
                $"The pay run for {PayPeriod.StartingOn(approved.Min())} is approved; its timesheets, salaries and holidays can't change.");
        }
    }

    /// <summary>The approved periods that start between the two dates, read with a shared lock.</summary>
    public static async Task<IReadOnlyList<PayPeriod>> ApprovedPeriodsAsync(SahodDbContext db, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (a, b) = (from.ToDateTime(TimeOnly.MinValue), to.ToDateTime(TimeOnly.MinValue));
        return (await db.Database
                .SqlQuery<DateTime>($"SELECT PeriodStart AS Value FROM pay_runs WHERE PeriodStart BETWEEN {a} AND {b} AND Status = 'Approved' FOR SHARE")
                .ToListAsync(ct))
            .Select(d => PayPeriod.StartingOn(DateOnly.FromDateTime(d))).ToList();
    }

    /// <summary>Throws if an approved period ends on or after <paramref name="date"/>: a change from that date would reach into it.</summary>
    public static async Task EnsureNothingApprovedFromAsync(SahodDbContext db, DateOnly date, CancellationToken ct)
    {
        var from = date.ToDateTime(TimeOnly.MinValue);
        var approved = (await db.Database
            .SqlQuery<DateTime>($"SELECT PeriodStart AS Value FROM pay_runs WHERE PeriodEnd >= {from} AND Status = 'Approved' FOR SHARE")
            .ToListAsync(ct)).Select(DateOnly.FromDateTime).ToList();
        if (approved.Count > 0)
        {
            throw new PayRunStateException(
                $"The pay run for {PayPeriod.StartingOn(approved.Max())} is already approved, so a change from {date:yyyy-MM-dd} would alter it. Start the change after that period.");
        }
    }
}
