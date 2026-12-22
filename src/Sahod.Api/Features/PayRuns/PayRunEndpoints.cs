using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Calendar;
using Sahod.Domain.Pay;
using Sahod.Domain.PayRuns;

namespace Sahod.Api.Features.PayRuns;

public sealed record PreparePayRunRequest(DateOnly PeriodStart);

public sealed record PayRunTotals(int Payslips, decimal Gross, decimal Deductions, decimal Net, decimal EmployerContributions);

public sealed record PayRunResponse(
    Guid Id,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    PayRunStatus Status,
    Guid PreparedBy,
    DateTime PreparedUtc,
    Guid? ApprovedBy,
    DateTime? ApprovedUtc,
    PayRunTotals Totals,
    IReadOnlyList<int> RateTableIds,
    IReadOnlyList<Exclusion> Exclusions);

public sealed record PayslipSummary(Guid Id, Guid EmployeeId, string EmployeeNo, string EmployeeName, decimal Gross, decimal Deductions, decimal Net);

public sealed record PayslipLineResponse(string Code, string Description, LineKind Kind, decimal? Quantity, decimal? Rate, decimal Amount);

public sealed record PayslipResponse(
    Guid Id,
    Guid PayRunId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    PayRunStatus Status,
    Guid EmployeeId,
    string EmployeeNo,
    string EmployeeName,
    decimal MonthlyBasic,
    decimal TaxablePay,
    decimal Gross,
    decimal Deductions,
    decimal Net,
    decimal EmployerContributions,
    IReadOnlyList<PayslipLineResponse> Lines);

public static class PayRunEndpoints
{
    public static IEndpointRouteBuilder MapPayRunEndpoints(this IEndpointRouteBuilder app)
    {
        var runs = app.MapGroup("/api/pay-runs").WithTags("Pay runs").RequireAuthorization(AuthSetup.PayrollStaffPolicy);
        runs.MapGet("/", List).WithSummary("Pay runs, newest period first");
        runs.MapGet("/{id:guid}", Get);
        runs.MapGet("/{id:guid}/payslips", Payslips);
        runs.MapPost("/", Prepare).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Prepare a draft run for a period (periodStart is the 1st or the 16th)");
        runs.MapPost("/{id:guid}/recompute", Recompute).RequireAuthorization(AuthSetup.PayrollOfficerPolicy)
            .WithSummary("Recompute a draft after corrections");
        runs.MapPost("/{id:guid}/approve", Approve).RequireAuthorization(AuthSetup.ApproverPolicy)
            .WithSummary("Approve a draft; it can never change again. Not by the person who prepared it");
        runs.MapDelete("/{id:guid}", Discard).RequireAuthorization(AuthSetup.PayrollOfficerPolicy).WithSummary("Discard a draft");

        app.MapGet("/api/payslips/{id:guid}", GetPayslip).WithTags("Payslips").RequireAuthorization(AuthSetup.PayrollStaffPolicy);
        return app;
    }

    private static async Task<Ok<List<PayRunResponse>>> List(SahodDbContext db, CancellationToken ct)
    {
        var ids = await db.PayRuns.AsNoTracking().OrderByDescending(r => r.PeriodStart).Select(r => r.Id).ToListAsync(ct);
        var result = new List<PayRunResponse>();
        foreach (var id in ids)
        {
            result.Add((await ResponseAsync(db, id, ct))!);
        }

        return TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<PayRunResponse>, NotFound>> Get(Guid id, SahodDbContext db, CancellationToken ct) =>
        await ResponseAsync(db, id, ct) is { } run ? TypedResults.Ok(run) : TypedResults.NotFound();

    private static async Task<Results<Ok<List<PayslipSummary>>, NotFound>> Payslips(Guid id, SahodDbContext db, CancellationToken ct)
    {
        if (!await db.PayRuns.AnyAsync(r => r.Id == id, ct))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await db.Payslips.AsNoTracking()
            .Where(p => p.PayRunId == id)
            .OrderBy(p => p.EmployeeNo)
            .Select(p => new PayslipSummary(p.Id, p.EmployeeId, p.EmployeeNo, p.EmployeeName, p.Gross, p.Deductions, p.Net))
            .ToListAsync(ct));
    }

    private static async Task<Results<Ok<PayslipResponse>, NotFound>> GetPayslip(Guid id, SahodDbContext db, CancellationToken ct) =>
        await PayslipAsync(db, id, ct) is { } payslip ? TypedResults.Ok(payslip) : TypedResults.NotFound();

    private static async Task<Results<Created<PayRunResponse>, ProblemHttpResult>> Prepare(
        PreparePayRunRequest request, ClaimsPrincipal principal, SahodDbContext db, PayRunService service, TimeProvider time, CancellationToken ct)
    {
        var period = PayPeriod.StartingOn(request.PeriodStart); // 400 unless the 1st or the 16th
        if (await db.PayRuns.AnyAsync(r => r.PeriodStart == period.Start, ct))
        {
            return AlreadyPrepared(period);
        }

        var actor = principal.GetUserId();
        var now = time.GetUtcNow().UtcDateTime;
        var run = new PayRun(period, actor, now);

        // Claim the period first, on its own: a second prepare of the same period then fails on the unique index
        // straight away. Computing inside the same transaction as the claim let two prepares hold range locks on
        // payslips and deadlock (found by PayRunRaceTests; see ADR-009).
        db.PayRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return AlreadyPrepared(period); // two officers prepared the same period at the same moment
        }

        // Then compute under the run's row lock, like a recompute. If this fails the empty draft stays and can be
        // recomputed or discarded.
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAsync(db, run.Id, ct);
            await service.ComputeAsync(run, actor, ct, isNew: true);
            db.Record("PayRun", run.Id, "PayRunPrepared", actor, now, new { run.PeriodStart });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        return TypedResults.Created($"/api/pay-runs/{run.Id}", (await ResponseAsync(db, run.Id, ct))!);

        static ProblemHttpResult AlreadyPrepared(PayPeriod period) => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict, title: "Pay run exists",
            detail: $"There is already a pay run for {period}. Recompute it, or discard it first.");
    }

    private static Task<Results<Ok<PayRunResponse>, NotFound, ProblemHttpResult>> Recompute(
        Guid id, ClaimsPrincipal principal, SahodDbContext db, PayRunService service, TimeProvider time, CancellationToken ct)
    {
        var actor = principal.GetUserId();
        return ChangeAsync(db, id, actor, time, "PayRunRecomputed", run => service.ComputeAsync(run, actor, ct), ct);
    }

    private static Task<Results<Ok<PayRunResponse>, NotFound, ProblemHttpResult>> Approve(
        Guid id, ClaimsPrincipal principal, SahodDbContext db, PayRunService service, TimeProvider time, CancellationToken ct)
    {
        var actor = principal.GetUserId();
        return ChangeAsync(db, id, actor, time, "PayRunApproved", async run =>
        {
            run.EnsureDraft("approved again"); // before the inputs check, so a second approval gets the clearer message
            run.Approve(actor, time.GetUtcNow().UtcDateTime, await service.CurrentInputsHashAsync(run.Period, ct));
        }, ct);
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> Discard(
        Guid id, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var run = await LockAsync(db, id, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        run.EnsureDraft("discarded"); // 409 once approved
        await db.PayslipLines.Where(l => db.Payslips.Any(p => p.Id == l.PayslipId && p.PayRunId == id)).ExecuteDeleteAsync(ct);
        await db.Payslips.Where(p => p.PayRunId == id).ExecuteDeleteAsync(ct);
        await db.PayRunRateTables.Where(x => x.PayRunId == id).ExecuteDeleteAsync(ct);
        await db.PayRuns.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        db.Record("PayRun", id, "PayRunDiscarded", principal.GetUserId(), time.GetUtcNow().UtcDateTime, new { run.PeriodStart });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Runs a change on a locked pay run (ADR-005): simultaneous changes to one run queue on the row lock, and
    /// each one sees the run as the previous one left it. Domain exceptions roll back and become 409 or 403.
    /// </summary>
    private static async Task<Results<Ok<PayRunResponse>, NotFound, ProblemHttpResult>> ChangeAsync(
        SahodDbContext db, Guid id, Guid actor, TimeProvider time, string action, Func<PayRun, Task> change, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var run = await LockAsync(db, id, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        await change(run);
        db.Record("PayRun", id, action, actor, time.GetUtcNow().UtcDateTime, new { run.PeriodStart, run.Version });

        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Pay run changed",
                detail: "The pay run was changed by someone else at the same time. Reload it and try again.");
        }

        return TypedResults.Ok((await ResponseAsync(db, id, ct))!);
    }

    private static async Task<PayRun?> LockAsync(SahodDbContext db, Guid id, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<Guid>($"SELECT Id AS Value FROM pay_runs WHERE Id = {id} FOR UPDATE").ToListAsync(ct);
        return locked.Count == 0 ? null : await db.PayRuns.SingleAsync(r => r.Id == id, ct);
    }

    private static async Task<PayRunResponse?> ResponseAsync(SahodDbContext db, Guid id, CancellationToken ct)
    {
        var run = await db.PayRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (run is null)
        {
            return null;
        }

        var payslips = await db.Payslips.AsNoTracking().Where(p => p.PayRunId == id)
            .Select(p => new { p.Gross, p.Deductions, p.Net, p.EmployerContributions }).ToListAsync(ct);
        var rateIds = await db.PayRunRateTables.AsNoTracking().Where(x => x.PayRunId == id).Select(x => x.RateTableId).OrderBy(x => x).ToListAsync(ct);
        var totals = new PayRunTotals(payslips.Count, payslips.Sum(p => p.Gross), payslips.Sum(p => p.Deductions),
            payslips.Sum(p => p.Net), payslips.Sum(p => p.EmployerContributions));
        return new PayRunResponse(run.Id, run.PeriodStart, run.PeriodEnd, run.Status, run.PreparedBy, run.PreparedUtc,
            run.ApprovedBy, run.ApprovedUtc, totals, rateIds, run.Exclusions);
    }

    internal static async Task<PayslipResponse?> PayslipAsync(SahodDbContext db, Guid id, CancellationToken ct)
    {
        var found = await (
            from slip in db.Payslips.AsNoTracking().Include(x => x.Lines)
            join run in db.PayRuns.AsNoTracking() on slip.PayRunId equals run.Id
            where slip.Id == id
            select new { Payslip = slip, Run = run }).SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        var (p, r) = (found.Payslip, found.Run);
        return new PayslipResponse(p.Id, r.Id, r.PeriodStart, r.PeriodEnd, r.Status, p.EmployeeId, p.EmployeeNo, p.EmployeeName,
            p.MonthlyBasic, p.TaxablePay, p.Gross, p.Deductions, p.Net, p.EmployerContributions,
            [.. p.Lines.OrderBy(l => l.Sequence).Select(l => new PayslipLineResponse(l.Code, l.Description, l.Kind, l.Quantity, l.Rate, l.Amount))]);
    }
}
