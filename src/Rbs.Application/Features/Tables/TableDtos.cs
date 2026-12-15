using FluentValidation;
using Rbs.Domain.Enums;

namespace Rbs.Application.Features.Tables;

public sealed record TableReservationInfo(int ReservationId, DateTime ReservedFor, string CustomerName, byte PartySize);

public sealed record TableDto(
    int TableId, string TableNo, string Area, byte Capacity, TableStatus Status, int SortOrder, DateTime? StatusSince,
    int? OrderId, string? OrderNo, byte? GuestCount, decimal? RunningTotal, DateTime? SeatedAt, bool BillRequested,
    int ReadyKots, TableReservationInfo? NextReservation);

public sealed record SaveTableRequest(string TableNo, string Area, byte Capacity, int SortOrder);
public sealed record SetTableStatusRequest(TableStatus Status);

public sealed record ReservationDto(int ReservationId, int CustomerId, string CustomerName, string CustomerPhone, int? TableId, string? TableNo,
    DateTime ReservedFor, byte PartySize, ReservationStatus Status, decimal AdvanceAmount, string? Notes, int? OrderId);
public sealed record SaveReservationRequest(int CustomerId, int? TableId, DateTime ReservedFor, byte PartySize, string? Notes,
    decimal AdvanceAmount, PaymentMethod? DepositMethod, string? DepositReference);
public sealed record CancelReservationRequest(bool RefundDeposit);

public sealed class SaveTableRequestValidator : AbstractValidator<SaveTableRequest>
{
    public SaveTableRequestValidator()
    {
        RuleFor(x => x.TableNo).NotEmpty().MaximumLength(10);
        RuleFor(x => x.Area).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Capacity).InclusiveBetween((byte)1, (byte)50);
        RuleFor(x => x.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public sealed class SetTableStatusRequestValidator : AbstractValidator<SetTableStatusRequest>
{
    public SetTableStatusRequestValidator() =>
        RuleFor(x => x.Status).Must(s => s is TableStatus.Available or TableStatus.Cleaning)
            .WithMessage("Only Available (cleaned) or Cleaning can be set by hand.");
}

public sealed class SaveReservationRequestValidator : AbstractValidator<SaveReservationRequest>
{
    public SaveReservationRequestValidator()
    {
        RuleFor(x => x.CustomerId).GreaterThan(0);
        RuleFor(x => x.PartySize).InclusiveBetween((byte)1, (byte)100);
        RuleFor(x => x.Notes).MaximumLength(300);
        RuleFor(x => x.AdvanceAmount).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        RuleFor(x => x.DepositMethod).NotNull().When(x => x.AdvanceAmount > 0).WithMessage("Choose how the deposit was paid.");
        RuleFor(x => x.DepositMethod).Must(m => m is not (PaymentMethod.Credit or PaymentMethod.Advance))
            .When(x => x.DepositMethod.HasValue).WithMessage("A deposit must be paid by cash, card or wallet.");
        RuleFor(x => x.DepositReference).MaximumLength(50);
    }
}
