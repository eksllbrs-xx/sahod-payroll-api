using Sahod.Domain.Rates;

namespace Sahod.Api.Data;

/// <summary>One version of a statutory rate table, as JSON. Never updated or deleted: a trigger refuses it (ADR-003).</summary>
public sealed class RateTableVersion
{
    private RateTableVersion()
    {
    }

    public RateTableVersion(RateTableKind kind, DateOnly effectiveFrom, string json, Guid? createdBy, DateTime createdUtc)
    {
        Kind = kind;
        EffectiveFrom = effectiveFrom;
        Json = json;
        CreatedBy = createdBy;
        CreatedUtc = createdUtc;
    }

    public int Id { get; private set; }

    public RateTableKind Kind { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public string Json { get; private set; } = string.Empty;

    /// <summary>Null for the versions seeded at installation.</summary>
    public Guid? CreatedBy { get; private set; }

    public DateTime CreatedUtc { get; private set; }
}

/// <summary>Which rate table versions a pay run was computed with.</summary>
public sealed class PayRunRateTable
{
    public Guid PayRunId { get; set; }

    public int RateTableId { get; set; }
}
