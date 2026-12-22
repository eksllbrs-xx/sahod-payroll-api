using System.Text.Json;
using Sahod.Api.Data;

namespace Sahod.Api.Infrastructure;

internal static class Audit
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adds an audit row to the same SaveChanges as the change, so both commit or neither does.</summary>
    public static void Record(this SahodDbContext db, string entity, object entityId, string action, Guid actorId, DateTime atUtc, object? details = null) =>
        db.AuditEntries.Add(new AuditEntry(entity, entityId.ToString()!, action, actorId, atUtc,
            details is null ? null : JsonSerializer.Serialize(details, Json)));
}
