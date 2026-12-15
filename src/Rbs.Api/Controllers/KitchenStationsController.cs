using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

/// <summary>Kitchen stations: every signed-in user can read them (order screens show them).</summary>
[Route(Base + "kitchen-stations")]
public sealed class KitchenStationsController(KitchenStationService stations) : CrudController<KitchenStationDto, SaveKitchenStationRequest>(stations)
{
    protected override string? ViewPermission => null;
    protected override string ManagePermission => Perm.SettingsManage;
}
