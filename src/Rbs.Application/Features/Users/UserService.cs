using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Auth;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Users;

/// <summary>Users, roles, permissions and staff (FR-AUTH-02, 03, 06; FR-STF-01).</summary>
public sealed class UserService(
    IRbsDbContext db, ICurrentUser current, IClock clock, IPasswordService passwords,
    PermissionService permissions, AuthService auth)
{
    private IQueryable<UserDto> ProjectUsers(IQueryable<User> q) => q.Select(u => new UserDto(
        u.UserId, u.Username, u.Email, u.RoleId, u.Role!.Name, u.StaffId,
        u.Staff != null ? u.Staff.FullName : u.Username, u.IsActive, u.PinHash != null, u.LastLoginAt, u.LockoutEnd, u.OutletId));

    public async Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct) =>
        await ProjectUsers(db.Users.AsNoTracking().Where(u => u.OutletId == current.OutletId).OrderBy(u => u.Username)).ToListAsync(ct);

    public async Task<UserDto> GetAsync(int id, CancellationToken ct) =>
        await ProjectUsers(db.Users.AsNoTracking().Where(u => u.UserId == id && u.OutletId == current.OutletId)).FirstOrDefaultAsync(ct)
        ?? throw new NotFoundException("User", id);

    public async Task<UserDto> CreateAsync(CreateUserRequest r, CancellationToken ct)
    {
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Username == r.Username, ct))
            throw new ConflictException($"Username '{r.Username}' is already taken.");
        await EnsureRoleAndStaffAsync(r.RoleId, r.StaffId, null, ct);
        var user = new User
        {
            OutletId = current.OutletId, Username = r.Username.Trim(), Email = r.Email, RoleId = r.RoleId, StaffId = r.StaffId,
            IsActive = true, MustChangePassword = true,
        };
        user.PasswordHash = passwords.Hash(user, r.Password);
        if (!string.IsNullOrEmpty(r.Pin)) user.PinHash = passwords.Hash(user, r.Pin);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return await GetAsync(user.UserId, ct);
    }

    public async Task<UserDto> UpdateAsync(int id, UpdateUserRequest r, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        await EnsureRoleAndStaffAsync(r.RoleId, r.StaffId, id, ct);
        if (id == current.UserId && !r.IsActive) throw new DomainException("You cannot deactivate your own account.");
        var losesAdmin = user.IsActive && await IsSuperAdminRoleAsync(user.RoleId, ct)
                         && (!r.IsActive || !await IsSuperAdminRoleAsync(r.RoleId, ct));
        if (losesAdmin && !await db.Users.AnyAsync(u => u.UserId != id && u.IsActive && u.Role!.IsSuperAdmin, ct))
            throw new DomainException("This is the last active admin. Give another user the Admin role first.");
        var wasActive = user.IsActive;
        user.Email = r.Email;
        user.RoleId = r.RoleId;
        user.StaffId = r.StaffId;
        user.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        if (wasActive && !r.IsActive) await auth.RevokeAllAsync(id, ct); // deactivation ends access (gap I3)
        return await GetAsync(id, ct);
    }

    public async Task ResetPasswordAsync(int id, ResetPasswordRequest r, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        user.PasswordHash = passwords.Hash(user, r.TemporaryPassword);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockoutEnd = null;
        Audit.Write(db, current, clock, "ResetPassword", nameof(User), id);
        await db.SaveChangesAsync(ct);
        await auth.RevokeAllAsync(id, ct);
    }

    public async Task SetPinAsync(int id, SetPinRequest r, CancellationToken ct)
    {
        var user = await FindAsync(id, ct);
        user.PinHash = passwords.Hash(user, r.Pin);
        user.PinFailedCount = 0;
        user.PinLockoutEnd = null;
        Audit.Write(db, current, clock, "SetPin", nameof(User), id);
        await db.SaveChangesAsync(ct);
    }

    public async Task SignOutEverywhereAsync(int id, CancellationToken ct)
    {
        await FindAsync(id, ct);
        await auth.RevokeAllAsync(id, ct);
        Audit.Write(db, current, clock, "RevokeSessions", nameof(User), id);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A user of this outlet the caller may manage: only admins may touch an admin's login (password, PIN, role).</summary>
    private async Task<User> FindAsync(int id, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.UserId == id && u.OutletId == current.OutletId, ct) ?? throw new NotFoundException("User", id);
        if (user.UserId != current.UserId && await IsSuperAdminRoleAsync(user.RoleId, ct) && !await permissions.IsSuperAdminAsync(ct))
            throw new ForbiddenException("Only an admin can change an admin's login.");
        return user;
    }

    private Task<bool> IsSuperAdminRoleAsync(int roleId, CancellationToken ct) => db.Roles.AnyAsync(r => r.RoleId == roleId && r.IsSuperAdmin, ct);

    private async Task EnsureRoleAndStaffAsync(int roleId, int? staffId, int? userId, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
                       .FirstOrDefaultAsync(r => r.RoleId == roleId, ct) ?? throw new DomainException("Role not found.");
        // giving someone a role is granting its permissions
        if (role.IsSuperAdmin && !await permissions.IsSuperAdminAsync(ct)) throw new ForbiddenException("Only an admin can give the Admin role.");
        await DemandCanGrantAsync(role.RolePermissions.Select(rp => rp.Permission!.Code), ct);
        if (staffId is null) return;
        if (!await db.Staff.AnyAsync(s => s.StaffId == staffId && s.OutletId == current.OutletId, ct))
            throw new DomainException("Staff member not found.");
        if (await db.Users.AnyAsync(u => u.StaffId == staffId && u.UserId != userId, ct))
            throw new ConflictException("This staff member already has a login.");
    }

    // ---- Roles and permissions ----
    // Roles are data: they can be created, edited and deleted at runtime. The Admin role (IsSuperAdmin) always holds every
    // permission and is fixed. Nobody except an admin can hand out a permission they do not hold themselves.

    public async Task<IReadOnlyList<RoleDto>> RolesAsync(CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSuperAdmin).ThenBy(r => r.Name)
            .Select(r => new
            {
                r.RoleId, r.Name, r.Description, r.IsSuperAdmin,
                Permissions = r.RolePermissions.Select(rp => rp.Permission!.Code).ToList(),
                Users = db.Users.Count(u => u.RoleId == r.RoleId),
            })
            .ToListAsync(ct);
        return roles.Select(r => new RoleDto(r.RoleId, r.Name, r.Description,
            (r.IsSuperAdmin ? Perm.All : r.Permissions).Order().ToList(), r.Users, r.IsSuperAdmin,
            r.IsSuperAdmin || r.Permissions.Contains(Perm.OutletSwitch))).ToList();
    }

    public async Task<RoleDto> RoleAsync(int id, CancellationToken ct) =>
        (await RolesAsync(ct)).FirstOrDefault(r => r.RoleId == id) ?? throw new NotFoundException("Role", id);

    public async Task<IReadOnlyList<PermissionDto>> PermissionsAsync(CancellationToken ct) =>
        (await db.Permissions.AsNoTracking().OrderBy(p => p.Code).Select(p => new { p.Code, p.Description }).ToListAsync(ct))
        .Select(p => new PermissionDto(p.Code, p.Description, p.Code.Split('.')[0])) // grouped in memory: a tiny, fixed list
        .ToList();

    public async Task<RoleDto> SaveRoleAsync(int? id, SaveRoleRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (await db.Roles.AnyAsync(x => x.Name == name && x.RoleId != id, ct)) throw new ConflictException($"Role '{name}' already exists.");
        var requested = r.Permissions.Distinct().ToList();
        if (r.AllOutlets == true && !requested.Contains(Perm.OutletSwitch)) requested.Add(Perm.OutletSwitch);
        if (r.AllOutlets == false) requested.Remove(Perm.OutletSwitch);
        Role role;
        if (id is null)
        {
            role = new Role();
            db.Roles.Add(role);
        }
        else
        {
            role = await db.Roles.Include(x => x.RolePermissions).ThenInclude(rp => rp.Permission)
                       .FirstOrDefaultAsync(x => x.RoleId == id, ct) ?? throw new NotFoundException("Role", id);
            if (role.IsSuperAdmin) throw new DomainException("The Admin role always has every permission and cannot be changed.");
            await DemandCanGrantAsync(role.RolePermissions.Select(rp => rp.Permission!.Code), ct); // no editing a stronger role
        }
        await DemandCanGrantAsync(requested, ct);
        role.Name = name;
        role.Description = r.Description;
        var wanted = await db.Permissions.Where(p => requested.Contains(p.Code)).ToListAsync(ct);
        var old = role.RolePermissions.Select(rp => rp.PermissionId).ToHashSet();
        role.RolePermissions.RemoveAll(rp => wanted.All(w => w.PermissionId != rp.PermissionId));
        foreach (var p in wanted.Where(p => !old.Contains(p.PermissionId)))
            role.RolePermissions.Add(new RolePermission { PermissionId = p.PermissionId });
        Audit.Write(db, current, clock, "UpdatePermissions", nameof(Role), id ?? 0, newValues: requested);
        await db.SaveChangesAsync(ct);
        permissions.Invalidate(role.RoleId);
        return await RoleAsync(role.RoleId, ct);
    }

    /// <summary>Soft-deletes a role nobody uses any more; the Admin role cannot be deleted.</summary>
    public async Task DeleteRoleAsync(int id, CancellationToken ct)
    {
        var role = await db.Roles.Include(x => x.RolePermissions).ThenInclude(rp => rp.Permission)
                       .FirstOrDefaultAsync(x => x.RoleId == id, ct) ?? throw new NotFoundException("Role", id);
        if (role.IsSuperAdmin) throw new DomainException("The Admin role cannot be deleted.");
        await DemandCanGrantAsync(role.RolePermissions.Select(rp => rp.Permission!.Code), ct);
        var users = await db.Users.CountAsync(u => u.RoleId == id, ct);
        if (users > 0) throw new ConflictException($"{users} user(s) still have the role '{role.Name}'. Move them to another role first.");
        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        permissions.Invalidate(id);
    }

    /// <summary>Admins may grant anything; everyone else only permissions they hold themselves (no privilege escalation).</summary>
    private async Task DemandCanGrantAsync(IEnumerable<string> codes, CancellationToken ct)
    {
        if (await permissions.IsSuperAdminAsync(ct)) return;
        var mine = await permissions.ForUserAsync(current.UserId, ct);
        var beyond = codes.Where(c => !mine.Contains(c)).Order().ToList();
        if (beyond.Count > 0)
            throw new ForbiddenException($"You cannot grant permissions you do not have: {string.Join(", ", beyond)}.");
    }

    // ---- Staff (FR-STF-01) ----

    public async Task<IReadOnlyList<StaffDto>> StaffAsync(CancellationToken ct) =>
        await db.Staff.AsNoTracking().Where(s => s.OutletId == current.OutletId).OrderBy(s => s.FullName)
            .Select(s => new StaffDto(s.StaffId, s.FullName, s.Designation, s.Phone, s.JoinDate, s.IsActive,
                s.User != null ? s.User.UserId : null, s.User != null ? s.User.Username : null))
            .ToListAsync(ct);

    public async Task<StaffDto> SaveStaffAsync(int? id, SaveStaffRequest r, CancellationToken ct)
    {
        Staff staff;
        if (id is null)
        {
            staff = new Staff { OutletId = current.OutletId };
            db.Staff.Add(staff);
        }
        else
        {
            staff = await db.Staff.FirstOrDefaultAsync(s => s.StaffId == id && s.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Staff", id);
        }
        staff.FullName = r.FullName.Trim();
        staff.Designation = r.Designation;
        staff.Phone = r.Phone;
        staff.JoinDate = r.JoinDate;
        staff.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        return (await StaffAsync(ct)).First(s => s.StaffId == staff.StaffId);
    }
}
