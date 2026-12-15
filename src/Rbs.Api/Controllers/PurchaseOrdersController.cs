using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Purchasing;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "purchase-orders")]
[RequiresFeature(TenantFeatures.Purchasing)]
[HasPermission(Perm.PurchaseManage)]
public sealed class PurchaseOrdersController(PurchasingService purchasing) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<PurchaseOrderDto>> List([FromQuery] PurchaseOrderStatus? status, CancellationToken ct) => purchasing.ListAsync(status, ct);
    [HttpGet("{id:int}")] public Task<PurchaseOrderDto> Get(int id, CancellationToken ct) => purchasing.GetAsync(id, ct);
    [HttpPost] public Task<PurchaseOrderDto> Create(SavePurchaseOrderRequest r, CancellationToken ct) => purchasing.SaveAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<PurchaseOrderDto> Update(int id, SavePurchaseOrderRequest r, CancellationToken ct) => purchasing.SaveAsync(id, r, ct);
    [HttpPost("{id:int}/place")] public Task<PurchaseOrderDto> Place(int id, CancellationToken ct) => purchasing.SetStatusAsync(id, PurchaseOrderStatus.Ordered, ct);
    [HttpPost("{id:int}/cancel")] public Task<PurchaseOrderDto> Cancel(int id, CancellationToken ct) => purchasing.SetStatusAsync(id, PurchaseOrderStatus.Cancelled, ct);
    [HttpPost("{id:int}/close")] public Task<PurchaseOrderDto> Close(int id, CancellationToken ct) => purchasing.SetStatusAsync(id, PurchaseOrderStatus.Received, ct);

    /// <summary>Receive goods in full or part (FR-INV-05).</summary>
    [HttpPost("{id:int}/receive")] public Task<PurchaseOrderDto> Receive(int id, ReceiveGoodsRequest r, CancellationToken ct) => purchasing.ReceiveAsync(id, r, ct);
}
