using System.Linq.Expressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Common.Crud;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Access;

public sealed record NavMenuDto(int NavMenuId, int? ParentId, string Key, string Title, string? Route, string? Icon, int SortOrder, bool IsActive,
    IReadOnlyList<string> ViewPermissions, IReadOnlyList<string> AddPermissions, IReadOnlyList<string> EditPermissions,
    IReadOnlyList<string> DeletePermissions);

/// <summary>A screen of the navigation menu. Each *Permissions list holds the codes a role needs for that action; empty = not applicable.</summary>
public sealed record SaveNavMenuRequest(int? ParentId, string Key, string Title, string? Route, string? Icon, int SortOrder, bool IsActive,
    IReadOnlyList<string>? ViewPermissions, IReadOnlyList<string>? AddPermissions, IReadOnlyList<string>? EditPermissions,
    IReadOnlyList<string>? DeletePermissions);

public sealed class SaveNavMenuRequestValidator : AbstractValidator<SaveNavMenuRequest>
{
    public SaveNavMenuRequestValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(50).Matches("^[a-z0-9-]+(\\.[a-z0-9-]+)*$")
            .WithMessage("Key may contain lowercase letters, digits, '-' and '.'.");
        RuleFor(x => x.Title).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Route).MaximumLength(200);
        RuleFor(x => x.Icon).MaximumLength(50);
        foreach (var list in new Func<SaveNavMenuRequest, IReadOnlyList<string>?>[] { x => x.ViewPermissions, x => x.AddPermissions, x => x.EditPermissions, x => x.DeletePermissions })
            RuleForEach(x => list(x)).Must(code => Perm.Descriptions.ContainsKey(code)).WithMessage("Unknown permission '{PropertyValue}'.")
                .OverridePropertyName("permissions");
    }
}

/// <summary>The navigation menu tree (screens), managed at runtime with role.manage.</summary>
public sealed class NavMenuService(IRbsDbContext db, ICurrentUser current) : CrudService<NavMenu, NavMenuDto, SaveNavMenuRequest>(db, current)
{
    protected override string EntityName => "Menu";

    protected override Expression<Func<NavMenu, int>> Key => m => m.NavMenuId;

    protected override Expression<Func<NavMenu, NavMenuDto>> Projection => m => new NavMenuDto(m.NavMenuId, m.ParentId, m.Key, m.Title, m.Route,
        m.Icon, m.SortOrder, m.IsActive, m.ViewPermissions, m.AddPermissions, m.EditPermissions, m.DeletePermissions);

    protected override IQueryable<NavMenu> Sort(IQueryable<NavMenu> query) => query.OrderBy(m => m.SortOrder).ThenBy(m => m.Title);

    protected override IQueryable<NavMenu> Search(IQueryable<NavMenu> query, string search) =>
        query.Where(m => m.Title.Contains(search) || m.Key.Contains(search));

    protected override async Task ApplyAsync(NavMenu m, SaveNavMenuRequest r, bool isNew, CancellationToken ct)
    {
        var key = r.Key.Trim();
        if (await Db.NavMenus.AnyAsync(x => x.Key == key && x.NavMenuId != m.NavMenuId, ct)) throw new ConflictException($"Menu key '{key}' already exists.");
        if (r.ParentId.HasValue) await EnsureValidParentAsync(m.NavMenuId, r.ParentId.Value, ct);
        m.ParentId = r.ParentId;
        m.Key = key;
        m.Title = r.Title.Trim();
        m.Route = string.IsNullOrWhiteSpace(r.Route) ? null : r.Route.Trim();
        m.Icon = string.IsNullOrWhiteSpace(r.Icon) ? null : r.Icon.Trim();
        m.SortOrder = r.SortOrder;
        m.IsActive = r.IsActive;
        m.ViewPermissions = Clean(r.ViewPermissions);
        m.AddPermissions = Clean(r.AddPermissions);
        m.EditPermissions = Clean(r.EditPermissions);
        m.DeletePermissions = Clean(r.DeletePermissions);
    }

    protected override async Task BeforeDeleteAsync(NavMenu m, CancellationToken ct)
    {
        var children = await Db.NavMenus.CountAsync(x => x.ParentId == m.NavMenuId, ct);
        if (children > 0) throw new ConflictException($"'{m.Title}' has {children} sub-menu(s). Move or delete them first.");
    }

    /// <summary>The parent must exist and must not be the menu itself or one of its descendants (no loops in the tree).</summary>
    private async Task EnsureValidParentAsync(int menuId, int parentId, CancellationToken ct)
    {
        var parents = await Db.NavMenus.AsNoTracking().ToDictionaryAsync(x => x.NavMenuId, x => x.ParentId, ct);
        if (!parents.ContainsKey(parentId)) throw new DomainException("Parent menu not found.");
        for (int? at = parentId; at.HasValue; at = parents.GetValueOrDefault(at.Value))
            if (at == menuId) throw new DomainException("A menu cannot be placed under itself or its own sub-menu.");
    }

    private static List<string> Clean(IReadOnlyList<string>? codes) => (codes ?? []).Select(c => c.Trim()).Distinct().Order().ToList();
}
