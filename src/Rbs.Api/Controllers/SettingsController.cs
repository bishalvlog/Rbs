using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

[Route(Base + "settings")]
public sealed class SettingsController(OutletService outlets) : ApiController
{
    /// <summary>Outlet settings; every signed-in user can read them (rates drive the bill preview).</summary>
    [HttpGet("outlet")] public Task<OutletSettingsDto> Get(CancellationToken ct) => outlets.CurrentAsync(ct);

    [HttpPut("outlet"), HasPermission(Perm.SettingsManage)]
    public Task<OutletSettingsDto> Save(SaveOutletSettingsRequest r, CancellationToken ct) => outlets.SaveSettingsAsync(r, ct);
}
