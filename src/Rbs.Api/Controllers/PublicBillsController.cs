using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Rbs.Application.Abstractions;
using Rbs.Application.Features.Bills;

namespace Rbs.Api.Controllers;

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
