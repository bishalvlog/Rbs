using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Tables;

namespace Rbs.Api.Controllers;

[Route(Base + "tables")]
public sealed class TablesController(TableService tables) : ApiController
{
    /// <summary>Floor plan with live status, running total and next reservation (FR-TBL-02).</summary>
    [HttpGet, HasPermission(Perm.TableView)] public Task<IReadOnlyList<TableDto>> List(CancellationToken ct) => tables.FloorPlanAsync(ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<TableDto> Create(SaveTableRequest r, CancellationToken ct) => tables.SaveAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<TableDto> Update(int id, SaveTableRequest r, CancellationToken ct) => tables.SaveAsync(id, r, ct);
    [HttpDelete("{id:int}"), HasPermission(Perm.SettingsManage)] public async Task<IActionResult> Delete(int id, CancellationToken ct) { await tables.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Mark cleaned (Available) or Cleaning.</summary>
    [HttpPatch("{id:int}/status"), HasPermission(Perm.OrderCreate)]
    public async Task<IActionResult> SetStatus(int id, SetTableStatusRequest r, CancellationToken ct) { await tables.SetStatusAsync(id, r, ct); return NoContent(); }
}
