using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Outlets;

public sealed record OutletSettingsDto(
    int OutletId, string Name, string? Address, string? Phone, string? PanVatNo, decimal VatRate, decimal ServiceChargeRate,
    string CurrencyCode, string? ReceiptHeader, string? ReceiptFooter, decimal DiscountApprovalLimitPct,
    int ReservationSlotMinutes, int NoShowAfterMinutes, decimal LoyaltyPointsPer100, decimal LoyaltyPointValue,
    int KotAmberMinutes, int KotRedMinutes, string CurrentFiscalYear, string? LogoUrl, string? BannerUrl);

public sealed record SaveOutletSettingsRequest(
    string Name, string? Address, string? Phone, string? PanVatNo, decimal VatRate, decimal ServiceChargeRate,
    string? ReceiptHeader, string? ReceiptFooter, decimal DiscountApprovalLimitPct, int ReservationSlotMinutes,
    int NoShowAfterMinutes, decimal LoyaltyPointsPer100, decimal LoyaltyPointValue, int KotAmberMinutes, int KotRedMinutes);

public sealed record CreateOutletRequest(string Name, string? Address, string? Phone, string? PanVatNo);

public sealed record KitchenStationDto(int KitchenStationId, string Code, string Name, bool IsActive);
public sealed record SaveKitchenStationRequest(string Code, string Name, bool IsActive);

public sealed record PrinterDto(int PrinterId, string Name, string? Address, int? KitchenStationId, string? KitchenStationName, int PaperWidthMm, bool IsActive);
public sealed record SavePrinterRequest(string Name, string? Address, int? KitchenStationId, int PaperWidthMm, bool IsActive);

public sealed record TaxDto(int TaxId, string Name, decimal Rate, bool IsInclusive, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool IsActive);
public sealed record SaveTaxRequest(string Name, decimal Rate, bool IsInclusive, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool IsActive);

public sealed record DiscountDto(int DiscountId, int? OutletId, string Name, string? Code, DiscountType DiscountType, decimal Value,
    decimal MinBillAmount, decimal? MaxDiscountAmount, DateTime ValidFrom, DateTime? ValidTo, bool RequiresApproval, bool IsActive,
    DiscountAppliesTo AppliesTo, IReadOnlyList<int> MenuItemIds, IReadOnlyList<int> CategoryIds, int PointsCost);

/// <param name="AppliesTo">Bill (default): the whole bill. Items: only lines of the listed menu items or categories.</param>
/// <param name="CategoryIds">Item discounts: categories covered, with their sub-categories.</param>
/// <param name="PointsCost">Member offer: points a member gives up for this discount (0 = ordinary discount). Whole-bill discounts only.</param>
public sealed record SaveDiscountRequest(string Name, string? Code, DiscountType DiscountType, decimal Value, decimal MinBillAmount,
    decimal? MaxDiscountAmount, DateTime ValidFrom, DateTime? ValidTo, bool RequiresApproval, bool IsActive, bool AllOutlets,
    DiscountAppliesTo AppliesTo = DiscountAppliesTo.Bill, IReadOnlyList<int>? MenuItemIds = null, IReadOnlyList<int>? CategoryIds = null, int PointsCost = 0);

public sealed class SaveOutletSettingsRequestValidator : AbstractValidator<SaveOutletSettingsRequest>
{
    public SaveOutletSettingsRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Address).MaximumLength(250);
        RuleFor(x => x.Phone).MaximumLength(20);
        RuleFor(x => x.PanVatNo).MaximumLength(20).Matches("^[0-9]*$").WithMessage("PAN/VAT number must be digits.");
        RuleFor(x => x.VatRate).InclusiveBetween(0, 100);
        RuleFor(x => x.ServiceChargeRate).InclusiveBetween(0, 100);
        RuleFor(x => x.ReceiptHeader).MaximumLength(500);
        RuleFor(x => x.ReceiptFooter).MaximumLength(500);
        RuleFor(x => x.DiscountApprovalLimitPct).InclusiveBetween(0, 100);
        RuleFor(x => x.ReservationSlotMinutes).InclusiveBetween(15, 720);
        RuleFor(x => x.NoShowAfterMinutes).InclusiveBetween(5, 240);
        RuleFor(x => x.LoyaltyPointsPer100).InclusiveBetween(0, 100);
        RuleFor(x => x.LoyaltyPointValue).InclusiveBetween(0, 1000);
        RuleFor(x => x.KotAmberMinutes).InclusiveBetween(1, 120);
        RuleFor(x => x.KotRedMinutes).GreaterThan(x => x.KotAmberMinutes).LessThanOrEqualTo(240);
    }
}

public sealed class CreateOutletRequestValidator : AbstractValidator<CreateOutletRequest>
{
    public CreateOutletRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.PanVatNo).MaximumLength(20);
    }
}

public sealed class SaveKitchenStationRequestValidator : AbstractValidator<SaveKitchenStationRequest>
{
    public SaveKitchenStationRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(30).Matches("^[A-Za-z0-9_-]+$").WithMessage("Code may contain letters, digits, - and _ only.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(50);
    }
}

public sealed class SavePrinterRequestValidator : AbstractValidator<SavePrinterRequest>
{
    public SavePrinterRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Address).MaximumLength(100).Matches("^[A-Za-z0-9.-]+(:[0-9]{1,5})?$").When(x => !string.IsNullOrEmpty(x.Address))
            .WithMessage("Address must be host or host:port.");
        RuleFor(x => x.PaperWidthMm).Must(w => w is 58 or 80).WithMessage("Paper width must be 58 or 80 mm.");
    }
}

public sealed class SaveTaxRequestValidator : AbstractValidator<SaveTaxRequest>
{
    public SaveTaxRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Rate).InclusiveBetween(0, 100);
        RuleFor(x => x.EffectiveTo).GreaterThanOrEqualTo(x => x.EffectiveFrom).When(x => x.EffectiveTo.HasValue);
    }
}

public sealed class SaveDiscountRequestValidator : AbstractValidator<SaveDiscountRequest>
{
    public SaveDiscountRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Code).MaximumLength(30);
        RuleFor(x => x.DiscountType).IsInEnum();
        RuleFor(x => x.Value).GreaterThan(0);
        RuleFor(x => x.Value).LessThanOrEqualTo(100).When(x => x.DiscountType == DiscountType.Percentage);
        RuleFor(x => x.MinBillAmount).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MaxDiscountAmount).GreaterThan(0).When(x => x.MaxDiscountAmount.HasValue);
        RuleFor(x => x.ValidTo).GreaterThan(x => x.ValidFrom).When(x => x.ValidTo.HasValue);
        RuleFor(x => x.AppliesTo).IsInEnum();
        RuleFor(x => x).Must(x => (x.MenuItemIds?.Count ?? 0) + (x.CategoryIds?.Count ?? 0) > 0)
            .When(x => x.AppliesTo == DiscountAppliesTo.Items).WithName("menuItemIds").WithMessage("Choose the menu items or categories this discount covers.");
        RuleFor(x => x.AllOutlets).Equal(false).When(x => x.AppliesTo == DiscountAppliesTo.Items)
            .WithMessage("Item discounts name this outlet's menu items, so they cannot apply to all outlets.");
        RuleFor(x => x.PointsCost).InclusiveBetween(0, 1_000_000);
        RuleFor(x => x.AppliesTo).Equal(DiscountAppliesTo.Bill).When(x => x.PointsCost > 0)
            .WithMessage("A member offer (points cost) applies to the whole bill.");
    }
}
