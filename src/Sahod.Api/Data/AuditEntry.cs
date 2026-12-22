namespace Sahod.Api.Data;

/// <summary>One recorded action: who did what to which record, and when (FR-12). Rows are only ever added.</summary>
public sealed class AuditEntry
{
    private AuditEntry()
    {
    }

    public AuditEntry(string entity, string entityId, string action, Guid actorId, DateTime atUtc, string? detailsJson)
    {
        Entity = entity;
        EntityId = entityId;
        Action = action;
        ActorId = actorId;
        AtUtc = atUtc;
        DetailsJson = detailsJson;
    }

    public long Id { get; private set; }

    /// <summary>The kind of record, e.g. "Employee".</summary>
    public string Entity { get; private set; } = string.Empty;

    public string EntityId { get; private set; } = string.Empty;

    /// <summary>What happened, e.g. "SalaryAdded".</summary>
    public string Action { get; private set; } = string.Empty;

    public Guid ActorId { get; private set; }

    public DateTime AtUtc { get; private set; }

    /// <summary>The change as JSON, e.g. {"effectiveFrom":"2026-07-01","monthlyBasic":30000}.</summary>
    public string? DetailsJson { get; private set; }
}
