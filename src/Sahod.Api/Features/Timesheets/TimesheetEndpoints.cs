using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain;
using Sahod.Domain.Calendar;
using Sahod.Domain.Employees;
using Sahod.Domain.Pay;
using Sahod.Domain.Timesheets;

namespace Sahod.Api.Features.Timesheets;

public sealed record TimesheetRequest(decimal RegularHours, decimal OvertimeHours = 0, decimal NightHours = 0, bool Absent = false);

public sealed record TimesheetResponse(Guid EmployeeId, DateOnly Date, DayType DayType, decimal RegularHours, decimal OvertimeHours, decimal NightHours, bool Absent);

public sealed record ImportResult(int Rows, int Created, int Updated);

public static class TimesheetEndpoints
{
    private const int MaxRangeDays = 62;
    private const int MaxImportBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapTimesheetEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/timesheets").WithTags("Timesheets").RequireAuthorization(AuthSetup.PayrollStaffPolicy);
        group.MapGet("/", List).WithSummary("Entries between two dates (at most 62 days), optionally for one employee");
        group.MapPut("/{employeeId:guid}/{date}", Put).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Record or replace one employee's hours for one date");
        group.MapDelete("/{employeeId:guid}/{date}", Delete).RequireAuthorization(AuthSetup.PayrollOfficerPolicy);
        group.MapPost("/import", Import).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .Accepts<string>("text/csv")
            .WithSummary("Import a CSV of entries: every row is saved, or none and the errors are listed by line");
        return app;
    }

    private static async Task<Results<Ok<List<TimesheetResponse>>, ValidationProblem>> List(
        DateOnly from, DateOnly to, SahodDbContext db, Guid? employeeId = null, CancellationToken ct = default)
    {
        if (to < from || to.DayNumber - from.DayNumber >= MaxRangeDays)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["to"] = [$"'to' must be on or after 'from', at most {MaxRangeDays} days in all."],
            });
        }

        var entries = await db.TimesheetEntries.AsNoTracking()
            .Where(t => t.WorkDate >= from && t.WorkDate <= to && (employeeId == null || t.EmployeeId == employeeId))
            .OrderBy(t => t.WorkDate).ThenBy(t => t.EmployeeId)
            .ToListAsync(ct);
        var restDays = await db.Employees.AsNoTracking()
            .Where(e => entries.Select(t => t.EmployeeId).Distinct().Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.RestDays, ct);
        var holidays = await HolidaysAsync(db, from, to, ct);

        return TypedResults.Ok(entries.Select(t => Response(t, new WorkCalendar(restDays[t.EmployeeId], holidays))).ToList());
    }

    private static async Task<Results<Ok<TimesheetResponse>, NotFound, ProblemHttpResult>> Put(
        Guid employeeId, DateOnly date, TimesheetRequest request, SahodDbContext db, CancellationToken ct)
    {
        var employee = await db.Employees.AsNoTracking().SingleOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
        {
            return TypedResults.NotFound();
        }

        var day = new WorkDay(date, request.RegularHours, request.OvertimeHours, request.NightHours, request.Absent);
        var calendar = new WorkCalendar(employee.RestDays, await HolidaysAsync(db, date, date, ct));
        Check(employee, day, calendar); // 400 with the rule's message

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PeriodLocks.EnsureOpenAsync(db, date, date, ct); // 409 once the period is approved
        var entry = await db.TimesheetEntries.SingleOrDefaultAsync(t => t.EmployeeId == employeeId && t.WorkDate == date, ct);
        if (entry is null)
        {
            entry = new TimesheetEntry(employeeId, day);
            db.TimesheetEntries.Add(entry);
        }
        else
        {
            entry.Set(day);
        }

        if (await SaveAsync(db, ct) is { } conflict)
        {
            return conflict;
        }

        await tx.CommitAsync(ct);
        return TypedResults.Ok(Response(entry, calendar));
    }

    private static async Task<NoContent> Delete(Guid employeeId, DateOnly date, SahodDbContext db, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PeriodLocks.EnsureOpenAsync(db, date, date, ct);
        await db.TimesheetEntries.Where(t => t.EmployeeId == employeeId && t.WorkDate == date).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent(); // idempotent
    }

    private static async Task<Results<Ok<ImportResult>, ProblemHttpResult>> Import(HttpRequest request, SahodDbContext db, CancellationToken ct)
    {
        if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "text/csv", StringComparison.OrdinalIgnoreCase))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Send a CSV file",
                detail: "Send the file as the request body with Content-Type: text/csv.");
        }

        if (request.ContentLength > MaxImportBytes)
        {
            return TooLarge();
        }

        var buffer = new char[MaxImportBytes + 1];
        using var reader = new StreamReader(request.Body);
        var length = await reader.ReadBlockAsync(buffer, ct);
        if (length > MaxImportBytes)
        {
            return TooLarge();
        }

        var (rows, errors) = TimesheetCsv.Parse(new StringReader(new string(buffer, 0, length)));

        var numbers = rows.Select(r => r.EmployeeNo).Distinct().ToList();
        var employees = await db.Employees.AsNoTracking().Where(e => numbers.Contains(e.EmployeeNo)).ToDictionaryAsync(e => e.EmployeeNo, ct);
        var holidays = rows.Count == 0 ? [] : await HolidaysAsync(db, rows.Min(r => r.Day.Date), rows.Max(r => r.Day.Date), ct);

        var valid = new List<(Employee Employee, WorkDay Day)>();
        var firstLine = new Dictionary<(string, DateOnly), int>();
        foreach (var row in rows)
        {
            if (!employees.TryGetValue(row.EmployeeNo, out var employee))
            {
                errors.Add(new RowError(row.Line, $"There is no employee {row.EmployeeNo}."));
                continue;
            }

            if (!firstLine.TryAdd((row.EmployeeNo, row.Day.Date), row.Line))
            {
                errors.Add(new RowError(row.Line, $"{row.EmployeeNo} on {row.Day.Date:yyyy-MM-dd} is already on line {firstLine[(row.EmployeeNo, row.Day.Date)]}."));
                continue;
            }

            try
            {
                Check(employee, row.Day, new WorkCalendar(employee.RestDays, holidays));
                valid.Add((employee, row.Day));
            }
            catch (PayrollRuleException ex)
            {
                errors.Add(new RowError(row.Line, ex.Message));
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Nothing was imported",
                detail: $"{errors.Count} row(s) have errors. Fix them and import the whole file again.",
                extensions: new Dictionary<string, object?> { ["rowErrors"] = errors.OrderBy(e => e.Line).ToList() });
        }

        // Update existing entries and add the rest, in one transaction.
        var ids = valid.Select(v => v.Employee.Id).Distinct().ToList();
        var (from, to) = (valid.Min(v => v.Day.Date), valid.Max(v => v.Day.Date));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PeriodLocks.EnsureOpenAsync(db, from, to, ct);
        var existing = await db.TimesheetEntries
            .Where(t => ids.Contains(t.EmployeeId) && t.WorkDate >= from && t.WorkDate <= to)
            .ToDictionaryAsync(t => (t.EmployeeId, t.WorkDate), ct);
        var created = 0;
        foreach (var (employee, day) in valid)
        {
            if (existing.TryGetValue((employee.Id, day.Date), out var entry))
            {
                entry.Set(day);
            }
            else
            {
                db.TimesheetEntries.Add(new TimesheetEntry(employee.Id, day));
                created++;
            }
        }

        if (await SaveAsync(db, ct) is { } conflict)
        {
            return conflict;
        }

        await tx.CommitAsync(ct);
        return TypedResults.Ok(new ImportResult(valid.Count, created, valid.Count - created));

        static ProblemHttpResult TooLarge() => TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge,
            title: "File too large", detail: $"A file can be at most {MaxImportBytes / 1024} KB; split it into several imports.");
    }

    private static void Check(Employee employee, WorkDay day, WorkCalendar calendar)
    {
        if (!employee.IsEmployedOn(day.Date))
        {
            throw new PayrollRuleException($"{day.Date:yyyy-MM-dd}: {employee.EmployeeNo} was not employed on this date.");
        }

        TimesheetRules.Check(day, calendar.Classify(day.Date));
    }

    private static async Task<ProblemHttpResult?> SaveAsync(SahodDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Changed at the same time",
                detail: "Someone saved an entry for the same employee and date at the same moment. Reload and try again.");
        }
    }

    internal static Task<Dictionary<DateOnly, HolidayKind>> HolidaysAsync(SahodDbContext db, DateOnly from, DateOnly to, CancellationToken ct) =>
        db.Holidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= to).ToDictionaryAsync(h => h.Date, h => h.Kind, ct);

    private static TimesheetResponse Response(TimesheetEntry t, WorkCalendar calendar) =>
        new(t.EmployeeId, t.WorkDate, calendar.Classify(t.WorkDate), t.RegularHours, t.OvertimeHours, t.NightHours, t.Absent);
}
