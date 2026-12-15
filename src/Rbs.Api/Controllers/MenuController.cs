using Microsoft.AspNetCore.Mvc;
using Rbs.Api.Infrastructure;
using Rbs.Application.Common;
using Rbs.Application.Features.Menu;

namespace Rbs.Api.Controllers;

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
