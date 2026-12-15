using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Shifts;

public sealed record ShiftDto(int ShiftId, int UserId, string CashierName, DateTime OpenedAt, DateTime? ClosedAt, decimal OpeningCash,
    decimal ExpectedCash, decimal? ClosingCash, decimal? CashDifference, ShiftStatus Status, string? ClosedByName);
public sealed record OpenShiftRequest(decimal OpeningCash);
public sealed record CountedAmount(PaymentMethod Method, decimal Amount);
public sealed record CloseShiftRequest(IReadOnlyList<CountedAmount> Counted);
public sealed record ShiftMethodLine(PaymentMethod Method, decimal Expected, decimal? Counted, decimal? Difference);
public sealed record ShiftReportDto(string Type, int ShiftId, string OutletName, string CashierName, DateTime OpenedAt, DateTime? ClosedAt,
    decimal OpeningCash, IReadOnlyList<ShiftMethodLine> Methods, int BillCount, decimal GrossSales, decimal DiscountTotal,
    decimal ServiceChargeTotal, decimal VatTotal, decimal NetSales, int VoidCount, decimal VoidTotal, decimal RefundTotal,
    decimal DepositsTaken, decimal CreditSettlements, DateTime GeneratedAt);

public sealed class OpenShiftRequestValidator : AbstractValidator<OpenShiftRequest>
{
    public OpenShiftRequestValidator() => RuleFor(x => x.OpeningCash).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
}

public sealed class CloseShiftRequestValidator : AbstractValidator<CloseShiftRequest>
{
    public CloseShiftRequestValidator()
    {
        RuleFor(x => x.Counted).NotNull();
        RuleFor(x => x.Counted).Must(c => c.Any(x => x.Method == PaymentMethod.Cash)).WithMessage("Enter the counted cash.");
        RuleFor(x => x.Counted).Must(c => c.Select(x => x.Method).Distinct().Count() == c.Count).WithMessage("Each method may appear once.");
        RuleForEach(x => x.Counted).ChildRules(c =>
        {
            c.RuleFor(x => x.Method).IsInEnum();
            c.RuleFor(x => x.Amount).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        });
    }
}
