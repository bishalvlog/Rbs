using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Shifts;

namespace Rbs.Api.Controllers;

[Route(Base + "shifts")]
[HasPermission(Perm.ShiftManage)]
public sealed class ShiftsController(ShiftService shifts, IClock clock) : ApiController
{
    [HttpGet("current"), ProducesResponseType<ShiftDto>(StatusCodes.Status200OK), ProducesResponseType(StatusCodes.Status204NoContent)] public async Task<IActionResult> Current(CancellationToken ct) => await shifts.CurrentAsync(ct) is { } s ? Ok(s) : NoContent();
    [HttpGet] public Task<IReadOnlyList<ShiftDto>> List([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        shifts.ListAsync(from ?? clock.Today.AddDays(-7), to ?? clock.Today, ct);
    [HttpPost("open")] public Task<ShiftDto> Open(OpenShiftRequest r, CancellationToken ct) => shifts.OpenAsync(r, ct);
    [HttpPost("{id:int}/close")] public Task<ShiftReportDto> Close(int id, CloseShiftRequest r, CancellationToken ct) => shifts.CloseAsync(id, r, ct);

    /// <summary>type=X (mid-shift) or type=Z (end of shift, frozen) — FR-STF-04.</summary>
    [HttpGet("{id:int}/report")] public Task<ShiftReportDto> Report(int id, [FromQuery] string type, CancellationToken ct) => shifts.ReportAsync(id, type, ct);
}
