using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rbs.Application.Abstractions;
using Rbs.Application.Common;
using Rbs.Domain.Common;
using Rbs.Domain.Entities;

namespace Rbs.Application.Features.Menu;

/// <summary>Menu categories, items, availability and recipes (FR-MNU-01..04). The menu is cached per outlet (NFR-PERF-04).</summary>
public sealed class MenuService(IRbsDbContext db, ICurrentUser current, IMemoryCache cache, IRealtimeNotifier notifier, ITenantContext tenant)
{
    private string Key(int outletId) => $"{tenant.TenantCode}:menu:{outletId}";

    public async Task<IReadOnlyList<MenuCategoryDto>> CategoriesAsync(CancellationToken ct)
    {
        var outletId = current.OutletId;
        if (cache.TryGetValue(Key(outletId), out IReadOnlyList<MenuCategoryDto>? cached) && cached is not null) return cached;
        var cats = await db.MenuCategories.AsNoTracking().Where(c => c.OutletId == outletId)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var ids = cats.Select(c => c.CategoryId).ToList();
        var items = await db.MenuItems.AsNoTracking().Where(i => ids.Contains(i.CategoryId))
            .OrderBy(i => i.SortOrder).ThenBy(i => i.Name)
            .Select(i => new MenuItemDto(i.MenuItemId, i.CategoryId, i.Code, i.Name, i.Description, i.Price, i.TaxId,
                i.Tax != null ? i.Tax.Name : null, i.KitchenStationId, i.KitchenStation!.Code, i.IsVeg, i.IsServiceChargeable,
                i.IsAvailable, i.ImageUrl, i.SortOrder, i.Recipes.Any()))
            .ToListAsync(ct);
        IReadOnlyList<MenuCategoryDto> result = cats.Select(c => new MenuCategoryDto(c.CategoryId, c.ParentCategoryId, c.Name, c.SortOrder, c.IsActive,
            items.Where(i => i.CategoryId == c.CategoryId).ToList())).ToList();
        cache.Set(Key(outletId), result, TimeSpan.FromMinutes(10));
        return result;
    }

    private void Invalidate() => cache.Remove(Key(current.OutletId));

    public async Task<MenuCategoryDto> SaveCategoryAsync(int? id, SaveCategoryRequest r, CancellationToken ct)
    {
        if (r.ParentCategoryId.HasValue)
        {
            if (r.ParentCategoryId == id) throw new DomainException("A category cannot be its own parent.");
            var parent = await db.MenuCategories.FirstOrDefaultAsync(c => c.CategoryId == r.ParentCategoryId && c.OutletId == current.OutletId, ct)
                         ?? throw new DomainException("Parent category not found.");
            if (parent.ParentCategoryId.HasValue) throw new DomainException("Sub-categories can be one level deep.");
        }
        var cat = id is null ? db.MenuCategories.Add(new MenuCategory { OutletId = current.OutletId }).Entity
            : await db.MenuCategories.FirstOrDefaultAsync(c => c.CategoryId == id && c.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Category", id);
        if (id.HasValue && r.ParentCategoryId.HasValue && await db.MenuCategories.AnyAsync(c => c.ParentCategoryId == id, ct))
            throw new DomainException("A category with sub-categories cannot become a sub-category.");
        cat.Name = r.Name.Trim();
        cat.ParentCategoryId = r.ParentCategoryId;
        cat.SortOrder = r.SortOrder;
        cat.IsActive = r.IsActive;
        await db.SaveChangesAsync(ct);
        Invalidate();
        return (await CategoriesAsync(ct)).First(c => c.CategoryId == cat.CategoryId);
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken ct)
    {
        var cat = await db.MenuCategories.FirstOrDefaultAsync(c => c.CategoryId == id && c.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Category", id);
        if (await db.MenuItems.AnyAsync(i => i.CategoryId == id, ct) || await db.MenuCategories.AnyAsync(c => c.ParentCategoryId == id, ct))
            throw new DomainException("Move or delete the items and sub-categories first.");
        cat.IsDeleted = true;
        await db.SaveChangesAsync(ct);
        Invalidate();
    }

    public async Task ReorderCategoriesAsync(ReorderRequest r, CancellationToken ct)
    {
        var cats = await db.MenuCategories.Where(c => c.OutletId == current.OutletId && r.Ids.Contains(c.CategoryId)).ToListAsync(ct);
        foreach (var c in cats) c.SortOrder = r.Ids.ToList().IndexOf(c.CategoryId);
        await db.SaveChangesAsync(ct);
        Invalidate();
    }

    public async Task ReorderItemsAsync(ReorderRequest r, CancellationToken ct)
    {
        var items = await db.MenuItems.Where(i => r.Ids.Contains(i.MenuItemId) && i.Category!.OutletId == current.OutletId).ToListAsync(ct);
        foreach (var i in items) i.SortOrder = r.Ids.ToList().IndexOf(i.MenuItemId);
        await db.SaveChangesAsync(ct);
        Invalidate();
    }

    /// <summary>Creates or edits an item. Price changes apply to new order lines only (FR-MNU-04): lines keep their UnitPrice snapshot.</summary>
    public async Task<MenuItemDto> SaveItemAsync(int? id, SaveMenuItemRequest r, CancellationToken ct)
    {
        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.MenuItems.IgnoreQueryFilters().AnyAsync(i => i.Code == code && i.MenuItemId != id, ct))
            throw new ConflictException($"Item code {code} is already used.");
        if (!await db.MenuCategories.AnyAsync(c => c.CategoryId == r.CategoryId && c.OutletId == current.OutletId, ct))
            throw new DomainException("Category not found.");
        if (!await db.KitchenStations.AnyAsync(s => s.KitchenStationId == r.KitchenStationId && s.OutletId == current.OutletId && s.IsActive, ct))
            throw new DomainException("Kitchen station not found.");
        if (r.TaxId.HasValue && !await db.Taxes.AnyAsync(t => t.TaxId == r.TaxId && t.IsActive, ct))
            throw new DomainException("Tax not found.");
        var item = id is null ? db.MenuItems.Add(new MenuItem()).Entity : await FindItemAsync(id.Value, ct);
        var availabilityChanged = id is not null && item.IsAvailable != r.IsAvailable;
        item.CategoryId = r.CategoryId;
        item.Code = code;
        item.Name = r.Name.Trim();
        item.Description = r.Description;
        item.Price = r.Price;
        item.TaxId = r.TaxId;
        item.KitchenStationId = r.KitchenStationId;
        item.IsVeg = r.IsVeg;
        item.IsServiceChargeable = r.IsServiceChargeable;
        item.IsAvailable = r.IsAvailable;
        item.ImageUrl = r.ImageUrl;
        item.SortOrder = r.SortOrder;
        await db.SaveChangesAsync(ct);
        Invalidate();
        if (availabilityChanged) await notifier.MenuItemAvailabilityChanged(current.OutletId, new { item.MenuItemId, item.IsAvailable });
        return await ItemAsync(item.MenuItemId, ct);
    }

    public async Task<MenuItemDto> ItemAsync(int id, CancellationToken ct) =>
        (await CategoriesAsync(ct)).SelectMany(c => c.Items).FirstOrDefault(i => i.MenuItemId == id) ?? throw new NotFoundException("Menu item", id);

    /// <summary>86 an item: it is hidden from ordering on every POS at once (FR-MNU-02).</summary>
    public async Task SetAvailabilityAsync(int id, SetAvailabilityRequest r, CancellationToken ct)
    {
        var item = await FindItemAsync(id, ct);
        item.IsAvailable = r.IsAvailable;
        await db.SaveChangesAsync(ct);
        Invalidate();
        await notifier.MenuItemAvailabilityChanged(current.OutletId, new { item.MenuItemId, item.IsAvailable });
    }

    public async Task DeleteItemAsync(int id, CancellationToken ct)
    {
        var item = await FindItemAsync(id, ct);
        item.IsDeleted = true;
        await db.SaveChangesAsync(ct);
        Invalidate();
    }

    public async Task<RecipeDto> RecipeAsync(int id, CancellationToken ct)
    {
        var item = await FindItemAsync(id, ct);
        var lines = await db.Recipes.AsNoTracking().Where(r => r.MenuItemId == id)
            .Select(r => new RecipeLineDto(r.InventoryItemId, r.InventoryItem!.Name, r.InventoryItem.Unit, r.QuantityPerServing,
                r.InventoryItem.AverageCost, 0)).ToListAsync(ct);
        lines = lines.Select(l => l with { LineCost = Money.Round2(l.QuantityPerServing * l.AverageCost) }).OrderBy(l => l.InventoryItemName).ToList();
        return new RecipeDto(item.MenuItemId, item.Name, item.Price, lines, lines.Sum(l => l.LineCost));
    }

    public async Task<RecipeDto> SaveRecipeAsync(int id, SaveRecipeRequest r, CancellationToken ct)
    {
        await FindItemAsync(id, ct);
        var ids = r.Lines.Select(l => l.InventoryItemId).ToList();
        var found = await db.InventoryItems.CountAsync(i => ids.Contains(i.InventoryItemId) && i.OutletId == current.OutletId, ct);
        if (found != ids.Count) throw new DomainException("One or more ingredients were not found.");
        var existing = await db.Recipes.Where(x => x.MenuItemId == id).ToListAsync(ct);
        db.Recipes.RemoveRange(existing.Where(e => !ids.Contains(e.InventoryItemId)));
        foreach (var line in r.Lines)
        {
            var row = existing.FirstOrDefault(e => e.InventoryItemId == line.InventoryItemId);
            if (row is null) db.Recipes.Add(new Recipe { MenuItemId = id, InventoryItemId = line.InventoryItemId, QuantityPerServing = line.QuantityPerServing });
            else row.QuantityPerServing = line.QuantityPerServing;
        }
        await db.SaveChangesAsync(ct);
        Invalidate();
        return await RecipeAsync(id, ct);
    }

    private async Task<MenuItem> FindItemAsync(int id, CancellationToken ct) =>
        await db.MenuItems.FirstOrDefaultAsync(i => i.MenuItemId == id && i.Category!.OutletId == current.OutletId, ct) ?? throw new NotFoundException("Menu item", id);
}
