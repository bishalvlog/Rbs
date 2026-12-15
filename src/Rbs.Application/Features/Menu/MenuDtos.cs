using FluentValidation;

namespace Rbs.Application.Features.Menu;

public sealed record MenuItemDto(int MenuItemId, int CategoryId, string Code, string Name, string? Description, decimal Price,
    int? TaxId, string? TaxName, int KitchenStationId, string KitchenStationCode, bool IsVeg, bool IsServiceChargeable,
    bool IsAvailable, string? ImageUrl, int SortOrder, bool HasRecipe);
public sealed record MenuCategoryDto(int CategoryId, int? ParentCategoryId, string Name, int SortOrder, bool IsActive, IReadOnlyList<MenuItemDto> Items);
public sealed record SaveCategoryRequest(string Name, int? ParentCategoryId, int SortOrder, bool IsActive);
public sealed record SaveMenuItemRequest(int CategoryId, string Code, string Name, string? Description, decimal Price, int? TaxId,
    int KitchenStationId, bool IsVeg, bool IsServiceChargeable, bool IsAvailable, string? ImageUrl, int SortOrder);
public sealed record SetAvailabilityRequest(bool IsAvailable);
public sealed record RecipeLineDto(int InventoryItemId, string InventoryItemName, string Unit, decimal QuantityPerServing, decimal AverageCost, decimal LineCost);
public sealed record RecipeDto(int MenuItemId, string MenuItemName, decimal Price, IReadOnlyList<RecipeLineDto> Lines, decimal CostPerPlate);
public sealed record RecipeLineInput(int InventoryItemId, decimal QuantityPerServing);
public sealed record SaveRecipeRequest(IReadOnlyList<RecipeLineInput> Lines);
public sealed record ReorderRequest(IReadOnlyList<int> Ids);

public sealed class SaveCategoryRequestValidator : AbstractValidator<SaveCategoryRequest>
{
    public SaveCategoryRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public sealed class SaveMenuItemRequestValidator : AbstractValidator<SaveMenuItemRequest>
{
    public SaveMenuItemRequestValidator()
    {
        RuleFor(x => x.CategoryId).GreaterThan(0);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(20).Matches("^[A-Za-z0-9-]+$").WithMessage("Code may contain letters, digits and '-'.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Description).MaximumLength(500);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.KitchenStationId).GreaterThan(0).WithMessage("Choose a kitchen station.");
        RuleFor(x => x.ImageUrl).MaximumLength(300).Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
            .When(x => !string.IsNullOrEmpty(x.ImageUrl)).WithMessage("Image URL must be an http(s) link.");
        RuleFor(x => x.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public sealed class SaveRecipeRequestValidator : AbstractValidator<SaveRecipeRequest>
{
    public SaveRecipeRequestValidator()
    {
        RuleFor(x => x.Lines).NotNull();
        RuleFor(x => x.Lines).Must(l => l.Select(x => x.InventoryItemId).Distinct().Count() == l.Count).WithMessage("Each ingredient may appear once.");
        RuleForEach(x => x.Lines).ChildRules(l =>
        {
            l.RuleFor(x => x.InventoryItemId).GreaterThan(0);
            l.RuleFor(x => x.QuantityPerServing).GreaterThan(0).PrecisionScale(18, 3, true);
        });
    }
}
