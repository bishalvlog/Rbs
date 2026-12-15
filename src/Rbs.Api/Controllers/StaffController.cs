using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Users;

namespace Rbs.Api.Controllers;

[Route(Base + "staff")]
[HasPermission(Perm.StaffManage)]
public sealed class StaffController(UserService users) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<StaffDto>> List(CancellationToken ct) => users.StaffAsync(ct);
    [HttpPost] public Task<StaffDto> Create(SaveStaffRequest r, CancellationToken ct) => users.SaveStaffAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<StaffDto> Update(int id, SaveStaffRequest r, CancellationToken ct) => users.SaveStaffAsync(id, r, ct);
}
