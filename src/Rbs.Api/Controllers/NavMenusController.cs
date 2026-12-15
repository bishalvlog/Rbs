using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Common;
using Rbs.Application.Features.Access;

namespace Rbs.Api.Controllers;

/// <summary>The navigation menu tree (screens and the permission codes behind each action), managed with role.manage.</summary>
[Route(Base + "nav-menus")]
public sealed class NavMenusController(NavMenuService menus) : CrudController<NavMenuDto, SaveNavMenuRequest>(menus)
{
    protected override string? ViewPermission => Perm.RoleManage;
    protected override string ManagePermission => Perm.RoleManage;
}
