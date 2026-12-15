using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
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
