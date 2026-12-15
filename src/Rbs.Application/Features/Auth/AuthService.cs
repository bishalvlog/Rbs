using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Settings;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Auth;

/// <summary>Login, refresh-token rotation, PIN login and manager PIN override (FR-AUTH-01, 04, 05, 06; gaps I1, I3).</summary>
public sealed class AuthService(
    IRbsDbContext db, ICurrentUser current, IClock clock, IPasswordService passwords,
    ITokenService tokens, PermissionService permissions, ITenantContext tenant, SystemSettingService settings)
{
    private static readonly TimeSpan SessionRefreshLifetime = TimeSpan.FromHours(12);

    /// <summary>How long a just-rotated refresh token is still accepted, for concurrent refreshes (see RefreshAsync).</summary>
    private static readonly TimeSpan RotationGrace = TimeSpan.FromSeconds(30);

    // lockout and approval limits are system settings an admin can change at runtime
    private Task<int> MaxFailedAttemptsAsync(CancellationToken ct) => settings.GetIntAsync(SystemSettingKeys.MaxFailedLogins, ct);
    private async Task<TimeSpan> LockoutDurationAsync(CancellationToken ct) => TimeSpan.FromMinutes(await settings.GetIntAsync(SystemSettingKeys.LockoutMinutes, ct));

    public async Task<AuthResult> LoginAsync(LoginRequest request, string? device, CancellationToken ct)
    {
        var user = await db.Users.Include(u => u.Staff)
            .FirstOrDefaultAsync(u => u.Username == request.Username.Trim(), ct);
        if (user is null) throw new AuthenticationFailedException("Incorrect username or password.");
        var now = clock.UtcNow;
        if (user.LockoutEnd > now)
            throw new LockedException($"Account locked after {await MaxFailedAttemptsAsync(ct)} failed attempts.", user.LockoutEnd.Value);
        if (!user.IsActive) throw new AuthenticationFailedException("This account is deactivated.");

        if (!passwords.Verify(user, user.PasswordHash, request.Password))
        {
            await RegisterFailureAsync(user, isPin: false, ct);
            throw new AuthenticationFailedException("Incorrect username or password.");
        }

        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        return await CompleteLoginAsync(user, device, request.RememberMe, "Login", ct);
    }

    public async Task<AuthResult> PinLoginAsync(PinLoginRequest request, string? device, CancellationToken ct)
    {
        var user = await db.Users.Include(u => u.Staff).FirstOrDefaultAsync(u => u.UserId == request.UserId, ct);
        if (user is null || !user.IsActive || user.PinHash is null)
            throw new AuthenticationFailedException("PIN sign-in is not set up for this user.");
        var now = clock.UtcNow;
        if (user.PinLockoutEnd > now) throw new LockedException("PIN locked after 5 wrong tries.", user.PinLockoutEnd.Value);
        if (user.LockoutEnd > now) throw new LockedException("Account locked.", user.LockoutEnd.Value);
        if (!passwords.Verify(user, user.PinHash, request.Pin))
        {
            await RegisterFailureAsync(user, isPin: true, ct);
            throw new AuthenticationFailedException("Incorrect PIN.");
        }
        user.PinFailedCount = 0;
        user.PinLockoutEnd = null;
        return await CompleteLoginAsync(user, device, persistent: false, "PinLogin", ct);
    }

    private async Task RegisterFailureAsync(User user, bool isPin, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var maxFailed = await MaxFailedAttemptsAsync(ct);
        var lockout = await LockoutDurationAsync(ct);
        DateTime? lockedUntil = null;
        if (isPin)
        {
            user.PinFailedCount++;
            if (user.PinFailedCount >= maxFailed) { user.PinLockoutEnd = lockedUntil = now + lockout; user.PinFailedCount = 0; }
        }
        else
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= maxFailed) { user.LockoutEnd = lockedUntil = now + lockout; user.FailedLoginCount = 0; }
        }
        Audit.Write(db, current, clock, isPin ? "PinLoginFailed" : "LoginFailed", nameof(User), user.UserId,
            userIdOverride: user.UserId, outletId: user.OutletId);
        await db.SaveChangesAsync(ct);
        if (lockedUntil.HasValue)
            throw new LockedException($"Locked for {lockout.TotalMinutes:0} minutes after {maxFailed} failed attempts.", lockedUntil.Value);
    }

    private async Task<AuthResult> CompleteLoginAsync(User user, string? device, bool persistent, string action, CancellationToken ct)
    {
        var now = clock.UtcNow;
        user.LastLoginAt = now;
        var (access, accessExp) = tokens.CreateAccessToken(user);
        var refresh = tokens.CreateRandomToken();
        var refreshExp = now + (persistent ? tokens.RefreshTokenLifetime : SessionRefreshLifetime);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.UserId, TokenHash = tokens.HashToken(refresh), CreatedAt = now, ExpiresAt = refreshExp,
            Device = device is { Length: > 200 } ? device[..200] : device,
        });
        Audit.Write(db, current, clock, action, nameof(User), user.UserId, userIdOverride: user.UserId, outletId: user.OutletId);
        await db.SaveChangesAsync(ct);
        return new AuthResult(new LoginResponse(access, accessExp, user.MustChangePassword), refresh, refreshExp, persistent);
    }

    /// <summary>Rotates the refresh token. Reuse of a revoked token revokes every session of that user.</summary>
    public async Task<AuthResult> RefreshAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken)) throw new AuthenticationFailedException("Session expired. Sign in again.");
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        var now = clock.UtcNow;
        if (stored is null) throw new AuthenticationFailedException("Session expired. Sign in again.");
        if (stored.RevokedAt is not null)
        {
            // A token rotated moments ago is a race, not theft: two tabs refreshing at once with the shared cookie, or a
            // response lost to a page reload. Accept it while its successor is still live; anything else is reuse.
            var concurrent = stored.ReplacedByHash is not null && now - stored.RevokedAt.Value <= RotationGrace
                && await db.RefreshTokens.AnyAsync(t => t.TokenHash == stored.ReplacedByHash && t.RevokedAt == null, ct);
            if (!concurrent)
            {
                await RevokeAllAsync(stored.UserId, ct);
                throw new AuthenticationFailedException("Session expired. Sign in again.");
            }
        }
        if (stored.ExpiresAt <= now || stored.User is null || !stored.User.IsActive)
            throw new AuthenticationFailedException("Session expired. Sign in again.");

        var next = tokens.CreateRandomToken();
        var nextHash = tokens.HashToken(next);
        stored.RevokedAt ??= now; // keep the first rotation time so the grace window never stretches
        stored.ReplacedByHash ??= nextHash;
        var persistent = stored.ExpiresAt - stored.CreatedAt > SessionRefreshLifetime;
        var expires = now + (persistent ? tokens.RefreshTokenLifetime : SessionRefreshLifetime);
        db.RefreshTokens.Add(new RefreshToken { UserId = stored.UserId, TokenHash = nextHash, CreatedAt = now, ExpiresAt = expires, Device = stored.Device });
        await db.SaveChangesAsync(ct);
        var (access, accessExp) = tokens.CreateAccessToken(stored.User);
        return new AuthResult(new LoginResponse(access, accessExp, stored.User.MustChangePassword), next, expires, persistent);
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken)) return;
        var hash = tokens.HashToken(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is { RevokedAt: null })
        {
            stored.RevokedAt = clock.UtcNow;
            Audit.Write(db, current, clock, "Logout", nameof(User), stored.UserId, userIdOverride: stored.UserId);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task RevokeAllAsync(int userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    public async Task<MeDto> MeAsync(CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Staff).Include(u => u.Role)
            .FirstOrDefaultAsync(u => u.UserId == current.UserId, ct) ?? throw new NotFoundException("User", current.UserId);
        var perms = await permissions.ForRoleAsync(user.RoleId, ct);
        var outlets = perms.Contains(Perm.OutletSwitch)
            ? await db.Outlets.AsNoTracking().Where(o => o.IsActive).OrderBy(o => o.Name).Select(o => new OutletRef(o.OutletId, o.Name)).ToListAsync(ct)
            : await db.Outlets.AsNoTracking().Where(o => o.OutletId == user.OutletId).Select(o => new OutletRef(o.OutletId, o.Name)).ToListAsync(ct);
        var outletName = outlets.FirstOrDefault(o => o.OutletId == current.OutletId)?.Name ?? "";
        return new MeDto(user.UserId, user.Username, user.DisplayName, user.Role!.Name, current.OutletId, outletName,
            perms.OrderBy(p => p).ToList(), user.MustChangePassword, user.PinHash is not null, outlets,
            tenant.TenantCode, tenant.Features);
    }

    /// <summary>Checks a manager PIN and issues a 60-second, one-action override token (FR-AUTH-05).</summary>
    public async Task<OverrideTokenDto> VerifyPinAsync(VerifyPinRequest request, CancellationToken ct)
    {
        var approver = await db.Users.Include(u => u.Staff)
            .FirstOrDefaultAsync(u => u.UserId == request.ApproverUserId && u.IsActive, ct)
            ?? throw new AuthenticationFailedException("Approver not found.");
        var now = clock.UtcNow;
        if (approver.PinLockoutEnd > now) throw new LockedException("This manager's PIN is locked.", approver.PinLockoutEnd.Value);
        if (approver.PinHash is null || !passwords.Verify(approver, approver.PinHash, request.Pin))
        {
            if (approver.PinHash is not null) await RegisterFailureAsync(approver, isPin: true, ct);
            throw new AuthenticationFailedException("Incorrect PIN.");
        }
        if (!(await permissions.ForRoleAsync(approver.RoleId, ct)).Contains(request.Permission))
            throw new ForbiddenException($"{approver.DisplayName} cannot approve this action.");
        approver.PinFailedCount = 0;

        var token = tokens.CreateRandomToken();
        var expires = now + TimeSpan.FromSeconds(await settings.GetIntAsync(SystemSettingKeys.ApprovalSeconds, ct));
        db.OverrideTokens.Add(new OverrideToken
        {
            TokenHash = tokens.HashToken(token), ApproverUserId = approver.UserId, RequestedByUserId = current.UserId,
            PermissionCode = request.Permission, ExpiresAt = expires,
        });
        Audit.Write(db, current, clock, "PinOverride", nameof(User), approver.UserId, newValues: new { request.Permission, ApproverUserId = approver.UserId });
        await db.SaveChangesAsync(ct);
        return new OverrideTokenDto(token, expires, approver.DisplayName);
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await db.Users.FirstAsync(u => u.UserId == current.UserId, ct);
        if (!passwords.Verify(user, user.PasswordHash, request.CurrentPassword))
            throw new DomainException("The current password is incorrect.");
        user.PasswordHash = passwords.Hash(user, request.NewPassword);
        user.MustChangePassword = false;
        Audit.Write(db, current, clock, "ChangePassword", nameof(User), user.UserId);
        await db.SaveChangesAsync(ct);
    }

    public async Task ChangePinAsync(ChangePinRequest request, CancellationToken ct)
    {
        var user = await db.Users.FirstAsync(u => u.UserId == current.UserId, ct);
        if (!passwords.Verify(user, user.PasswordHash, request.CurrentPassword))
            throw new DomainException("The current password is incorrect.");
        user.PinHash = passwords.Hash(user, request.NewPin);
        user.PinFailedCount = 0;
        user.PinLockoutEnd = null;
        Audit.Write(db, current, clock, "ChangePin", nameof(User), user.UserId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Users who can quick-switch on a shared tablet (have a PIN) at an outlet.</summary>
    public async Task<IReadOnlyList<PinUserDto>> PinUsersAsync(int outletId, CancellationToken ct) =>
        await db.Users.AsNoTracking()
            .Where(u => u.OutletId == outletId && u.IsActive && u.PinHash != null)
            .OrderBy(u => u.Username)
            .Select(u => new PinUserDto(u.UserId, u.Staff != null ? u.Staff.FullName : u.Username, u.Role!.Name))
            .ToListAsync(ct);

    /// <summary>Managers at the current outlet who hold <paramref name="permission"/> and have a PIN.</summary>
    public async Task<IReadOnlyList<PinUserDto>> ApproversAsync(string permission, CancellationToken ct) =>
        await db.Users.AsNoTracking()
            .Where(u => u.OutletId == current.OutletId && u.IsActive && u.PinHash != null
                        && u.Role!.RolePermissions.Any(rp => rp.Permission!.Code == permission))
            .OrderBy(u => u.Username)
            .Select(u => new PinUserDto(u.UserId, u.Staff != null ? u.Staff.FullName : u.Username, u.Role!.Name))
            .ToListAsync(ct);
}
