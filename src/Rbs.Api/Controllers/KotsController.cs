using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Kitchen;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "kots")]
public sealed class KotsController(KitchenService kitchen) : ApiController
{
    /// <summary>Kitchen board on load and after reconnect.</summary>
    [HttpGet, HasPermission(Perm.KotUpdate)]
    public Task<IReadOnlyList<KotDto>> Board([FromQuery] string? station, [FromQuery] string? status, CancellationToken ct) =>
        kitchen.BoardAsync(station, status?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Enum.Parse<KotStatus>).ToArray(), ct);

    // Waiters (table.view) and the kitchen display (kot.update) both open and print single KOTs.
    [HttpGet("{id:int}"), HasPermission(Perm.KotUpdate + "|" + Perm.TableView)] public Task<KotDto> Get(int id, CancellationToken ct) => kitchen.GetAsync(id, ct);
    [HttpGet("/" + Base + "kitchen-stations/active"), HasPermission(Perm.KotUpdate)] public Task<IReadOnlyList<Application.Features.Outlets.KitchenStationDto>> Stations(CancellationToken ct) => kitchen.StationsAsync(ct);
    [HttpPatch("{id:int}/status"), HasPermission(Perm.KotUpdate)] public Task<KotDto> UpdateStatus(int id, UpdateKotStatusRequest r, CancellationToken ct) => kitchen.UpdateStatusAsync(id, r, ct);

    /// <summary>Records that a KOT was printed from the browser (single-PC setup).</summary>
    [HttpPost("{id:int}/printed"), HasPermission(Perm.KotUpdate + "|" + Perm.TableView)] public async Task<IActionResult> Printed(int id, CancellationToken ct) { await kitchen.MarkPrintedAsync(id, ct); return NoContent(); }
}
