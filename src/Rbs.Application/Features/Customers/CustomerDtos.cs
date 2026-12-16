using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Customers;

public sealed record CustomerDto(int CustomerId, string FullName, string Phone, string? Email, string? PanNo, string? Address,
    int LoyaltyPoints, DateOnly? DateOfBirth, decimal CreditOutstanding, bool IsMember, DateTime? MemberSince);
public sealed record SaveCustomerRequest(string FullName, string Phone, string? Email, string? PanNo, string? Address, DateOnly? DateOfBirth);
public sealed record CustomerBillDto(int BillId, string InvoiceNo, DateTime BillDate, decimal GrandTotal, BillStatus Status, int OutletId);
/// <summary>One change to a member's points: its type, the bill (if any), when, and which staff user made it.</summary>
public sealed record LoyaltyTxnDto(long Id, LoyaltyTxnType Type, int? BillId, string? InvoiceNo, int Points, string Reason, DateTime CreatedAt,
    int? CreatedByUserId, string? CreatedByName);
/// <summary>Manual correction of a member's points: positive adds, negative removes. The reason is kept in the history.</summary>
public sealed record LoyaltyAdjustmentRequest(int Points, string Reason);
public sealed record CustomerHistoryDto(CustomerDto Customer, int Visits, decimal TotalSpent, DateTime? LastVisit,
    IReadOnlyList<CustomerBillDto> Bills, IReadOnlyList<LoyaltyTxnDto> Loyalty);
public sealed record CreditSettlementRequest(decimal Amount, PaymentMethod Method, string? ReferenceNo);

public sealed class SaveCustomerRequestValidator : AbstractValidator<SaveCustomerRequest>
{
    public SaveCustomerRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(20).Matches("^[0-9+]{7,20}$").WithMessage("Enter a valid phone number (digits only).");
        RuleFor(x => x.Email).EmailAddress().MaximumLength(150).When(x => !string.IsNullOrEmpty(x.Email));
        RuleFor(x => x.PanNo).Matches("^[0-9]{9}$").When(x => !string.IsNullOrEmpty(x.PanNo)).WithMessage("PAN must be 9 digits.");
        RuleFor(x => x.Address).MaximumLength(250);
        RuleFor(x => x.DateOfBirth).LessThan(DateOnly.FromDateTime(DateTime.UtcNow)).When(x => x.DateOfBirth.HasValue);
    }
}

public sealed class LoyaltyAdjustmentRequestValidator : AbstractValidator<LoyaltyAdjustmentRequest>
{
    public LoyaltyAdjustmentRequestValidator()
    {
        RuleFor(x => x.Points).NotEqual(0).WithMessage("Enter the points to add or remove.").InclusiveBetween(-1_000_000, 1_000_000);
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Enter a reason.").MaximumLength(200);
    }
}

public sealed class CreditSettlementRequestValidator : AbstractValidator<CreditSettlementRequest>
{
    public CreditSettlementRequestValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.Method).Must(m => m is not (PaymentMethod.Credit or PaymentMethod.Advance)).WithMessage("Choose cash, card or a wallet.");
        RuleFor(x => x.ReferenceNo).MaximumLength(50);
    }
}
