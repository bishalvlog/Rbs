using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;

namespace Rbs.Application.Common;

/// <summary>
/// Permission checks for the current request (FR-AUTH-03, NFR-SEC-03). A missing permission that a manager
/// can grant (FR-AUTH-05) is satisfied by a valid one-action X-Override-Token, which is consumed here.
/// </summary>
public sealed class PermissionService(IRbsDbContext db, ICurrentUser user, IClock clock, IMemoryCache cache, ITokenService tokens)
{
    private readonly HashSet<string> _overridden = [];

    public static string CacheKey(int roleId) => $"role-perms:{roleId}";

    public async Task<IReadOnlySet<string>> ForRoleAsync(int roleId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey(roleId), out IReadOnlySet<string>? cached) && cached is not null) return cached;
        var codes = await db.RolePermissions.Where(rp => rp.RoleId == roleId)
            .Select(rp => rp.Permission!.Code).ToListAsync(ct);
        var set = codes.ToHashSet();
        cache.Set(CacheKey(roleId), (IReadOnlySet<string>)set, TimeSpan.FromMinutes(10));
        return set;
    }

    public void Invalidate(int roleId) => cache.Remove(CacheKey(roleId));

    public async Task<IReadOnlySet<string>> ForUserAsync(int userId, CancellationToken ct = default)
    {
        var roleId = await db.Users.Where(u => u.UserId == userId && u.IsActive).Select(u => (int?)u.RoleId).FirstOrDefaultAsync(ct);
        return roleId is null ? new HashSet<string>() : await ForRoleAsync(roleId.Value, ct);
    }

    public async Task<bool> HasAsync(string permission, CancellationToken ct = default) =>
        user.IsAuthenticated && (await ForUserAsync(user.UserId, ct)).Contains(permission);

    /// <summary>Passes if the user has the permission or presents a valid manager override; otherwise throws 403.</summary>
    public async Task DemandAsync(string permission, CancellationToken ct = default)
    {
        if (!user.IsAuthenticated) throw new ForbiddenException("Sign in first.", permission);
        if (await HasAsync(permission, ct) || _overridden.Contains(permission)) return;
        if (Perm.Overridable.Contains(permission) && !string.IsNullOrWhiteSpace(user.OverrideToken))
        {
            var hash = tokens.HashToken(user.OverrideToken);
            var now = clock.UtcNow;
            var token = await db.OverrideTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
            if (token is not null && token.UsedAt is null && token.ExpiresAt > now
                && token.PermissionCode == permission && token.RequestedByUserId == user.UserId
                && (await ForUserAsync(token.ApproverUserId, ct)).Contains(permission))
            {
                token.UsedAt = now;
                await db.SaveChangesAsync(ct);
                user.ApprovedByUserId = token.ApproverUserId;
                _overridden.Add(permission);
                return;
            }
            throw new ForbiddenException("The manager approval has expired or was already used. Ask for the PIN again.", permission);
        }
        throw Perm.Overridable.Contains(permission)
            ? new ForbiddenException("This action needs manager approval.", permission)
            : new ForbiddenException("You don't have permission for this action.", permission);
    }
}
