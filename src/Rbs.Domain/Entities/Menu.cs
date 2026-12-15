using Rbs.Domain.Common;

namespace Rbs.Domain.Entities;

public class MenuCategory : AuditableEntity, IOutletOwned
{
    public int CategoryId { get; set; }
    public int OutletId { get; set; }
    public int? ParentCategoryId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public MenuCategory? ParentCategory { get; set; }
    public List<MenuItem> Items { get; set; } = [];
}

/// <summary>Taxes are shared across outlets (gap I9).</summary>
public class Tax : AuditableEntity
{
    public int TaxId { get; set; }
    public string Name { get; set; } = "";
    public decimal Rate { get; set; }
    public bool IsInclusive { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Kitchen stations replace the free-text KitchenStation column (gap I8).</summary>
public class KitchenStation : AuditableEntity, IOutletOwned
{
    public int KitchenStationId { get; set; }
    public int OutletId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class Printer : AuditableEntity, IOutletOwned
{
    public int PrinterId { get; set; }
    public int OutletId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Network address host:port of an ESC/POS printer.</summary>
    public string? Address { get; set; }
    /// <summary>Station this printer serves; null = receipt (bill) printer.</summary>
    public int? KitchenStationId { get; set; }
    public int PaperWidthMm { get; set; } = 80;
    public bool IsActive { get; set; } = true;
    public KitchenStation? KitchenStation { get; set; }
}

public class MenuItem : AuditableEntity
{
    public int MenuItemId { get; set; }
    public int CategoryId { get; set; }
    /// <summary>NULL = tax exempt.</summary>
    public int? TaxId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int KitchenStationId { get; set; }
    public bool IsVeg { get; set; }
    public bool IsServiceChargeable { get; set; } = true;
    public bool IsAvailable { get; set; } = true;
    public string? ImageUrl { get; set; }
    public int SortOrder { get; set; }
    public MenuCategory? Category { get; set; }
    public Tax? Tax { get; set; }
    public KitchenStation? KitchenStation { get; set; }
    public List<Recipe> Recipes { get; set; } = [];
}

public class Recipe
{
    public int MenuItemId { get; set; }
    public int InventoryItemId { get; set; }
    public decimal QuantityPerServing { get; set; }
    public MenuItem? MenuItem { get; set; }
    public InventoryItem? InventoryItem { get; set; }
}
