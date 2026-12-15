using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Bills;
using Rbs.Application.Features.Orders;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "orders")]
public sealed class OrdersController(OrderService orders, BillingService billing) : ApiController
{
    /// <summary>Open orders for the billing queue and takeaway list; status and type filter (comma-separated statuses).</summary>
    [HttpGet, HasPermission(Perm.TableView)]
    public Task<IReadOnlyList<OrderSummaryDto>> List([FromQuery] string? status, [FromQuery] OrderType? type, CancellationToken ct) =>
        orders.ListAsync(status?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Enum.Parse<OrderStatus>).ToArray(), type, ct);

    [HttpGet("{id:int}"), HasPermission(Perm.TableView)] public Task<OrderDto> Get(int id, CancellationToken ct) => orders.GetAsync(id, ct);
    [HttpPost, HasPermission(Perm.OrderCreate)] public Task<OrderDto> Open(OpenOrderRequest r, CancellationToken ct) => orders.OpenAsync(r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> Update(int id, UpdateOrderRequest r, CancellationToken ct) => orders.UpdateAsync(id, r, ct);
    [HttpPost("{id:int}/items"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> AddItems(int id, AddItemsRequest r, CancellationToken ct) => orders.AddItemsAsync(id, r, ct);

    /// <summary>Sends pending lines: one KOT per kitchen station (FR-ORD-03, 04).</summary>
    [HttpPost("{id:int}/kot"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> SendKot(int id, CancellationToken ct) => orders.SendKotAsync(id, ct);

    /// <summary>Voids a line. After KOT this needs a reason and order.void or an X-Override-Token (FR-ORD-06).</summary>
    [HttpDelete("{id:int}/items/{itemId:int}"), HasPermission(Perm.OrderCreate)]
    public Task<OrderDto> VoidItem(int id, int itemId, [FromBody] VoidItemRequest? r, CancellationToken ct) => orders.VoidItemAsync(id, itemId, r ?? new VoidItemRequest(null), ct);

    [HttpPost("{id:int}/request-bill"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> RequestBill(int id, CancellationToken ct) => orders.RequestBillAsync(id, ct);
    [HttpPost("{id:int}/transfer"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> Transfer(int id, TransferOrderRequest r, CancellationToken ct) => orders.TransferAsync(id, r, ct);
    [HttpPost("{id:int}/merge"), HasPermission(Perm.OrderCreate)] public Task<OrderDto> Merge(int id, MergeOrderRequest r, CancellationToken ct) => orders.MergeAsync(id, r, ct);
    [HttpPost("{id:int}/cancel"), HasPermission(Perm.OrderCreate)] public async Task<IActionResult> Cancel(int id, CancelOrderRequest r, CancellationToken ct) { await orders.CancelAsync(id, r, ct); return NoContent(); }

    /// <summary>Generates one bill, or splits equally or by item (FR-BIL-01, 04).</summary>
    [HttpPost("{id:int}/bills"), HasPermission(Perm.BillCreate)]
    public Task<IReadOnlyList<BillDto>> GenerateBills(int id, GenerateBillRequest r, CancellationToken ct) => billing.GenerateAsync(id, r, ct);
}
