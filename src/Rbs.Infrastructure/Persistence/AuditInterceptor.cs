using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Rbs.Application.Abstractions;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Infrastructure.Persistence;

/// <summary>
/// Fills audit columns, turns deletes into soft deletes, blocks edits to audit rows and writes a Create/Update/Delete
/// audit row with old and new values for every business entity (FR-ADM-02, NFR-SEC-06).
/// </summary>
public sealed class AuditInterceptor(ICurrentUser user, IClock clock) : SaveChangesInterceptor
{
    private static readonly HashSet<string> Secret = [nameof(User.PasswordHash), nameof(User.PinHash)];
    private static readonly HashSet<string> Skip = [nameof(IConcurrencyVersioned.RowVersion), nameof(AuditableEntity.CreatedAt),
        nameof(AuditableEntity.CreatedBy), nameof(AuditableEntity.UpdatedAt), nameof(AuditableEntity.UpdatedBy)];

    private readonly List<(EntityEntry Entry, string Action, string? Old, string? New)> _pending = [];

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Prepare(eventData.Context!);
        return base.SavingChangesAsync(eventData, result, ct);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Prepare(eventData.Context!);
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
    {
        if (Flush(eventData.Context!)) await eventData.Context!.SaveChangesAsync(ct);
        return await base.SavedChangesAsync(eventData, result, ct);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (Flush(eventData.Context!)) eventData.Context!.SaveChanges();
        return base.SavedChanges(eventData, result);
    }

    private void Prepare(DbContext db)
    {
        var now = clock.UtcNow;
        int? userId = user.IsAuthenticated ? user.UserId : null;
        foreach (var entry in db.ChangeTracker.Entries<AuditLog>())
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Audit log rows cannot be edited or deleted (FR-ADM-03).");

        foreach (var entry in db.ChangeTracker.Entries<AuditableEntity>().ToList())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy ??= userId;
                    _pending.Add((entry, "Create", null, Values(entry, original: false)));
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = userId;
                    var deleted = entry.Property(nameof(AuditableEntity.IsDeleted)) is { IsModified: true, CurrentValue: true };
                    var (oldV, newV) = Changes(entry);
                    if (deleted || newV is not null) _pending.Add((entry, deleted ? "Delete" : "Update", oldV, newV));
                    break;
                case EntityState.Deleted:
                    var before = Values(entry, original: true);
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = userId;
                    _pending.Add((entry, "Delete", before, null));
                    break;
            }
        }

        foreach (var entry in db.ChangeTracker.Entries<IConcurrencyVersioned>())
            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Entity.RowVersion = Guid.NewGuid().ToByteArray();
    }

    private bool Flush(DbContext db)
    {
        if (_pending.Count == 0) return false;
        var items = _pending.ToList();
        _pending.Clear();
        foreach (var (entry, action, oldV, newV) in items)
        {
            var key = entry.Metadata.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name).CurrentValue?.ToString());
            db.Set<AuditLog>().Add(new AuditLog
            {
                UserId = user.IsAuthenticated ? user.UserId : null,
                ApprovedByUserId = user.ApprovedByUserId,
                OutletId = entry.Entity is IOutletOwned o ? o.OutletId : user.IsAuthenticated ? user.OutletId : null,
                Action = action,
                EntityName = entry.Metadata.ClrType.Name,
                EntityId = string.Join(",", key),
                OldValues = oldV,
                NewValues = newV,
                IpAddress = user.IpAddress,
                Timestamp = clock.UtcNow,
            });
        }
        return true;
    }

    private static string Values(EntityEntry entry, bool original) => JsonSerializer.Serialize(entry.Properties
        .Where(p => !Skip.Contains(p.Metadata.Name))
        .ToDictionary(p => p.Metadata.Name, p => Secret.Contains(p.Metadata.Name) ? "***" : original ? p.OriginalValue : p.CurrentValue));

    private static (string? Old, string? New) Changes(EntityEntry entry)
    {
        var changed = entry.Properties.Where(p => p.IsModified && !Skip.Contains(p.Metadata.Name) && !Equals(p.OriginalValue, p.CurrentValue)).ToList();
        if (changed.Count == 0) return (null, null);
        return (JsonSerializer.Serialize(changed.ToDictionary(p => p.Metadata.Name, p => Secret.Contains(p.Metadata.Name) ? "***" : p.OriginalValue)),
                JsonSerializer.Serialize(changed.ToDictionary(p => p.Metadata.Name, p => Secret.Contains(p.Metadata.Name) ? "***" : p.CurrentValue)));
    }
}
