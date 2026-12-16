using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Bills;

public sealed record BillItemDto(int BillItemId, int OrderItemId, string Name, decimal Quantity, decimal UnitPrice, decimal Amount,
    decimal DiscountAmount, string? DiscountName, bool IsServiceChargeable, int? TaxId);
public sealed record BillTaxDto(int TaxId, string TaxName, decimal TaxableAmount, decimal TaxAmount);
public sealed record PaymentDto(int PaymentId, PaymentKind Kind, PaymentMethod Method, decimal Amount, decimal? TenderedAmount,
    decimal? ChangeAmount, string? ReferenceNo, DateTime PaidAt, string ReceivedBy, PaymentStatus Status);
public sealed record CreditNoteDto(int CreditNoteId, string CreditNoteNo, string FiscalYear, DateTime CreditDate, string Reason,
    decimal TaxableAmount, decimal VatAmount, decimal TotalAmount, string IssuedBy);
public sealed record BillDto(
    int BillId, string InvoiceNo, string FiscalYear, DateTime BillDate, string BillDateBs, int OrderId, string OrderNo, OrderType OrderType,
    string? TableNo, int? CustomerId, string? CustomerName, int CustomerLoyaltyPoints, string? BuyerName, string? BuyerPan, string CashierName,
    decimal SubTotal, decimal ItemDiscount, decimal BillDiscountAmount, decimal DiscountAmount, string? DiscountName, int LoyaltyPointsRedeemed,
    decimal ServiceCharge, decimal TaxableAmount, decimal ExemptAmount, decimal VatAmount, decimal RoundOff, decimal GrandTotal,
    decimal PaidAmount, decimal Balance, BillStatus Status, int PrintCount, string? VoidReason, decimal DepositAvailable,
    decimal RefundableAmount, bool CanVoid, decimal ServiceChargeRate, decimal VatRate,
    IReadOnlyList<BillItemDto> Items, IReadOnlyList<BillTaxDto> Taxes, IReadOnlyList<PaymentDto> Payments,
    IReadOnlyList<CreditNoteDto> CreditNotes, string RowVersion, int OfferPointsRedeemed, bool CustomerIsMember);
public sealed record BillSummaryDto(int BillId, string InvoiceNo, string FiscalYear, DateTime BillDate, string OrderNo, string? TableNo,
    string? CustomerName, string CashierName, decimal GrandTotal, decimal PaidAmount, decimal DiscountAmount, BillStatus Status,
    int PrintCount, decimal RefundedAmount);

public enum SplitMode { Single = 1, Equal = 2, ByItem = 3 }
public sealed record SplitLine(int OrderItemId, decimal Quantity);
public sealed record GenerateBillRequest(SplitMode Mode, int? Ways, IReadOnlyList<IReadOnlyList<SplitLine>>? Groups, string? RowVersion);
public sealed record ApplyDiscountRequest(DiscountScope Scope, int? DiscountId, string? CouponCode, DiscountType? DiscountType,
    decimal? Value, IReadOnlyList<int>? BillItemIds, int RedeemPoints, string? RowVersion);
public sealed record SetBillCustomerRequest(int? CustomerId, string? BuyerName, string? BuyerPan);
public sealed record AddPaymentRequest(PaymentMethod Method, decimal Amount, decimal? TenderedAmount, string? ReferenceNo);
public sealed record VoidBillRequest(string Reason);
public sealed record RefundBillRequest(decimal Amount, string Reason, PaymentMethod? Method, string? ReferenceNo);
public sealed record EmailBillRequest(string To);
public sealed record SmsBillRequest(string Phone);

public sealed record InvoiceLineDto(string Name, decimal Quantity, decimal Rate, decimal Amount, decimal Discount);
public sealed record InvoicePaymentDto(string Method, decimal Amount, decimal? Tendered, decimal? Change);
public sealed record InvoiceDto(
    int BillId, string OutletName, string? OutletAddress, string? OutletPhone, string? OutletPan, string? Header, string? Footer,
    string InvoiceNo, string FiscalYear, string BillDateAd, string BillDateBs, string? BuyerName, string? BuyerPan, string? TableNo,
    string OrderNo, string CashierName, IReadOnlyList<InvoiceLineDto> Lines, decimal SubTotal, decimal Discount, decimal ServiceCharge,
    decimal ServiceChargeRate, decimal TaxableAmount, decimal ExemptAmount, decimal VatAmount, decimal VatRate, decimal RoundOff,
    decimal GrandTotal, IReadOnlyList<InvoicePaymentDto> Payments, bool IsCopy, int PrintCount, BillStatus Status, string CurrencyCode);

public sealed class GenerateBillRequestValidator : AbstractValidator<GenerateBillRequest>
{
    public GenerateBillRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Ways).NotNull().InclusiveBetween(2, 10).When(x => x.Mode == SplitMode.Equal).WithMessage("Split equally 2 to 10 ways.");
        RuleFor(x => x.Groups).NotNull().When(x => x.Mode == SplitMode.ByItem);
        RuleFor(x => x.Groups!.Count).InclusiveBetween(2, 10).When(x => x.Mode == SplitMode.ByItem && x.Groups is not null)
            .WithMessage("Split into 2 to 10 bills.");
        RuleForEach(x => x.Groups).Must(g => g.Count > 0).When(x => x.Mode == SplitMode.ByItem).WithMessage("Every bill needs at least one item.");
        RuleForEach(x => x.Groups).ChildRules(g => g.RuleForEach(l => l).ChildRules(l =>
        {
            l.RuleFor(x => x.OrderItemId).GreaterThan(0);
            l.RuleFor(x => x.Quantity).GreaterThan(0).PrecisionScale(9, 2, true);
        })).When(x => x.Mode == SplitMode.ByItem && x.Groups is not null);
    }
}

public sealed class ApplyDiscountRequestValidator : AbstractValidator<ApplyDiscountRequest>
{
    public ApplyDiscountRequestValidator()
    {
        RuleFor(x => x.Scope).IsInEnum();
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0).When(x => x.Value.HasValue);
        RuleFor(x => x.Value).LessThanOrEqualTo(100).When(x => x.DiscountType == DiscountType.Percentage);
        RuleFor(x => x).Must(x => x.DiscountId.HasValue || !string.IsNullOrWhiteSpace(x.CouponCode) || (x.DiscountType.HasValue && x.Value.HasValue) || x.RedeemPoints > 0)
            .WithMessage("Choose a discount scheme, enter a coupon code, or enter a percentage or amount.");
        // a chosen scheme can pick its own lines (item discounts); a manual % or amount needs them named
        RuleFor(x => x.BillItemIds).NotEmpty().When(x => x.Scope == DiscountScope.Items && !x.DiscountId.HasValue && string.IsNullOrWhiteSpace(x.CouponCode))
            .WithMessage("Choose the items to discount.");
        RuleFor(x => x.RedeemPoints).GreaterThanOrEqualTo(0);
        RuleFor(x => x.RedeemPoints).Equal(0).When(x => x.Scope == DiscountScope.Items).WithMessage("Points are redeemed on the whole bill.");
        RuleFor(x => x.CouponCode).MaximumLength(30);
    }
}

public sealed class SetBillCustomerRequestValidator : AbstractValidator<SetBillCustomerRequest>
{
    public SetBillCustomerRequestValidator()
    {
        RuleFor(x => x.BuyerName).MaximumLength(150);
        RuleFor(x => x.BuyerPan).Matches("^[0-9]{9}$").When(x => !string.IsNullOrEmpty(x.BuyerPan)).WithMessage("PAN must be 9 digits.");
    }
}

public sealed class AddPaymentRequestValidator : AbstractValidator<AddPaymentRequest>
{
    public AddPaymentRequestValidator()
    {
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.TenderedAmount).GreaterThanOrEqualTo(x => x.Amount).When(x => x.TenderedAmount.HasValue)
            .WithMessage("Tendered cash must be at least the amount paid.");
        RuleFor(x => x.TenderedAmount).Null().When(x => x.Method != PaymentMethod.Cash).WithMessage("Only cash has a tendered amount.");
        RuleFor(x => x.ReferenceNo).NotEmpty().When(x => Customers.PaymentRules.NeedsReference(x.Method))
            .WithMessage("Enter the card or wallet reference number.");
        RuleFor(x => x.ReferenceNo).MaximumLength(50);
    }
}

public sealed class VoidBillRequestValidator : AbstractValidator<VoidBillRequest>
{
    public VoidBillRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
}

public sealed class RefundBillRequestValidator : AbstractValidator<RefundBillRequest>
{
    public RefundBillRequestValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Method).Must(m => m != PaymentMethod.Advance).When(x => x.Method.HasValue).WithMessage("Choose how the money is returned.");
        RuleFor(x => x.ReferenceNo).MaximumLength(50);
    }
}

public sealed class EmailBillRequestValidator : AbstractValidator<EmailBillRequest>
{
    public EmailBillRequestValidator() => RuleFor(x => x.To).NotEmpty().EmailAddress().MaximumLength(150);
}

public sealed class SmsBillRequestValidator : AbstractValidator<SmsBillRequest>
{
    public SmsBillRequestValidator() => RuleFor(x => x.Phone).NotEmpty().Matches("^[0-9+]{7,20}$").WithMessage("Enter a valid phone number.");
}
