using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Users;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Access;

/// <param name="Applies">The screen has this action (some permission codes are mapped to it).</param>
public sealed record MenuActionAccess(bool Applies, bool Granted);

public sealed record RoleMenuAccessRow(int NavMenuId, int? ParentId, string Key, string Title, int SortOrder,
    MenuActionAccess View, MenuActionAccess Add, MenuActionAccess Edit, MenuActionAccess Delete);

/// <param name="OtherPermissions">Codes the role holds that are on no screen (approvals, outlet switching): edited on the role itself.</param>
public sealed record RoleMenuAccessDto(int RoleId, string RoleName, bool IsSuperAdmin, IReadOnlyList<RoleMenuAccessRow> Menus,
    IReadOnlyList<string> OtherPermissions);

/// <summary>null leaves an action as it is.</summary>
public sealed record MenuAccessChange(int NavMenuId, bool? View, bool? Add, bool? Edit, bool? Delete);
public sealed record SaveRoleMenuAccessRequest(IReadOnlyList<MenuAccessChange> Menus);

/// <summary>A sidebar entry for the signed-in user, with the actions their role allows on that screen.</summary>
public sealed record UserMenuDto(int NavMenuId, string Key, string Title, string? Route, string? Icon,
    bool CanAdd, bool CanEdit, bool CanDelete, IReadOnlyList<UserMenuDto> Children);

/// <summary>
/// View / Add / Edit / Delete per screen and role. Nothing is stored here: a role has an action when it holds every
/// permission code mapped to it, and changing the grid adds or removes those codes on the role (through UserService, so
/// the Admin lock and the no-escalation rule still apply). The API's permission checks therefore always match the grid.
/// </summary>
public sealed class MenuAccessService(IRbsDbContext db, ICurrentUser current, PermissionService permissions, UserService users)
{
    public async Task<RoleMenuAccessDto> RoleAccessAsync(int roleId, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.RoleId == roleId, ct) ?? throw new NotFoundException("Role", roleId);
        var held = await permissions.ForRoleAsync(roleId, ct);
        var menus = await MenusAsync(ct);
        var onScreens = menus.SelectMany(AllCodes).ToHashSet();
        return new RoleMenuAccessDto(role.RoleId, role.Name, role.IsSuperAdmin,
            menus.Select(m => new RoleMenuAccessRow(m.NavMenuId, m.ParentId, m.Key, m.Title, m.SortOrder,
                Cell(m.ViewPermissions, held), Cell(m.AddPermissions, held), Cell(m.EditPermissions, held), Cell(m.DeletePermissions, held))).ToList(),
            held.Where(c => !onScreens.Contains(c)).Order().ToList());
    }

    public async Task<RoleMenuAccessDto> SaveRoleAccessAsync(int roleId, SaveRoleMenuAccessRequest r, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(x => x.RoleId == roleId, ct) ?? throw new NotFoundException("Role", roleId);
        if (role.IsSuperAdmin) throw new DomainException("The Admin role always has every permission and cannot be changed.");
        var menus = (await MenusAsync(ct)).ToDictionary(m => m.NavMenuId);
        var grant = new HashSet<string>();
        var revoke = new HashSet<string>();
        foreach (var change in r.Menus)
        {
            var menu = menus.GetValueOrDefault(change.NavMenuId) ?? throw new DomainException($"Menu {change.NavMenuId} not found.");
            Collect(menu, "view", menu.ViewPermissions, change.View, grant, revoke);
            Collect(menu, "add", menu.AddPermissions, change.Add, grant, revoke);
            Collect(menu, "edit", menu.EditPermissions, change.Edit, grant, revoke);
            Collect(menu, "delete", menu.DeletePermissions, change.Delete, grant, revoke);
        }
        // a code shared by a granted and a revoked cell stays: granting wins
        var codes = (await permissions.ForRoleAsync(roleId, ct)).Union(grant).Except(revoke.Except(grant)).ToList();
        await users.SaveRoleAsync(roleId, new SaveRoleRequest(role.Name, role.Description, codes), ct);
        return await RoleAccessAsync(roleId, ct);
    }

    /// <summary>The signed-in user's sidebar: active screens they may view, with their allowed actions.</summary>
    public async Task<IReadOnlyList<UserMenuDto>> MyMenuAsync(CancellationToken ct)
    {
        var held = await permissions.ForUserAsync(current.UserId, ct);
        var active = (await MenusAsync(ct)).Where(m => m.IsActive).ToList();
        var byParent = active.ToLookup(m => m.ParentId);

        List<UserMenuDto> Build(int? parentId) => byParent[parentId]
            .Select(m =>
            {
                var children = Build(m.NavMenuId);
                var visible = m.ViewPermissions.Count > 0 ? Has(m.ViewPermissions, held) : children.Count > 0;
                return visible
                    ? new UserMenuDto(m.NavMenuId, m.Key, m.Title, m.Route, m.Icon,
                        Has(m.AddPermissions, held), Has(m.EditPermissions, held), Has(m.DeletePermissions, held), children)
                    : null;
            })
            .OfType<UserMenuDto>().ToList();

        return Build(null);
    }

    private async Task<List<NavMenu>> MenusAsync(CancellationToken ct) =>
        await db.NavMenus.AsNoTracking().OrderBy(m => m.SortOrder).ThenBy(m => m.Title).ToListAsync(ct);

    private static IEnumerable<string> AllCodes(NavMenu m) => m.ViewPermissions.Concat(m.AddPermissions).Concat(m.EditPermissions).Concat(m.DeletePermissions);

    private static bool Has(IReadOnlyCollection<string> codes, IReadOnlySet<string> held) => codes.Count > 0 && codes.All(held.Contains);

    private static MenuActionAccess Cell(IReadOnlyCollection<string> codes, IReadOnlySet<string> held) => new(codes.Count > 0, Has(codes, held));

    private static void Collect(NavMenu menu, string action, List<string> codes, bool? wanted, HashSet<string> grant, HashSet<string> revoke)
    {
        if (wanted is null) return;
        if (codes.Count == 0)
        {
            if (wanted.Value) throw new DomainException($"'{menu.Title}' has no {action} action.");
            return;
        }
        (wanted.Value ? grant : revoke).UnionWith(codes);
    }
}
