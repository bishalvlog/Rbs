using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Customers;
using Rbs.Application.Features.Menu;
using Rbs.Application.Features.Tables;

namespace Rbs.Api.Controllers;

[Route(Base + "tables")]
public sealed class TablesController(TableService tables) : ApiController
{
    /// <summary>Floor plan with live status, running total and next reservation (FR-TBL-02).</summary>
    [HttpGet, HasPermission(Perm.TableView)] public Task<IReadOnlyList<TableDto>> List(CancellationToken ct) => tables.FloorPlanAsync(ct);
    [HttpPost, HasPermission(Perm.SettingsManage)] public Task<TableDto> Create(SaveTableRequest r, CancellationToken ct) => tables.SaveAsync(null, r, ct);
    [HttpPut("{id:int}"), HasPermission(Perm.SettingsManage)] public Task<TableDto> Update(int id, SaveTableRequest r, CancellationToken ct) => tables.SaveAsync(id, r, ct);
    [HttpDelete("{id:int}"), HasPermission(Perm.SettingsManage)] public async Task<IActionResult> Delete(int id, CancellationToken ct) { await tables.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Mark cleaned (Available) or Cleaning.</summary>
    [HttpPatch("{id:int}/status"), HasPermission(Perm.OrderCreate)]
    public async Task<IActionResult> SetStatus(int id, SetTableStatusRequest r, CancellationToken ct) { await tables.SetStatusAsync(id, r, ct); return NoContent(); }
}

[Route(Base + "reservations")]
[HasPermission(Perm.ReservationManage)]
public sealed class ReservationsController(ReservationService reservations, Rbs.Application.Abstractions.IClock clock) : ApiController
{
    [HttpGet] public Task<IReadOnlyList<ReservationDto>> List([FromQuery] DateOnly? date, CancellationToken ct) => reservations.ListAsync(date ?? clock.Today, ct);
    [HttpGet("{id:int}")] public Task<ReservationDto> Get(int id, CancellationToken ct) => reservations.GetAsync(id, ct);
    [HttpPost] public Task<ReservationDto> Create(SaveReservationRequest r, CancellationToken ct) => reservations.CreateAsync(r, ct);
    [HttpPut("{id:int}")] public Task<ReservationDto> Update(int id, SaveReservationRequest r, CancellationToken ct) => reservations.UpdateAsync(id, r, ct);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Cancel(int id, [FromQuery] bool refundDeposit, CancellationToken ct)
    {
        await reservations.CancelAsync(id, new CancelReservationRequest(refundDeposit), ct);
        return NoContent();
    }
}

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

[Route(Base + "menu")]
public sealed class MenuController(MenuService menu) : ApiController
{
    /// <summary>Categories with their items (cached, NFR-PERF-04).</summary>
    [HttpGet("categories"), HasPermission(Perm.MenuView)] public Task<IReadOnlyList<MenuCategoryDto>> Categories(CancellationToken ct) => menu.CategoriesAsync(ct);
    [HttpPost("categories"), HasPermission(Perm.MenuManage)] public Task<MenuCategoryDto> CreateCategory(SaveCategoryRequest r, CancellationToken ct) => menu.SaveCategoryAsync(null, r, ct);
    [HttpPut("categories/{id:int}"), HasPermission(Perm.MenuManage)] public Task<MenuCategoryDto> UpdateCategory(int id, SaveCategoryRequest r, CancellationToken ct) => menu.SaveCategoryAsync(id, r, ct);
    [HttpDelete("categories/{id:int}"), HasPermission(Perm.MenuManage)] public async Task<IActionResult> DeleteCategory(int id, CancellationToken ct) { await menu.DeleteCategoryAsync(id, ct); return NoContent(); }
    [HttpPut("categories/order"), HasPermission(Perm.MenuManage)] public async Task<IActionResult> ReorderCategories(ReorderRequest r, CancellationToken ct) { await menu.ReorderCategoriesAsync(r, ct); return NoContent(); }

    [HttpGet("items/{id:int}"), HasPermission(Perm.MenuView)] public Task<MenuItemDto> Item(int id, CancellationToken ct) => menu.ItemAsync(id, ct);
    [HttpPost("items"), HasPermission(Perm.MenuManage)] public Task<MenuItemDto> CreateItem(SaveMenuItemRequest r, CancellationToken ct) => menu.SaveItemAsync(null, r, ct);
    [HttpPut("items/{id:int}"), HasPermission(Perm.MenuManage)] public Task<MenuItemDto> UpdateItem(int id, SaveMenuItemRequest r, CancellationToken ct) => menu.SaveItemAsync(id, r, ct);
    [HttpDelete("items/{id:int}"), HasPermission(Perm.MenuManage)] public async Task<IActionResult> DeleteItem(int id, CancellationToken ct) { await menu.DeleteItemAsync(id, ct); return NoContent(); }
    [HttpPut("items/order"), HasPermission(Perm.MenuManage)] public async Task<IActionResult> ReorderItems(ReorderRequest r, CancellationToken ct) { await menu.ReorderItemsAsync(r, ct); return NoContent(); }

    /// <summary>Staff mark an item unavailable ("86"); it disappears from ordering on every POS (FR-MNU-02).</summary>
    [HttpPatch("items/{id:int}/availability"), HasPermission(Perm.OrderCreate)]
    public async Task<IActionResult> SetAvailability(int id, SetAvailabilityRequest r, CancellationToken ct) { await menu.SetAvailabilityAsync(id, r, ct); return NoContent(); }

    [HttpGet("items/{id:int}/recipe"), HasPermission(Perm.MenuManage)] public Task<RecipeDto> Recipe(int id, CancellationToken ct) => menu.RecipeAsync(id, ct);
    [HttpPut("items/{id:int}/recipe"), HasPermission(Perm.MenuManage)] public Task<RecipeDto> SaveRecipe(int id, SaveRecipeRequest r, CancellationToken ct) => menu.SaveRecipeAsync(id, r, ct);
}
