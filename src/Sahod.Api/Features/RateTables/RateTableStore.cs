using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sahod.Api.Data;
using Sahod.Domain;
using Sahod.Domain.Rates;

namespace Sahod.Api.Features.RateTables;

/// <summary>Turns stored rate table versions into domain tables and back.</summary>
public static class RateTableStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(object table) => JsonSerializer.Serialize(table, table.GetType(), Json);

    /// <summary>Builds the domain table, which validates it; a broken table throws <see cref="PayrollRuleException"/>.</summary>
    public static object Deserialize(RateTableKind kind, JsonElement json)
    {
        try
        {
            return kind switch
            {
                RateTableKind.Sss => (object?)json.Deserialize<SssTable>(Json),
                RateTableKind.PhilHealth => json.Deserialize<PhilHealthTable>(Json),
                RateTableKind.PagIbig => json.Deserialize<PagIbigTable>(Json),
                RateTableKind.Withholding or RateTableKind.AnnualIncomeTax => json.Deserialize<WithholdingTable>(Json),
                _ => null,
            } ?? throw new PayrollRuleException("The table is empty.");
        }
        catch (JsonException ex)
        {
            throw new PayrollRuleException($"The {kind} table is not in the expected shape: {ex.Message}");
        }
    }

    public static IEnumerable<(RateTableKind Kind, object Table, DateOnly EffectiveFrom)> Published()
    {
        var rates = PublishedRates.Current;
        yield return (RateTableKind.Sss, rates.Sss, rates.Sss.EffectiveFrom);
        yield return (RateTableKind.PhilHealth, rates.PhilHealth, rates.PhilHealth.EffectiveFrom);
        yield return (RateTableKind.PagIbig, rates.PagIbig, rates.PagIbig.EffectiveFrom);
        yield return (RateTableKind.Withholding, rates.Withholding, rates.Withholding.EffectiveFrom);
        yield return (RateTableKind.AnnualIncomeTax, rates.AnnualIncomeTax, rates.AnnualIncomeTax.EffectiveFrom);
    }

    /// <summary>For each kind, the latest version in effect on <paramref name="date"/> (ADR-003).</summary>
    public static async Task<(StatutoryRates Rates, IReadOnlyList<int> VersionIds)> InEffectOnAsync(SahodDbContext db, DateOnly date, CancellationToken ct)
    {
        var versions = await db.RateTables.AsNoTracking().Where(r => r.EffectiveFrom <= date).ToListAsync(ct);
        var latest = Enum.GetValues<RateTableKind>().ToDictionary(k => k, k =>
            versions.Where(v => v.Kind == k).MaxBy(v => v.EffectiveFrom)
            ?? throw new PayrollRuleException($"No {k} rate table is in effect on {date:yyyy-MM-dd}."));

        T Table<T>(RateTableKind kind) => (T)Deserialize(kind, JsonDocument.Parse(latest[kind].Json).RootElement);
        var rates = new StatutoryRates(
            Table<SssTable>(RateTableKind.Sss),
            Table<PhilHealthTable>(RateTableKind.PhilHealth),
            Table<PagIbigTable>(RateTableKind.PagIbig),
            Table<WithholdingTable>(RateTableKind.Withholding),
            Table<WithholdingTable>(RateTableKind.AnnualIncomeTax));
        return (rates, [.. latest.Values.Select(v => v.Id).Order()]);
    }
}
