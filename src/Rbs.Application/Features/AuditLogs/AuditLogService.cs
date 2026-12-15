using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;

namespace Rbs.Application.Features.AuditLogs;

public sealed record AuditLogDto(long AuditLogId, DateTime Timestamp, int? UserId, string? UserName, int? ApprovedByUserId, string? ApprovedByName,
    string Action, string EntityName, string? EntityId, string? OldValues, string? NewValues, string? IpAddress);

/// <summary>Read-only audit log viewer (FR-ADM-03). There is no update or delete path for audit rows.</summary>
public sealed class AuditLogService(IRbsDbContext db, ICurrentUser current, IClock clock)
{
    public async Task<PagedResult<AuditLogDto>> SearchAsync(DateOnly? from, DateOnly? to, int? userId, string? action, string? entity,
        PageQuery page, CancellationToken ct)
    {
        var q = db.AuditLogs.AsNoTracking().Where(a => a.OutletId == null || a.OutletId == current.OutletId);
        if (from.HasValue) q = q.Where(a => a.Timestamp >= clock.ToUtc(from.Value.ToDateTime(TimeOnly.MinValue)));
        if (to.HasValue) q = q.Where(a => a.Timestamp < clock.ToUtc(to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        if (userId.HasValue) q = q.Where(a => a.UserId == userId);
        if (!string.IsNullOrWhiteSpace(action)) q = q.Where(a => a.Action == action);
        if (!string.IsNullOrWhiteSpace(entity)) q = q.Where(a => a.EntityName == entity);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(a => a.AuditLogId).Skip(page.Skip).Take(page.SafeSize)
            .Select(a => new AuditLogDto(a.AuditLogId, a.Timestamp, a.UserId,
                db.Users.Where(u => u.UserId == a.UserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(), a.ApprovedByUserId,
                db.Users.Where(u => u.UserId == a.ApprovedByUserId).Select(u => u.Staff != null ? u.Staff.FullName : u.Username).FirstOrDefault(),
                a.Action, a.EntityName, a.EntityId, a.OldValues, a.NewValues, a.IpAddress))
            .ToListAsync(ct);
        return new PagedResult<AuditLogDto>(rows, total, page.SafePage, page.SafeSize);
    }

    public async Task<IReadOnlyList<string>> ActionsAsync(CancellationToken ct) =>
        await db.AuditLogs.AsNoTracking().Select(a => a.Action).Distinct().OrderBy(a => a).ToListAsync(ct);

    public async Task<IReadOnlyList<string>> EntitiesAsync(CancellationToken ct) =>
        await db.AuditLogs.AsNoTracking().Select(a => a.EntityName).Distinct().OrderBy(a => a).ToListAsync(ct);
}
