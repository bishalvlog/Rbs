using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.AuditLogs;
using Rbs.Application.Features.Outlets;
using Rbs.Application.Features.Users;

namespace Rbs.Api.Controllers;

[Route(Base + "users")]
[HasPermission(Perm.UserManage)]
public sealed class UsersController(UserService users) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<UserDto>> List(CancellationToken ct) => users.ListAsync(ct);
    [HttpGet("{id:int}")] public Task<UserDto> Get(int id, CancellationToken ct) => users.GetAsync(id, ct);
    [HttpPost] public Task<UserDto> Create(CreateUserRequest r, CancellationToken ct) => users.CreateAsync(r, ct);
    [HttpPut("{id:int}")] public Task<UserDto> Update(int id, UpdateUserRequest r, CancellationToken ct) => users.UpdateAsync(id, r, ct);

    /// <summary>Admin forces a password reset (FR-AUTH-06); the user must change it at next sign-in.</summary>
    [HttpPost("{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, ResetPasswordRequest r, CancellationToken ct) { await users.ResetPasswordAsync(id, r, ct); return NoContent(); }

    [HttpPost("{id:int}/pin")]
    public async Task<IActionResult> SetPin(int id, SetPinRequest r, CancellationToken ct) { await users.SetPinAsync(id, r, ct); return NoContent(); }

    /// <summary>Revokes every refresh token of the user (gap I3).</summary>
    [HttpPost("{id:int}/sign-out-everywhere")]
    public async Task<IActionResult> SignOutEverywhere(int id, CancellationToken ct) { await users.SignOutEverywhereAsync(id, ct); return NoContent(); }
}

[Route(Base + "roles")]
[HasPermission(Perm.UserManage)]
public sealed class RolesController(UserService users) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<RoleDto>> List(CancellationToken ct) => users.RolesAsync(ct);
    [HttpGet("/" + Base + "permissions")] public Task<IReadOnlyList<PermissionDto>> Permissions(CancellationToken ct) => users.PermissionsAsync(ct);
    [HttpPost] public Task<RoleDto> Create(SaveRoleRequest r, CancellationToken ct) => users.SaveRoleAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<RoleDto> Update(int id, SaveRoleRequest r, CancellationToken ct) => users.SaveRoleAsync(id, r, ct);
}

[Route(Base + "staff")]
[HasPermission(Perm.StaffManage)]
public sealed class StaffController(UserService users) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<StaffDto>> List(CancellationToken ct) => users.StaffAsync(ct);
    [HttpPost] public Task<StaffDto> Create(SaveStaffRequest r, CancellationToken ct) => users.SaveStaffAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<StaffDto> Update(int id, SaveStaffRequest r, CancellationToken ct) => users.SaveStaffAsync(id, r, ct);
}

[Route(Base + "settings")]
public sealed class SettingsController(OutletService outlets) : ApiController
{
    /// <summary>Outlet settings; every signed-in user can read them (rates drive the bill preview).</summary>
    [HttpGet("outlet")] public Task<OutletSettingsDto> Get(CancellationToken ct) => outlets.CurrentAsync(ct);

    [HttpPut("outlet"), HasPermission(Perm.SettingsManage)]
    public Task<OutletSettingsDto> Save(SaveOutletSettingsRequest r, CancellationToken ct) => outlets.SaveSettingsAsync(r, ct);
}

[Route(Base + "outlets")]
[HasPermission(Perm.OutletSwitch)]
public sealed class OutletsController(OutletService outlets) : ApiController
{
    [HttpPost, HasPermission(Perm.SettingsManage)]
    public Task<OutletSettingsDto> Create(CreateOutletRequest r, CancellationToken ct) => outlets.CreateOutletAsync(r, ct);
}

[Route(Base + "kitchen-stations")]
public sealed class KitchenStationsController(OutletService outlets) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<KitchenStationDto>> List(CancellationToken ct) => outlets.StationsAsync(ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<KitchenStationDto> Create(SaveKitchenStationRequest r, CancellationToken ct) => outlets.SaveStationAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<KitchenStationDto> Update(int id, SaveKitchenStationRequest r, CancellationToken ct) => outlets.SaveStationAsync(id, r, ct);
}

[Route(Base + "printers")]
[HasPermission(Perm.SettingsManage)]
public sealed class PrintersController(OutletService outlets) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<PrinterDto>> List(CancellationToken ct) => outlets.PrintersAsync(ct);
    [HttpPost] public Task<PrinterDto> Create(SavePrinterRequest r, CancellationToken ct) => outlets.SavePrinterAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<PrinterDto> Update(int id, SavePrinterRequest r, CancellationToken ct) => outlets.SavePrinterAsync(id, r, ct);
    [HttpDelete("{id:int}")] public async Task<IActionResult> Delete(int id, CancellationToken ct) { await outlets.DeletePrinterAsync(id, ct); return NoContent(); }
}

[Route(Base + "taxes")]
public sealed class TaxesController(OutletService outlets) : ApiController
{
    [HttpGet, HasPermission(Perm.MenuView)] public Task<IReadOnlyList<TaxDto>> List(CancellationToken ct) => outlets.TaxesAsync(ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<TaxDto> Create(SaveTaxRequest r, CancellationToken ct) => outlets.SaveTaxAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<TaxDto> Update(int id, SaveTaxRequest r, CancellationToken ct) => outlets.SaveTaxAsync(id, r, ct);
}

[Route(Base + "discounts")]
public sealed class DiscountsController(OutletService outlets) : ApiController
{
    /// <summary>Discount schemes; activeOnly=true lists those a cashier can apply now.</summary>
    [HttpGet, HasPermission(Perm.DiscountApply)]
    public Task<IReadOnlyList<DiscountDto>> List([FromQuery] bool activeOnly, CancellationToken ct) => outlets.DiscountsAsync(activeOnly, ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<DiscountDto> Create(SaveDiscountRequest r, CancellationToken ct) => outlets.SaveDiscountAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<DiscountDto> Update(int id, SaveDiscountRequest r, CancellationToken ct) => outlets.SaveDiscountAsync(id, r, ct);
}

[Route(Base + "audit-logs")]
[HasPermission(Perm.AuditView)]
public sealed class AuditLogsController(AuditLogService audit) : ApiController
{
    [HttpGet]
    public Task<PagedResult<AuditLogDto>> Search([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] int? user, [FromQuery] string? action,
        [FromQuery] string? entity, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        audit.SearchAsync(from, to, user, action, entity, new PageQuery(page, pageSize), ct);

    [HttpGet("actions")] public Task<IReadOnlyList<string>> Actions(CancellationToken ct) => audit.ActionsAsync(ct);
    [HttpGet("entities")] public Task<IReadOnlyList<string>> Entities(CancellationToken ct) => audit.EntitiesAsync(ct);
}
