using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Api.Infrastructure;
using Sahod.Api.Infrastructure.Auth;
using Sahod.Domain.Rates;

namespace Sahod.Api.Features.RateTables;

/// <param name="Table">The table in the same shape GET returns, including its effectiveFrom.</param>
public sealed record AddRateTableRequest(RateTableKind Kind, JsonElement Table);

public sealed record RateTableResponse(int Id, RateTableKind Kind, DateOnly EffectiveFrom, JsonElement Table, DateTime CreatedUtc);

public static class RateTableEndpoints
{
    public static IEndpointRouteBuilder MapRateTableEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/rate-tables").WithTags("Rate tables");
        group.MapGet("/", List).RequireAuthorization(AuthSetup.RateReaderPolicy).WithSummary("Every version of every rate table");
        group.MapPost("/", Add).RequireAuthorization(AuthSetup.AdminPolicy)
            .WithSummary("Add a new version of a table; versions are never edited (ADR-003)");
        return app;
    }

    private static async Task<Ok<List<RateTableResponse>>> List(SahodDbContext db, CancellationToken ct)
    {
        var versions = await db.RateTables.AsNoTracking().ToListAsync(ct);
        // In enum order (SSS, PhilHealth, Pag-IBIG, BIR), not the alphabetical order of the stored names.
        return TypedResults.Ok(versions.OrderBy(r => r.Kind).ThenBy(r => r.EffectiveFrom).Select(Response).ToList());
    }

    private static async Task<Results<Created<RateTableResponse>, ProblemHttpResult>> Add(
        AddRateTableRequest request, ClaimsPrincipal principal, SahodDbContext db, TimeProvider time, CancellationToken ct)
    {
        var table = RateTableStore.Deserialize(request.Kind, request.Table); // 400 if invalid
        var effectiveFrom = (DateOnly)table.GetType().GetProperty("EffectiveFrom")!.GetValue(table)!;
        var now = time.GetUtcNow().UtcDateTime;
        var version = new RateTableVersion(request.Kind, effectiveFrom, RateTableStore.Serialize(table), principal.GetUserId(), now);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PeriodLocks.EnsureNothingApprovedFromAsync(db, effectiveFrom, ct); // 409: it would change an approved run's rates
        db.RateTables.Add(version);
        db.Record("RateTable", request.Kind, "RateTableAdded", principal.GetUserId(), now, new { Kind = request.Kind.ToString(), effectiveFrom });
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Version exists",
                detail: $"There is already a {request.Kind} table from {effectiveFrom:yyyy-MM-dd}; versions can't be replaced.");
        }

        return TypedResults.Created("/api/rate-tables", Response(version));
    }

    private static RateTableResponse Response(RateTableVersion v) =>
        new(v.Id, v.Kind, v.EffectiveFrom, JsonDocument.Parse(v.Json).RootElement.Clone(), v.CreatedUtc);
}
