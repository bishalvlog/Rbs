using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Customers;

namespace Rbs.Api.Controllers;

[Route(Base + "customers")]
[HasPermission(Perm.CustomerView)]
public sealed class CustomersController(CustomerService customers) : ApiController
{
    /// <summary>Search customers by phone or name; membersOnly=true lists only loyalty members (to attach one to a bill).</summary>
    [HttpGet]
    public Task<PagedResult<CustomerDto>> Search([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] bool membersOnly = false, CancellationToken ct = default) =>
        customers.SearchAsync(search, new PageQuery(page, pageSize), ct, membersOnly);
    [HttpGet("{id:int}")] public Task<CustomerDto> Get(int id, CancellationToken ct) => customers.GetAsync(id, ct);
    [HttpPost] public Task<CustomerDto> Create(SaveCustomerRequest r, CancellationToken ct) => customers.SaveAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<CustomerDto> Update(int id, SaveCustomerRequest r, CancellationToken ct) => customers.SaveAsync(id, r, ct);
    [HttpGet("{id:int}/history")] public Task<CustomerHistoryDto> History(int id, CancellationToken ct) => customers.HistoryAsync(id, ct);

    /// <summary>The customer joins the loyalty programme (opt-in).</summary>
    [HttpPost("{id:int}/membership")] public Task<CustomerDto> JoinMembership(int id, CancellationToken ct) => customers.JoinMembershipAsync(id, ct);

    /// <summary>Every points change (earned, redeemed, reversed, adjusted), newest first.</summary>
    [HttpGet("{id:int}/loyalty")]
    public Task<PagedResult<LoyaltyTxnDto>> Loyalty(int id, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        customers.LoyaltyHistoryAsync(id, new PageQuery(page, pageSize), ct);

    [HttpPost("{id:int}/loyalty-adjustments"), HasPermission(Perm.LoyaltyAdjust)]
    public Task<CustomerDto> AdjustPoints(int id, LoyaltyAdjustmentRequest r, CancellationToken ct) => customers.AdjustPointsAsync(id, r, ct);
    [HttpPost("{id:int}/credit-settlements"), HasPermission(Perm.PaymentCreate)]
    public Task<CustomerDto> SettleCredit(int id, CreditSettlementRequest r, CancellationToken ct) => customers.SettleCreditAsync(id, r, ct);
}
