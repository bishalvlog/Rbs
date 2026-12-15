using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Application.Features.Bills;
using Rbs.Application.Features.Shifts;
using Rbs.Domain.Enums;

namespace Rbs.Api.Controllers;

[Route(Base + "bills")]
public sealed class BillsController(BillingService billing, PaymentService payments) : ApiController
{
    [HttpGet, HasPermission(Perm.BillPrint)]
    public Task<PagedResult<BillSummaryDto>> List([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] BillStatus? status,
        [FromQuery] int? cashierId, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        billing.ListAsync(from, to, status, cashierId, search, new PageQuery(page, pageSize), ct);

    [HttpGet("{id:int}"), HasPermission(Perm.BillCreate)] public Task<BillDto> Get(int id, CancellationToken ct) => billing.GetAsync(id, ct);

    /// <summary>Percentage or flat discount on the bill or chosen items; over the limit needs discount.approve or a PIN (FR-BIL-05).</summary>
    [HttpPost("{id:int}/discount"), HasPermission(Perm.DiscountApply)]
    public Task<BillDto> Discount(int id, ApplyDiscountRequest r, CancellationToken ct) => billing.ApplyDiscountAsync(id, r, ct);

    [HttpPut("{id:int}/customer"), HasPermission(Perm.BillCreate)]
    public Task<BillDto> Customer(int id, SetBillCustomerRequest r, CancellationToken ct) => billing.SetCustomerAsync(id, r, ct);

    /// <summary>Records a payment. Send the same Idempotency-Key on every retry of one payment (gap C3).</summary>
    [HttpPost("{id:int}/payments"), HasPermission(Perm.PaymentCreate)]
    public Task<BillDto> Pay(int id, AddPaymentRequest r, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        payments.AddPaymentAsync(id, r, key, ct);

    [HttpPost("{id:int}/void"), HasPermission(Perm.BillVoid)]
    public Task<BillDto> Void(int id, VoidBillRequest r, CancellationToken ct) => payments.VoidAsync(id, r, ct);

    [HttpPost("{id:int}/refund"), HasPermission(Perm.BillRefund)]
    public Task<BillDto> Refund(int id, RefundBillRequest r, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        payments.RefundAsync(id, r, key, ct);

    /// <summary>Printable invoice: json (browser 80 mm receipt), pdf or escpos. Reprints are counted and marked COPY (FR-BIL-06).</summary>
    [HttpGet("{id:int}/print"), HasPermission(Perm.BillPrint), ProducesResponseType<InvoiceDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Print(int id, [FromQuery] string format = "json", CancellationToken ct = default)
    {
        if (format.Equals("json", StringComparison.OrdinalIgnoreCase)) return Ok(await payments.PrintAsync(id, ct));
        var file = await payments.RenderAsync(id, format, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpPost("{id:int}/email"), HasPermission(Perm.BillPrint)]
    public async Task<IActionResult> Email(int id, EmailBillRequest r, CancellationToken ct) { await payments.EmailAsync(id, r, ct); return NoContent(); }

    [HttpPost("{id:int}/sms"), HasPermission(Perm.BillPrint)]
    public async Task<IActionResult> Sms(int id, SmsBillRequest r, CancellationToken ct) { await payments.SmsAsync(id, r, ct); return NoContent(); }
}

/// <summary>Bill PDF behind a signed link sent by SMS. No sign-in; the token expires after 30 days.</summary>
[Route(Base + "public/bills")]
[AllowAnonymous]
public sealed class PublicBillsController(IBillLinkService links, PaymentService payments, IDocumentRenderer renderer) : ApiController
{
    [HttpGet("{token}")]
    public async Task<IActionResult> Get(string token, CancellationToken ct)
    {
        var billId = links.ReadToken(token);
        if (billId is null) return NotFound();
        var file = renderer.InvoicePdf(await payments.InvoiceAsync(billId.Value, ct, scopeToOutlet: false));
        return File(file.Content, file.ContentType, file.FileName);
    }
}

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
