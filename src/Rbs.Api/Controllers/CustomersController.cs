using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Customers;

namespace Rbs.Api.Controllers;

[Route(Base + "customers")]
[HasPermission(Perm.CustomerView)]
public sealed class CustomersController(CustomerService customers) : ApiController
{
    [HttpGet]
    public Task<PagedResult<CustomerDto>> Search([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        customers.SearchAsync(search, new PageQuery(page, pageSize), ct);
    [HttpGet("{id:int}")] public Task<CustomerDto> Get(int id, CancellationToken ct) => customers.GetAsync(id, ct);
    [HttpPost] public Task<CustomerDto> Create(SaveCustomerRequest r, CancellationToken ct) => customers.SaveAsync(null, r, ct);
    [HttpPut("{id:int}")] public Task<CustomerDto> Update(int id, SaveCustomerRequest r, CancellationToken ct) => customers.SaveAsync(id, r, ct);
    [HttpGet("{id:int}/history")] public Task<CustomerHistoryDto> History(int id, CancellationToken ct) => customers.HistoryAsync(id, ct);
    [HttpPost("{id:int}/credit-settlements"), HasPermission(Perm.PaymentCreate)]
    public Task<CustomerDto> SettleCredit(int id, CreditSettlementRequest r, CancellationToken ct) => customers.SettleCreditAsync(id, r, ct);
}
