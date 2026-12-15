using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Users;

namespace Rbs.Api.Controllers;

/// <summary>
/// Dynamic roles. Reading is open to user managers (to pick a role for a login); changing needs role.manage. The Admin role
/// always has every permission; non-admins can only grant permissions they hold themselves.
/// </summary>
[Route(Base + "roles")]
public sealed class RolesController(UserService users) : ApiController
{
    // per action, not on the class: stacked [HasPermission] attributes must all pass
    private const string ViewRoles = Perm.UserManage + "|" + Perm.RoleManage;

    [HttpGet, HasPermission(ViewRoles)] public Task<IReadOnlyList<RoleDto>> List(CancellationToken ct) => users.RolesAsync(ct);
    [HttpGet("{id:int}"), HasPermission(ViewRoles)] public Task<RoleDto> Get(int id, CancellationToken ct) => users.RoleAsync(id, ct);
    [HttpGet("/" + Base + "permissions"), HasPermission(ViewRoles)] public Task<IReadOnlyList<PermissionDto>> Permissions(CancellationToken ct) => users.PermissionsAsync(ct);
    [HttpPost, HasPermission(Perm.RoleManage)] public Task<RoleDto> Create(SaveRoleRequest r, CancellationToken ct) => users.SaveRoleAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.RoleManage)] public Task<RoleDto> Update(int id, SaveRoleRequest r, CancellationToken ct) => users.SaveRoleAsync(id, r, ct);
    [HttpDelete("{id:int}"), HasPermission(Perm.RoleManage)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct) { await users.DeleteRoleAsync(id, ct); return NoContent(); }
}
