using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

[Route(Base + "outlets")]
[HasPermission(Perm.OutletSwitch)]
public sealed class OutletsController(OutletService outlets) : ApiController
{
    [HttpPost, HasPermission(Perm.SettingsManage)]
    public Task<OutletSettingsDto> Create(CreateOutletRequest r, CancellationToken ct) => outlets.CreateOutletAsync(r, ct);
}
