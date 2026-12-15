using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Inventory;
using Rbs.Application.Features.Purchasing;
using Rbs.Application.Features.Reports;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "inventory/items")]
public sealed class InventoryController(InventoryService inventory) : ApiController
{
    [HttpGet, HasPermission(Perm.StockView)]
    public Task<IReadOnlyList<InventoryItemDto>> List([FromQuery] string? search, [FromQuery] bool lowOnly, CancellationToken ct) => inventory.ListAsync(search, lowOnly, ct);
    [HttpGet("{id:int}"), HasPermission(Perm.StockView)] public Task<InventoryItemDto> Get(int id, CancellationToken ct) => inventory.GetAsync(id, ct);
    [HttpPost, HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Create(SaveInventoryItemRequest r, CancellationToken ct) => inventory.SaveAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Update(int id, SaveInventoryItemRequest r, CancellationToken ct) => inventory.SaveAsync(id, r, ct);
}

[Route(Base + "stock")]
public sealed class StockController(InventoryService inventory) : ApiController
{
    /// <summary>Wastage or adjustment with a reason (FR-INV-03).</summary>
    [HttpPost("adjustments"), HasPermission(Perm.StockAdjust)] public Task<InventoryItemDto> Adjust(StockAdjustmentRequest r, CancellationToken ct) => inventory.AdjustAsync(r, ct);

    [HttpGet("transactions"), HasPermission(Perm.StockView)]
    public Task<PagedResult<StockTransactionDto>> Transactions([FromQuery] int? itemId, [FromQuery] StockTxnType? type, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        inventory.TransactionsAsync(itemId, type, from, to, new PageQuery(page, pageSize), ct);
}

[Route(Base + "suppliers")]
[HasPermission(Perm.PurchaseManage)]
public sealed class SuppliersController(PurchasingService purchasing) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<SupplierDto>> List(CancellationToken ct) => purchasing.SuppliersAsync(ct);
    [HttpPost] public Task<SupplierDto> Create(SaveSupplierRequest r, CancellationToken ct) => purchasing.SaveSupplierAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<SupplierDto> Update(int id, SaveSupplierRequest r, CancellationToken ct) => purchasing.SaveSupplierAsync(id, r, ct);
}

[Route(Base + "purchase-orders")]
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

[Route(Base + "reports")]
[HasPermission(Perm.ReportView)]
public sealed class ReportsController(ReportService reports, IDocumentRenderer renderer) : ApiController
{
    /// <summary>Daily sales report (backend endpoint table).</summary>
    [HttpGet("sales")] public Task<ReportResult> Sales([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        reports.RunAsync(ReportKeys.DailySales, new ReportQuery(from, to, null), ct);

    /// <summary>Sales VAT register by fiscal month, e.g. month=2083-08 (FR-RPT-03).</summary>
    [HttpGet("vat-register")] public Task<ReportResult> VatRegister([FromQuery] string month, CancellationToken ct) =>
        reports.RunAsync(ReportKeys.SalesVatRegister, new ReportQuery(null, null, month), ct);

    [HttpGet("catalog")] public IReadOnlyDictionary<string, string> Catalog() => ReportKeys.Titles;

    [HttpGet("{key}")] public Task<ReportResult> Run(string key, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? month, CancellationToken ct) =>
        reports.RunAsync(key, new ReportQuery(from, to, month), ct);

    /// <summary>Export any report as pdf or xlsx (FR-RPT-05).</summary>
    [HttpGet("{key}/export")]
    public async Task<IActionResult> Export(string key, [FromQuery] string format, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? month, CancellationToken ct)
    {
        var report = await reports.RunAsync(key, new ReportQuery(from, to, month), ct);
        var file = format?.ToLowerInvariant() switch
        {
            "pdf" => renderer.ReportPdf(report),
            "xlsx" => renderer.ReportExcel(report),
            _ => throw new Domain.Common.DomainException("Format must be pdf or xlsx."),
        };
        return File(file.Content, file.ContentType, file.FileName);
    }
}

[Route(Base + "dashboard")]
[HasPermission(Perm.ReportView)]
public sealed class DashboardController(ReportService reports) : ApiController
{
    /// <summary>Today's sales, bills, average bill, open tables, top items, hourly sales, payment split, low stock (FR-RPT-01, FR-INV-04).</summary>
    [HttpGet("summary")] public Task<DashboardSummaryDto> Summary([FromQuery] DateOnly? date, CancellationToken ct) => reports.DashboardAsync(date, ct);
}
