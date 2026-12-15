using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Outlets;

namespace Rbs.Api.Controllers;

[Route(Base + "discounts")]
public sealed class DiscountsController(OutletService outlets) : ApiController
{
    /// <summary>Discount schemes; activeOnly=true lists those a cashier can apply now.</summary>
    [HttpGet, HasPermission(Perm.DiscountApply)]
    public Task<IReadOnlyList<DiscountDto>> List([FromQuery] bool activeOnly, CancellationToken ct) => outlets.DiscountsAsync(activeOnly, ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<DiscountDto> Create(SaveDiscountRequest r, CancellationToken ct) => outlets.SaveDiscountAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<DiscountDto> Update(int id, SaveDiscountRequest r, CancellationToken ct) => outlets.SaveDiscountAsync(id, r, ct);
}
