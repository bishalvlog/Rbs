using System.Text.Json;
using System.Text.Json.Serialization;
using Rbs.Application.Abstractions;
using Rbs.Domain.Entities;

namespace Rbs.Application.Common;

/// <summary>Writes explicit audit rows (Login, Void, Refund...). Create/Update/Delete rows are written by the SaveChanges interceptor.</summary>
public static class Audit
{
    private static readonly JsonSerializerOptions Json = new()
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string? Serialize(object? value) => value is null ? null : JsonSerializer.Serialize(value, Json);

    public static void Write(IRbsDbContext db, ICurrentUser user, IClock clock, string action, string entity,
        object? entityId, object? oldValues = null, object? newValues = null, int? userIdOverride = null, int? outletId = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userIdOverride ?? (user.IsAuthenticated ? user.UserId : null),
            ApprovedByUserId = user.ApprovedByUserId,
            OutletId = outletId ?? (user.IsAuthenticated ? user.OutletId : null),
            Action = action,
            EntityName = entity,
            EntityId = entityId?.ToString(),
            OldValues = Serialize(oldValues),
            NewValues = Serialize(newValues),
            IpAddress = user.IpAddress,
            Timestamp = clock.UtcNow,
        });
    }
}
