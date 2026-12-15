using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Inventory;

namespace Rbs.Api.Controllers;

[Route(Base + "inventory/items")]
[RequiresFeature(TenantFeatures.Inventory)]
public sealed class InventoryController(InventoryService inventory) : ApiController
{
    [HttpGet, HasPermission(Perm.StockView)]
    public Task<IReadOnlyList<InventoryItemDto>> List([FromQuery] string? search, [FromQuery] bool lowOnly, CancellationToken ct) => inventory.ListAsync(search, lowOnly, ct);
    [HttpGet("{id:int}"), HasPermission(Perm.StockView)] public Task<InventoryItemDto> Get(int id, CancellationToken ct) => inventory.GetAsync(id, ct);
    [HttpPost, HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Create(SaveInventoryItemRequest r, CancellationToken ct) => inventory.SaveAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Update(int id, SaveInventoryItemRequest r, CancellationToken ct) => inventory.SaveAsync(id, r, ct);
}
