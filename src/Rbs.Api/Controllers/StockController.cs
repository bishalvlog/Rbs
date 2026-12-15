using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Inventory;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "stock")]
[RequiresFeature(TenantFeatures.Inventory)]
public sealed class StockController(InventoryService inventory) : ApiController
{
    /// <summary>Wastage or adjustment with a reason (FR-INV-03).</summary>
    [HttpPost("adjustments"), HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Adjust(StockAdjustmentRequest r, CancellationToken ct) => inventory.AdjustAsync(r, ct);

    [HttpGet("transactions"), HasPermission(Perm.StockView)]
    public Task<PagedResult<StockTransactionDto>> Transactions([FromQuery] int? itemId, [FromQuery] StockTxnType? type, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        inventory.TransactionsAsync(itemId, type, from, to, new PageQuery(page, pageSize), ct);
}
