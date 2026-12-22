using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Calendar;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Features.Holidays;

public sealed record HolidayDto(DateOnly Date, HolidayKind Kind, [property: Required, StringLength(Holiday.NameMaxLength)] string Name);

public static class HolidayEndpoints
{
    public static IEndpointRouteBuilder MapHolidayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/holidays").WithTags("Holidays").RequireAuthorization(AuthSetup.PayrollStaffPolicy);
        group.MapGet("/{year:int:range(2000,2100)}", Get).WithSummary("The holiday calendar of a year");
        group.MapPut("/{year:int:range(2000,2100)}", Replace).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Replace the whole holiday calendar of a year, as proclaimed");
        return app;
    }

    private static async Task<Ok<List<HolidayDto>>> Get(int year, SahodDbContext db, CancellationToken ct)
    {
        var (from, to) = YearRange(year);
        var holidays = await db.Holidays.AsNoTracking()
            .Where(h => h.Date >= from && h.Date <= to)
            .OrderBy(h => h.Date)
            .Select(h => new HolidayDto(h.Date, h.Kind, h.Name))
            .ToListAsync(ct);
        return TypedResults.Ok(holidays);
    }

    private static async Task<Results<Ok<List<HolidayDto>>, ValidationProblem>> Replace(
        int year, List<HolidayDto> holidays, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        var (from, to) = YearRange(year);
        var errors = new List<string>();
        errors.AddRange(holidays.Where(h => h.Date < from || h.Date > to).Select(h => $"{h.Date:yyyy-MM-dd} is not in {year}."));
        errors.AddRange(holidays.GroupBy(h => h.Date).Where(g => g.Count() > 1).Select(g => $"{g.Key:yyyy-MM-dd} is listed twice."));
        errors.AddRange(holidays.Where(h => !Enum.IsDefined(h.Kind)).Select(h => $"{h.Date:yyyy-MM-dd} has an unknown kind."));
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["holidays"] = [.. errors] });
        }

        // Delete and insert in one transaction: readers see the old calendar or the new one, never half of each.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Dates inside approved periods must stay as they were (FR-11); the rest of the year can change.
        var approved = await PeriodLocks.ApprovedPeriodsAsync(db, from, to, ct);
        var before = await db.Holidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= to).ToListAsync(ct);
        static IEnumerable<string> Inside(IEnumerable<(DateOnly Date, HolidayKind Kind)> list, IReadOnlyList<PayPeriod> periods) =>
            list.Where(h => periods.Any(p => p.Contains(h.Date))).Select(h => $"{h.Date:yyyy-MM-dd}:{h.Kind}").Order();
        if (!Inside(before.Select(h => (h.Date, h.Kind)), approved).SequenceEqual(Inside(holidays.Select(h => (h.Date, h.Kind)), approved)))
        {
            throw new PayRunStateException("This would change holidays inside an approved pay period. Only dates outside approved periods can change.");
        }

        await db.Holidays.Where(h => h.Date >= from && h.Date <= to).ExecuteDeleteAsync(ct);
        db.Holidays.AddRange(holidays.Select(h => new Holiday(h.Date, h.Kind, h.Name)));
        db.Record("HolidayCalendar", year, "HolidaysReplaced", principal.GetUserId(), time.GetUtcNow().UtcDateTime, new { Count = holidays.Count });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return TypedResults.Ok(holidays.OrderBy(h => h.Date).ToList());
    }

    private static (DateOnly From, DateOnly To) YearRange(int year) => (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
}
