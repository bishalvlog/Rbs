using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Tables;

namespace Rbs.Api.Controllers;

[Route(Base + "reservations")]
[RequiresFeature(TenantFeatures.Reservations)]
[HasPermission(Perm.ReservationManage)]
public sealed class ReservationsController(ReservationService reservations, Rbs.Application.Abstractions.IClock clock) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<ReservationDto>> List([FromQuery] DateOnly? date, CancellationToken ct) => reservations.ListAsync(date ?? clock.Today, ct);
    [HttpGet("{id:int}")] public Task<ReservationDto> Get(int id, CancellationToken ct) => reservations.GetAsync(id, ct);
    [HttpPost] public Task<ReservationDto> Create(SaveReservationRequest r, CancellationToken ct) => reservations.CreateAsync(r, ct);
    [HttpPut("{id:int}")] public Task<ReservationDto> Update(int id, SaveReservationRequest r, CancellationToken ct) => reservations.UpdateAsync(id, r, ct);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Cancel(int id, [FromQuery] bool refundDeposit, CancellationToken ct)
    {
        await reservations.CancelAsync(id, new CancelReservationRequest(refundDeposit), ct);
        return NoContent();
    }
}
