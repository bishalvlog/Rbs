using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Customers;

public sealed record CustomerDto(int CustomerId, string FullName, string Phone, string? Email, string? PanNo, string? Address,
    int LoyaltyPoints, DateOnly? DateOfBirth, decimal CreditOutstanding);
public sealed record SaveCustomerRequest(string FullName, string Phone, string? Email, string? PanNo, string? Address, DateOnly? DateOfBirth);
public sealed record CustomerBillDto(int BillId, string InvoiceNo, DateTime BillDate, decimal GrandTotal, BillStatus Status, int OutletId);
public sealed record LoyaltyTxnDto(long Id, int? BillId, int Points, string Reason, DateTime CreatedAt);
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

public sealed class CreditSettlementRequestValidator : AbstractValidator<CreditSettlementRequest>
{
    public CreditSettlementRequestValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.Method).Must(m => m is not (PaymentMethod.Credit or PaymentMethod.Advance)).WithMessage("Choose cash, card or a wallet.");
        RuleFor(x => x.ReferenceNo).MaximumLength(50);
    }
}
